using Unity.Collections;
using Unity.Mathematics;

namespace Project.Traffic
{
    /// <summary>
    /// Snapshot of an active vehicle's 2D oriented bounding box (OBB) footprint,
    /// stored per frame inside the flat spatial hash grid for race-free Burst reads.
    /// </summary>
    public struct SpatialVehicleEntry
    {
        public int VehicleId;
        public int LaneIndex;
        public float2 PosXZ;
        public float2 FwdXZ;
        public float HalfLength;
        public float HalfWidth;
        public float Speed;
        public byte IsInsideJunction;
    }

    /// <summary>
    /// Zero-allocation Burst-friendly 2D Spatial Hash Grid and exact SAT OBB collision helpers.
    /// Prevents vehicle clipping inside junctions, merges, and overlapping lanes without Unity PhysX Rigidbodies.
    /// </summary>
    public static class SpatialHitboxGrid
    {
        public const float CellSize = 8.0f;
        public const float InvCellSize = 1.0f / CellSize;
        public const int TableSize = 4096;
        private const int TableMask = TableSize - 1;

        public static int CellCoord(float v)
        {
            return (int)math.floor(v * InvCellSize);
        }

        public static int HashCell(int cx, int cz)
        {
            unchecked
            {
                int h = cx * 73856093 ^ cz * 19349663;
                return h & TableMask;
            }
        }

        /// <summary>
        /// Exact 2D Separating Axis Theorem (SAT) overlap test between two oriented vehicle footprints.
        /// </summary>
        public static bool ObbOverlaps(
            float2 cA, float2 fA, float hlA, float hwA,
            float2 cB, float2 fB, float hlB, float hwB)
        {
            float2 delta = cB - cA;
            float reach = hlA + hwA + hlB + hwB;
            if (math.lengthsq(delta) > reach * reach) return false;
            return !IsSeparatedOnLocalAxes(delta, fA, hlA, hwA, fB, hlB, hwB) &&
                   !IsSeparatedOnLocalAxes(-delta, fB, hlB, hwB, fA, hlA, hwA);
        }

        private static bool IsSeparatedOnLocalAxes(
            float2 delta,
            float2 fwdA, float hlA, float hwA,
            float2 fwdB, float hlB, float hwB)
        {
            float2 rightA = new float2(fwdA.y, -fwdA.x);
            float c = math.abs(math.dot(fwdA, fwdB));
            float s = math.abs(math.dot(rightA, fwdB));

            if (math.abs(math.dot(delta, fwdA)) >= hlA + hlB * c + hwB * s)
                return true;
            if (math.abs(math.dot(delta, rightA)) >= hwA + hwB * c + hlB * s)
                return true;
            return false;
        }

        /// <summary>
        /// Scans the 3x3 spatial neighborhood around a vehicle's swept forward corridor and computes
        /// the exact safe bumper clearance against any crossing, merging, or overlapping 2D OBB hitbox.
        /// Uses deterministic tie-breaking (inside-junction &gt; further ahead &gt; smaller VehicleId)
        /// so conflicting pairs never ghost through each other and avoid permanent deadlocks.
        /// </summary>
        public static void QueryForwardClearance(
            int myVehicleId,
            int myLaneIndex,
            byte myIsInsideJunction,
            float2 myPos,
            float2 myFwd,
            float myHalfLength,
            float myHalfWidth,
            float mySpeed,
            in NativeArray<int> cellHead,
            in NativeArray<int> nextNode,
            in NativeArray<SpatialVehicleEntry> entries,
            out bool hasBlocker,
            out float safeGap,
            out float blockerSpeed,
            out bool forceYieldStop)
        {
            hasBlocker = false;
            safeGap = 60.0f;
            blockerSpeed = 30.0f;
            forceYieldStop = false;

            if (!cellHead.IsCreated || !nextNode.IsCreated || !entries.IsCreated)
                return;

            float2 f = math.normalizesafe(myFwd, new float2(0f, 1f));
            float2 r = new float2(f.y, -f.x);

            // Pad slightly for crisp visual breathing room (no bumper kissing / z-fighting)
            const float padLen = 0.25f;
            const float padWid = 0.14f;
            float myHL = myHalfLength + padLen;
            float myHW = myHalfWidth + padWid;

            float lookAhead = math.clamp(mySpeed * 1.1f + 2.2f, 2.2f, 10.0f);
            float2 probeCenter = myPos + f * (lookAhead * 0.45f);
            int cx0 = CellCoord(probeCenter.x);
            int cz0 = CellCoord(probeCenter.y);

            // Extra conservative sweep radius (cell 3x3 covers +/-8m..16m)
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int head = cellHead[HashCell(cx0 + dx, cz0 + dz)];
                    int guard = 0;
                    while (head >= 0 && guard++ < 64)
                    {
                        SpatialVehicleEntry other = entries[head];
                        head = nextNode[head];

                        if (other.VehicleId == myVehicleId) continue;

                        // Same-lane pure longitudinal following is already handled by 1D IDM unless very close / sideways
                        bool sameLaneAligned = myIsInsideJunction == 0 &&
                                               other.IsInsideJunction == 0 &&
                                               other.LaneIndex == myLaneIndex &&
                                               math.dot(f, other.FwdXZ) > 0.85f;
                        if (sameLaneAligned) continue;

                        // Quick broad-phase distance check
                        float2 delta = other.PosXZ - myPos;
                        float maxReach = myHL + lookAhead + other.HalfLength + other.HalfWidth + 1.0f;
                        if (math.lengthsq(delta) > maxReach * maxReach) continue;

                        float oHL = other.HalfLength + padLen;
                        float oHW = other.HalfWidth + padWid;

                        // Check if ALREADY overlapping right now
                        if (ObbOverlaps(myPos, f, myHalfLength, myHalfWidth, other.PosXZ, other.FwdXZ, other.HalfLength, other.HalfWidth))
                        {
                            // Deterministic tie-break so one vehicle clears carefully and the other stops immediately
                            bool otherWins;
                            if (other.IsInsideJunction != myIsInsideJunction)
                            {
                                otherWins = other.IsInsideJunction > myIsInsideJunction;
                            }
                            else
                            {
                                float otherProj = math.dot(delta, f);
                                float myProj = math.dot(-delta, other.FwdXZ);
                                if (math.abs(otherProj - myProj) > 0.20f)
                                {
                                    otherWins = otherProj > myProj;
                                }
                                else
                                {
                                    otherWins = other.VehicleId < myVehicleId;
                                }
                            }

                            if (otherWins)
                            {
                                hasBlocker = true;
                                safeGap = 0f;
                                blockerSpeed = 0f;
                                forceYieldStop = true;
                                return;
                            }
                            continue;
                        }

                        // Project other vehicle OBB onto my forward/right axes to check my forward swept corridor
                        float fwdProj = math.dot(delta, f);
                        if (fwdProj <= 0.20f) continue; // Strictly behind or level with my center (prevents side-by-side mutual deadlock)

                        float alignDot = math.dot(f, other.FwdXZ);
                        float c = math.abs(alignDot);
                        float s = math.abs(math.dot(r, other.FwdXZ));
                        float otherHalfAlongMyFwd = oHL * c + oHW * s;
                        float otherHalfAlongMyRight = oHW * c + oHL * s;

                        // Lateral overlap check against my lane/corridor width
                        float latDist = math.abs(math.dot(delta, r));
                        if (latDist >= myHW + otherHalfAlongMyRight)
                            continue;

                        // Compute exact bumper-to-box clearance along my forward axis
                        float bumperGap = fwdProj - myHL - otherHalfAlongMyFwd;
                        if (bumperGap > lookAhead)
                            continue;

                        // Non-overlapping parallel side-by-side neighbor (e.g. car + motorbike filtering into a junction):
                        // its longitudinal footprint overlaps mine without physical OBB overlap, so it is beside me, not ahead of my bumper.
                        if (bumperGap < -0.35f && alignDot > 0.65f)
                            continue;

                        // If nearly touching in front, apply tie-break so opposing noses don't freeze forever
                        bool mustStop = true;
                        if (bumperGap < 0.8f && math.dot(f, other.FwdXZ) < 0.25f)
                        {
                            float myForwardClear = math.dot(-delta, other.FwdXZ) - oHL;
                            if (other.IsInsideJunction < myIsInsideJunction ||
                                (other.IsInsideJunction == myIsInsideJunction &&
                                 myForwardClear < bumperGap - 0.35f) ||
                                (other.IsInsideJunction == myIsInsideJunction &&
                                 math.abs(myForwardClear - bumperGap) <= 0.35f &&
                                 myVehicleId < other.VehicleId))
                            {
                                // Only yield if actually overlapping; otherwise I have right-of-way to creep clear
                                if (bumperGap > 0.15f)
                                {
                                    mustStop = false;
                                }
                            }
                        }

                        if (!mustStop) continue;

                        // Approximate component of leader velocity along my forward axis (0 if crossing / oncoming)
                        float otherFwdSpeed = math.max(0f, other.Speed * math.dot(other.FwdXZ, f));
                        float clampedGap = math.max(0f, bumperGap);
                        if (clampedGap < safeGap)
                        {
                            hasBlocker = true;
                            safeGap = clampedGap;
                            blockerSpeed = otherFwdSpeed;
                            if (clampedGap <= 0.12f)
                            {
                                forceYieldStop = true;
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Counts distinct overlapping active vehicle pairs (strictly unpadded physical footprints)
        /// for EditMode/PlayMode regression tests and simulation audits.
        /// </summary>
        public static int CountOverlappingVehiclePairs(TrafficSimulationState state, TrafficProfile profile)
        {
            if (state == null || !state.IsCreated) return 0;

            int cap = state.Capacity;
            int overlaps = 0;

            for (int a = 0; a < cap; a++)
            {
                if (state.Active[a] == 0) continue;
                var kinA = state.Kinematics[a];
                var specA = VehicleSpec.Get(state.Types[a], profile);
                float2 pA = kinA.Position.xz;
                float2 fA = math.normalizesafe(kinA.Forward.xz, new float2(0f, 1f));
                float hlA = specA.Length * 0.5f;
                float hwA = specA.Width * 0.5f;

                for (int b = a + 1; b < cap; b++)
                {
                    if (state.Active[b] == 0) continue;
                    var kinB = state.Kinematics[b];
                    var specB = VehicleSpec.Get(state.Types[b], profile);
                    float2 pB = kinB.Position.xz;
                    float2 fB = math.normalizesafe(kinB.Forward.xz, new float2(0f, 1f));
                    if (ObbOverlaps(pA, fA, hlA, hwA, pB, fB, specB.Length * 0.5f, specB.Width * 0.5f))
                    {
                        overlaps++;
                    }
                }
            }

            return overlaps;
        }
    }
}
