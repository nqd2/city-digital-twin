using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Roads
{
    /// <summary>
    /// Pure C#, worker-thread-safe builder for elevated concrete viaduct superstructures:
    /// closed box-girder decks with beveled cantilever soffits, left/right concrete parapets,
    /// end caps at non-continuing terminations, and T-shaped support piers with collision avoidance
    /// against ground-level vehicular carriageways and water bodies.
    /// </summary>
    public static class ElevatedViaductBuilder
    {
        public const float DeckTopOffset = -0.02f;
        public const float DeckThickness = 1.10f;
        public const float DeckBottomOffset = DeckTopOffset - DeckThickness; // -1.12 m below asphalt
        public const float FasciaBottomOffset = DeckTopOffset - 0.32f;       // -0.34 m below asphalt
        public const float WingSoffitOffset = DeckTopOffset - 0.44f;         // -0.46 m below asphalt

        public const float ParapetHeight = 0.95f;
        public const float ParapetThickness = 0.35f;
        public const float ParapetTopInset = 0.06f;

        public const float PierSpacing = 26.0f;
        public const float PierShaftWidthAcross = 1.60f;
        public const float PierShaftLengthAlong = 1.30f;
        public const float PierGroundAnchorY = -0.15f;
        public const float PierCapHeight = 0.70f;
        public const float PierCapTipHeight = 0.40f;
        public const float PierCapLengthAlong = 1.60f;
        public const float PierCapDeckWidthRatio = 0.70f;
        public const float PierGroundRoadClearanceMargin = 1.10f;
        public const float PierWaterClearanceMargin = 1.00f;
        public const float PierMinSeparation = 3.20f;
        public const float PierSameSegmentMinSpacing = 12.0f;
        public const float PortalColumnWidthAcross = 1.40f;
        public const float PortalBeamHeight = 0.75f;

        private const float EndpointConnectTolSq = 2.25f; // 1.5 m XZ tolerance matching BridgeElevationResolver
        private const float ContinuationMinDot = -0.70f;  // Opposite outgoing tangents => dot ~ -1
        private const float UvScale = 0.25f;

        private static readonly float[] PierNudgeOffsets = { 0f, 4f, -4f, 8f, -8f };
        private static readonly float[] LateralNudgeLongitudinalOffsets = { 0f, 4f, -4f };
        private static readonly float[] PierLateralSearchOffsets =
        {
            1.5f, -1.5f, 2.5f, -2.5f, 3.5f, -3.5f, 4.5f, -4.5f,
            5.5f, -5.5f, 6.5f, -6.5f, 7.5f, -7.5f, 8.5f, -8.5f, 9.5f, -9.5f
        };

        private struct GroundRoadObstacle
        {
            public Vector3[] Polyline;
            public float ClearanceRadiusSq;
            public float MinX;
            public float MaxX;
            public float MinZ;
            public float MaxZ;
        }

        private struct WaterObstacle
        {
            public bool IsArea;
            public Vector3[] OuterPolygon;
            public List<PolygonRing> InnerHoles;
            public Vector3[] Centerline;
            public float ClearanceRadiusSq;
            public float MinX;
            public float MaxX;
            public float MinZ;
            public float MaxZ;
        }

        private struct CrossSectionFrame
        {
            public Vector3 Center;
            public Vector3 Forward;
            public Vector3 Right;
            public float DistAlong;
            public float LeftOff;
            public float RightOff;

            // Cross-section lateral offsets (along Right) and vertical heights (world Y)
            public float UOuterL;
            public float UInnerL;
            public float UInnerTopL;
            public float UWebTopL;
            public float UWebBotL;
            public float UWebBotR;
            public float UWebTopR;
            public float UInnerTopR;
            public float UInnerR;
            public float UOuterR;

            public float YParapetTop;
            public float YDeckTop;
            public float YFasciaBot;
            public float YWingSoffit;
            public float YDeckBot;
        }

        public static MeshBlueprint Build(
            IReadOnlyList<CanonicalRoadSegment> ownedSegments,
            RoadNetworkData context,
            RoadWidthTaperSolver taperSolver = null,
            float spacing = 5.0f,
            float layerElevationStep = 5.0f,
            bool includePiers = true,
            string meshName = "ElevatedViaducts_Mesh",
            bool emitTopUnderSlab = true)
        {
            var bp = new MeshBlueprint(meshName, initialVertexCapacity: 512, submeshCount: 1);
            if (ownedSegments == null || ownedSegments.Count == 0) return bp;

            IReadOnlyList<CanonicalRoadSegment> contextSegments =
                context?.Segments != null && context.Segments.Count > 0
                    ? context.Segments
                    : ownedSegments;

            List<GroundRoadObstacle> groundRoads = null;
            List<WaterObstacle> waterObstacles = null;
            List<Vector2> placedPiers = null;

            for (int s = 0; s < ownedSegments.Count; s++)
            {
                var seg = ownedSegments[s];
                if (!IsViaductEligible(seg)) continue;

                sbyte effLayer = BridgeElevationResolver.ResolveEffectiveLayer(seg, contextSegments);
                if (effLayer < 1) continue;

                var pts = PolylineMath2D.ResamplePolyline(seg.Polyline, spacing);
                if (pts.Count < 2) continue;

                float elev = effLayer * layerElevationStep;
                RoadWidthTaperSolver.GetBaseOffsets(seg, out float baseLeftOff, out float baseRightOff);
                bool useTaper = taperSolver != null && seg.SegmentId != 0L && taperSolver.HasTaper(seg.SegmentId);

                float totalLen = ComputeLengthXZ(pts);
                if (totalLen < 0.25f) continue;

                var frames = BuildFrames(pts, elev, baseLeftOff, baseRightOff, totalLen, taperSolver, useTaper, seg.SegmentId);

                EmitDeckAndParapets(bp, frames, emitTopUnderSlab: emitTopUnderSlab);

                bool continuesAtStart = HasStraightElevatedContinuation(
                    seg, atStart: true, effLayer, contextSegments, out long startNeighborId);
                bool continuesAtEnd = HasStraightElevatedContinuation(
                    seg, atStart: false, effLayer, contextSegments, out long endNeighborId);

                if (!continuesAtStart)
                {
                    EmitEndCap(bp, frames[0], isStart: true);
                }
                if (!continuesAtEnd)
                {
                    EmitEndCap(bp, frames[frames.Length - 1], isStart: false);
                }

                if (includePiers)
                {
                    if (groundRoads == null)
                    {
                        groundRoads = BuildGroundRoadObstacles(contextSegments);
                        waterObstacles = BuildWaterObstacles(context?.WaterBodies);
                        placedPiers = new List<Vector2>(32);
                    }

                    PlaceSegmentPiers(
                        bp,
                        seg,
                        frames,
                        totalLen,
                        continuesAtStart,
                        startNeighborId,
                        continuesAtEnd,
                        endNeighborId,
                        groundRoads,
                        waterObstacles,
                        placedPiers);
                }
            }

            return bp;
        }

        private static bool IsViaductEligible(CanonicalRoadSegment seg)
        {
            return seg != null
                && !seg.IsTunnel
                && seg.Polyline != null
                && seg.Polyline.Length >= 2
                && IsVehicular(seg.RoadClass);
        }

        private static bool IsVehicular(RoadClass roadClass)
        {
            return roadClass != RoadClass.Footway
                && roadClass != RoadClass.Cycleway
                && roadClass != RoadClass.Pedestrian
                && roadClass != RoadClass.Track
                && roadClass != RoadClass.Other;
        }

        private static CrossSectionFrame[] BuildFrames(
            List<Vector3> pts,
            float elev,
            float baseLeftOff,
            float baseRightOff,
            float totalLen,
            RoadWidthTaperSolver taperSolver,
            bool useTaper,
            long segmentId)
        {
            int count = pts.Count;
            var frames = new CrossSectionFrame[count];
            float distAlong = 0f;

            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    Vector3 delta = pts[i] - pts[i - 1];
                    delta.y = 0f;
                    distAlong += delta.magnitude;
                }

                float curLeft = baseLeftOff;
                float curRight = baseRightOff;
                if (useTaper)
                {
                    taperSolver.EvaluateOffsets(segmentId, distAlong, totalLen, baseLeftOff, baseRightOff, out curLeft, out curRight);
                }

                Vector3 forward = ComputeForwardXZ(pts, i);
                Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
                if (right.sqrMagnitude < 1e-4f) right = Vector3.right;

                float surfaceY = pts[i].y + elev;
                float uOuterL = -(curLeft + ParapetThickness);
                float uOuterR = +(curRight + ParapetThickness);
                float outerSpan = uOuterR - uOuterL;
                float wingInset = Mathf.Min(1.25f, outerSpan * 0.18f);
                float webSlopeInset = Mathf.Min(0.65f, outerSpan * 0.10f);

                frames[i] = new CrossSectionFrame
                {
                    Center = new Vector3(pts[i].x, surfaceY, pts[i].z),
                    Forward = forward,
                    Right = right,
                    DistAlong = distAlong,
                    LeftOff = curLeft,
                    RightOff = curRight,
                    UOuterL = uOuterL,
                    UInnerL = -curLeft,
                    UInnerTopL = -curLeft - ParapetTopInset,
                    UWebTopL = uOuterL + wingInset,
                    UWebBotL = uOuterL + wingInset + webSlopeInset,
                    UWebBotR = uOuterR - wingInset - webSlopeInset,
                    UWebTopR = uOuterR - wingInset,
                    UInnerTopR = +curRight + ParapetTopInset,
                    UInnerR = +curRight,
                    UOuterR = uOuterR,
                    YParapetTop = surfaceY + ParapetHeight,
                    YDeckTop = surfaceY + DeckTopOffset,
                    YFasciaBot = surfaceY + FasciaBottomOffset,
                    YWingSoffit = surfaceY + WingSoffitOffset,
                    YDeckBot = surfaceY + DeckBottomOffset
                };
            }

            return frames;
        }

        private static Vector3 PointOnFrame(in CrossSectionFrame f, float u, float y)
        {
            return new Vector3(
                f.Center.x + f.Right.x * u,
                y,
                f.Center.z + f.Right.z * u);
        }

        private static void EmitDeckAndParapets(MeshBlueprint bp, CrossSectionFrame[] frames, bool emitTopUnderSlab)
        {
            for (int i = 1; i < frames.Length; i++)
            {
                ref readonly CrossSectionFrame f0 = ref frames[i - 1];
                ref readonly CrossSectionFrame f1 = ref frames[i];
                float v0 = f0.DistAlong * UvScale;
                float v1 = f1.DistAlong * UvScale;
                Vector3 avgRight = (f0.Right + f1.Right).normalized;
                if (avgRight.sqrMagnitude < 1e-4f) avgRight = f0.Right;

                // Left parapet inner face (facing +Right, slightly up)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UInnerL, f0.YDeckTop),
                    PointOnFrame(f1, f1.UInnerL, f1.YDeckTop),
                    PointOnFrame(f1, f1.UInnerTopL, f1.YParapetTop),
                    PointOnFrame(f0, f0.UInnerTopL, f0.YParapetTop),
                    avgRight, 0f, ParapetHeight * UvScale, v0, v1);

                // Left parapet top face (facing +Up)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UInnerTopL, f0.YParapetTop),
                    PointOnFrame(f1, f1.UInnerTopL, f1.YParapetTop),
                    PointOnFrame(f1, f1.UOuterL, f1.YParapetTop),
                    PointOnFrame(f0, f0.UOuterL, f0.YParapetTop),
                    Vector3.up, 0f, ParapetThickness * UvScale, v0, v1);

                // Left outer fascia + parapet wall (facing -Right)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UOuterL, f0.YParapetTop),
                    PointOnFrame(f1, f1.UOuterL, f1.YParapetTop),
                    PointOnFrame(f1, f1.UOuterL, f1.YFasciaBot),
                    PointOnFrame(f0, f0.UOuterL, f0.YFasciaBot),
                    -avgRight, 0f, (ParapetHeight - FasciaBottomOffset) * UvScale, v0, v1);

                // Left cantilever wing underside (facing down & slightly -Right)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UOuterL, f0.YFasciaBot),
                    PointOnFrame(f1, f1.UOuterL, f1.YFasciaBot),
                    PointOnFrame(f1, f1.UWebTopL, f1.YWingSoffit),
                    PointOnFrame(f0, f0.UWebTopL, f0.YWingSoffit),
                    (Vector3.down - avgRight * 0.25f).normalized,
                    0f, (f0.UWebTopL - f0.UOuterL) * UvScale, v0, v1);

                // Left sloped box-girder web (facing -Right & down)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UWebTopL, f0.YWingSoffit),
                    PointOnFrame(f1, f1.UWebTopL, f1.YWingSoffit),
                    PointOnFrame(f1, f1.UWebBotL, f1.YDeckBot),
                    PointOnFrame(f0, f0.UWebBotL, f0.YDeckBot),
                    (-avgRight + Vector3.down).normalized,
                    0f, 1.0f * UvScale, v0, v1);

                // Flat box-girder bottom soffit (facing straight -Up / Vector3.down)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UWebBotL, f0.YDeckBot),
                    PointOnFrame(f1, f1.UWebBotL, f1.YDeckBot),
                    PointOnFrame(f1, f1.UWebBotR, f1.YDeckBot),
                    PointOnFrame(f0, f0.UWebBotR, f0.YDeckBot),
                    Vector3.down,
                    f0.UWebBotL * UvScale, f0.UWebBotR * UvScale, v0, v1);

                // Right sloped box-girder web (facing +Right & down)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UWebBotR, f0.YDeckBot),
                    PointOnFrame(f1, f1.UWebBotR, f1.YDeckBot),
                    PointOnFrame(f1, f1.UWebTopR, f1.YWingSoffit),
                    PointOnFrame(f0, f0.UWebTopR, f0.YWingSoffit),
                    (avgRight + Vector3.down).normalized,
                    0f, 1.0f * UvScale, v0, v1);

                // Right cantilever wing underside (facing down & slightly +Right)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UWebTopR, f0.YWingSoffit),
                    PointOnFrame(f1, f1.UWebTopR, f1.YWingSoffit),
                    PointOnFrame(f1, f1.UOuterR, f1.YFasciaBot),
                    PointOnFrame(f0, f0.UOuterR, f0.YFasciaBot),
                    (Vector3.down + avgRight * 0.25f).normalized,
                    0f, (f0.UOuterR - f0.UWebTopR) * UvScale, v0, v1);

                // Right outer fascia + parapet wall (facing +Right)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UOuterR, f0.YFasciaBot),
                    PointOnFrame(f1, f1.UOuterR, f1.YFasciaBot),
                    PointOnFrame(f1, f1.UOuterR, f1.YParapetTop),
                    PointOnFrame(f0, f0.UOuterR, f0.YParapetTop),
                    avgRight, 0f, (ParapetHeight - FasciaBottomOffset) * UvScale, v0, v1);

                // Right parapet top face (facing +Up)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UOuterR, f0.YParapetTop),
                    PointOnFrame(f1, f1.UOuterR, f1.YParapetTop),
                    PointOnFrame(f1, f1.UInnerTopR, f1.YParapetTop),
                    PointOnFrame(f0, f0.UInnerTopR, f0.YParapetTop),
                    Vector3.up, 0f, ParapetThickness * UvScale, v0, v1);

                // Right parapet inner face (facing -Right, slightly up)
                AddExtrudedQuad(bp,
                    PointOnFrame(f0, f0.UInnerTopR, f0.YParapetTop),
                    PointOnFrame(f1, f1.UInnerTopR, f1.YParapetTop),
                    PointOnFrame(f1, f1.UInnerR, f1.YDeckTop),
                    PointOnFrame(f0, f0.UInnerR, f0.YDeckTop),
                    -avgRight, 0f, ParapetHeight * UvScale, v0, v1);

                // Solid deck top slab tucked 2 cm beneath asphalt to prevent gaps at grazing angles
                if (emitTopUnderSlab)
                {
                    AddExtrudedQuad(bp,
                        PointOnFrame(f0, f0.UInnerL, f0.YDeckTop),
                        PointOnFrame(f1, f1.UInnerL, f1.YDeckTop),
                        PointOnFrame(f1, f1.UInnerR, f1.YDeckTop),
                        PointOnFrame(f0, f0.UInnerR, f0.YDeckTop),
                        Vector3.up,
                        f0.UInnerL * UvScale, f0.UInnerR * UvScale, v0, v1);
                }
            }
        }

        private static void EmitEndCap(MeshBlueprint bp, in CrossSectionFrame f, bool isStart)
        {
            Vector3 outward = isStart ? -f.Forward : f.Forward;

            // Left parapet end
            AddPlanarCapQuad(bp,
                PointOnFrame(f, f.UOuterL, f.YDeckTop),
                PointOnFrame(f, f.UInnerL, f.YDeckTop),
                PointOnFrame(f, f.UInnerTopL, f.YParapetTop),
                PointOnFrame(f, f.UOuterL, f.YParapetTop),
                outward, f.UOuterL, f.UInnerL, f.YDeckTop, f.YParapetTop);

            // Right parapet end
            AddPlanarCapQuad(bp,
                PointOnFrame(f, f.UInnerR, f.YDeckTop),
                PointOnFrame(f, f.UOuterR, f.YDeckTop),
                PointOnFrame(f, f.UOuterR, f.YParapetTop),
                PointOnFrame(f, f.UInnerTopR, f.YParapetTop),
                outward, f.UInnerR, f.UOuterR, f.YDeckTop, f.YParapetTop);

            // Upper deck flange
            AddPlanarCapQuad(bp,
                PointOnFrame(f, f.UOuterL, f.YFasciaBot),
                PointOnFrame(f, f.UOuterR, f.YFasciaBot),
                PointOnFrame(f, f.UOuterR, f.YDeckTop),
                PointOnFrame(f, f.UOuterL, f.YDeckTop),
                outward, f.UOuterL, f.UOuterR, f.YFasciaBot, f.YDeckTop);

            // Cantilever wing transition trapezoid
            AddPlanarCapQuad(bp,
                PointOnFrame(f, f.UWebTopL, f.YWingSoffit),
                PointOnFrame(f, f.UWebTopR, f.YWingSoffit),
                PointOnFrame(f, f.UOuterR, f.YFasciaBot),
                PointOnFrame(f, f.UOuterL, f.YFasciaBot),
                outward, f.UWebTopL, f.UWebTopR, f.YWingSoffit, f.YFasciaBot);

            // Lower box-girder web trapezoid
            AddPlanarCapQuad(bp,
                PointOnFrame(f, f.UWebBotL, f.YDeckBot),
                PointOnFrame(f, f.UWebBotR, f.YDeckBot),
                PointOnFrame(f, f.UWebTopR, f.YWingSoffit),
                PointOnFrame(f, f.UWebTopL, f.YWingSoffit),
                outward, f.UWebBotL, f.UWebBotR, f.YDeckBot, f.YWingSoffit);
        }

        private static void PlaceSegmentPiers(
            MeshBlueprint bp,
            CanonicalRoadSegment seg,
            CrossSectionFrame[] frames,
            float totalLen,
            bool continuesAtStart,
            long startNeighborId,
            bool continuesAtEnd,
            long endNeighborId,
            List<GroundRoadObstacle> groundRoads,
            List<WaterObstacle> waterObstacles,
            List<Vector2> placedPiers)
        {
            if (totalLen < 4.0f) return;

            // Keep piers tucked inside unconnected ends and avoid doubling up across connected junctions.
            float minDist = continuesAtStart
                ? (seg.SegmentId < startNeighborId ? 0.5f : 2.5f)
                : 2.5f;
            float maxDist = continuesAtEnd
                ? (seg.SegmentId < endNeighborId ? totalLen - 0.5f : totalLen - 2.5f)
                : totalLen - 2.5f;

            if (maxDist < minDist) return;

            // Deterministic world-space phase along canonical corridor axis so adjacent segments share one 26 m lattice.
            Vector3 chord = frames[frames.Length - 1].Center - frames[0].Center;
            chord.y = 0f;
            Vector3 axis = chord.sqrMagnitude > 1e-4f ? chord.normalized : frames[0].Forward;
            bool flipped = axis.x < -1e-4f || (Mathf.Abs(axis.x) <= 1e-4f && axis.z < 0f);
            Vector3 canonAxis = flipped ? -axis : axis;

            float projStart = Vector3.Dot(new Vector3(frames[0].Center.x, 0f, frames[0].Center.z), canonAxis);
            float phase = ((projStart % PierSpacing) + PierSpacing) % PierSpacing;
            float firstDist = flipped
                ? phase
                : (PierSpacing - phase) % PierSpacing;

            while (firstDist < minDist) firstDist += PierSpacing;

            var placedStationDists = new List<float>(8);
            for (float baseDist = firstDist; baseDist <= maxDist + 1e-3f; baseDist += PierSpacing)
            {
                if (TryPlacePierAtStation(
                    bp, frames, baseDist, minDist, maxDist,
                    groundRoads, waterObstacles, placedPiers, placedStationDists, out float placedDist))
                {
                    placedStationDists.Add(placedDist);
                }
            }

            // Support open viaduct abutments/terminations so free end caps do not cantilever > 12 m in mid-air.
            if (!continuesAtStart && totalLen >= 8.0f && !HasNearbyStation(placedStationDists, 3.5f, PierSameSegmentMinSpacing))
            {
                float endDist = Mathf.Clamp(3.5f, minDist, maxDist);
                if (TryPlacePierAtStation(
                    bp, frames, endDist, minDist, maxDist,
                    groundRoads, waterObstacles, placedPiers, placedStationDists, out float placedDist))
                {
                    placedStationDists.Add(placedDist);
                }
            }

            if (!continuesAtEnd && totalLen >= 8.0f && !HasNearbyStation(placedStationDists, totalLen - 3.5f, PierSameSegmentMinSpacing))
            {
                float endDist = Mathf.Clamp(totalLen - 3.5f, minDist, maxDist);
                if (TryPlacePierAtStation(
                    bp, frames, endDist, minDist, maxDist,
                    groundRoads, waterObstacles, placedPiers, placedStationDists, out float placedDist))
                {
                    placedStationDists.Add(placedDist);
                }
            }

            // Isolated short elevated segment where world lattice had no station inside [minDist, maxDist]:
            // try deterministic midpoint / approach stations while still enforcing full collision avoidance.
            if (placedStationDists.Count == 0 && !continuesAtStart && !continuesAtEnd && totalLen >= 12.0f)
            {
                float mid = totalLen * 0.5f;
                if (TryPlacePierAtStation(
                    bp, frames, mid, minDist, maxDist,
                    groundRoads, waterObstacles, placedPiers, placedStationDists, out float placedDist))
                {
                    placedStationDists.Add(placedDist);
                }
            }
        }

        private static bool HasNearbyStation(List<float> stations, float targetDist, float minGap)
        {
            for (int i = 0; i < stations.Count; i++)
            {
                if (Mathf.Abs(stations[i] - targetDist) < minGap)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 3-tier pier placement with collision avoidance:
        /// 1) Centered T-pier with longitudinal nudges {0, +4, -4, +8, -8};
        /// 2) Laterally shifted eccentric/cantilever T-pier onto adjacent clear median or verge
        ///    (handles elevated viaducts running longitudinally above parallel ground carriageways);
        /// 3) Two-column straddle-bent / portal frame pier spanning outside wide parallel ground roads.
        /// </summary>
        private static bool TryPlacePierAtStation(
            MeshBlueprint bp,
            CrossSectionFrame[] frames,
            float baseDist,
            float minDist,
            float maxDist,
            List<GroundRoadObstacle> groundRoads,
            List<WaterObstacle> waterObstacles,
            List<Vector2> placedPiers,
            List<float> placedStationDists,
            out float placedDist)
        {
            placedDist = baseDist;

            // Tier 1: Centered T-pier with longitudinal nudges
            for (int n = 0; n < PierNudgeOffsets.Length; n++)
            {
                float candDist = baseDist + PierNudgeOffsets[n];
                if (candDist < minDist || candDist > maxDist) continue;
                if (HasNearbyStation(placedStationDists, candDist, PierSameSegmentMinSpacing)) continue;

                CrossSectionFrame f = SampleFrameAtDistance(frames, candDist);
                float centerU = 0.5f * (f.UOuterL + f.UOuterR);
                Vector3 pierCenter = PointOnFrame(f, centerU, 0f);
                Vector2 p2 = new Vector2(pierCenter.x, pierCenter.z);

                if (!IsPierSpotClear(p2, groundRoads, waterObstacles, placedPiers))
                    continue;

                EmitTPier(bp, f, centerU, centerU);
                placedPiers.Add(p2);
                placedDist = candDist;
                return true;
            }

            // Tier 2: Laterally shifted eccentric/cantilever T-pier onto clear median or verge
            for (int n = 0; n < LateralNudgeLongitudinalOffsets.Length; n++)
            {
                float candDist = baseDist + LateralNudgeLongitudinalOffsets[n];
                if (candDist < minDist || candDist > maxDist) continue;
                if (HasNearbyStation(placedStationDists, candDist, PierSameSegmentMinSpacing)) continue;

                CrossSectionFrame f = SampleFrameAtDistance(frames, candDist);
                float centerU = 0.5f * (f.UOuterL + f.UOuterR);
                float outerSpan = f.UOuterR - f.UOuterL;
                float maxLateral = outerSpan * 0.5f + 3.5f;

                for (int l = 0; l < PierLateralSearchOffsets.Length; l++)
                {
                    float du = PierLateralSearchOffsets[l];
                    if (Mathf.Abs(du) > maxLateral) continue;

                    float shaftU = centerU + du;
                    Vector3 pierCenter = PointOnFrame(f, shaftU, 0f);
                    Vector2 p2 = new Vector2(pierCenter.x, pierCenter.z);

                    if (!IsPierSpotClear(p2, groundRoads, waterObstacles, placedPiers))
                        continue;

                    EmitTPier(bp, f, centerU, shaftU);
                    placedPiers.Add(p2);
                    placedDist = candDist;
                    return true;
                }
            }

            // Tier 3: Two-column straddle-bent / portal frame pier spanning outside wide parallel ground roads
            float portalDist = Mathf.Clamp(baseDist, minDist, maxDist);
            if (!HasNearbyStation(placedStationDists, portalDist, PierSameSegmentMinSpacing))
            {
                CrossSectionFrame f = SampleFrameAtDistance(frames, portalDist);
                float centerU = 0.5f * (f.UOuterL + f.UOuterR);
                float outerSpan = f.UOuterR - f.UOuterL;
                float startDist = outerSpan * 0.45f;
                float maxSideDist = outerSpan * 0.5f + 12.0f;

                bool foundLeft = false;
                float bestLeftD = 0f;
                Vector2 bestLeftP = default;
                for (float d = startDist; d <= maxSideDist + 1e-3f; d += 1.0f)
                {
                    Vector3 pos = PointOnFrame(f, centerU - d, 0f);
                    Vector2 p2 = new Vector2(pos.x, pos.z);
                    if (IsPierSpotClear(p2, groundRoads, waterObstacles, placedPiers))
                    {
                        foundLeft = true;
                        bestLeftD = d;
                        bestLeftP = p2;
                        break;
                    }
                }

                if (foundLeft)
                {
                    bool foundRight = false;
                    float bestRightD = 0f;
                    Vector2 bestRightP = default;
                    for (float d = startDist; d <= maxSideDist + 1e-3f; d += 1.0f)
                    {
                        Vector3 pos = PointOnFrame(f, centerU + d, 0f);
                        Vector2 p2 = new Vector2(pos.x, pos.z);
                        if (IsPierSpotClear(p2, groundRoads, waterObstacles, placedPiers))
                        {
                            foundRight = true;
                            bestRightD = d;
                            bestRightP = p2;
                            break;
                        }
                    }

                    if (foundRight && (bestLeftD + bestRightD) <= outerSpan + 18.0f)
                    {
                        EmitPortalPier(bp, f, centerU, centerU - bestLeftD, centerU + bestRightD);
                        placedPiers.Add(bestLeftP);
                        placedPiers.Add(bestRightP);
                        placedDist = portalDist;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsPierSpotClear(
            Vector2 p2,
            List<GroundRoadObstacle> groundRoads,
            List<WaterObstacle> waterObstacles,
            List<Vector2> placedPiers)
        {
            float minSepSq = PierMinSeparation * PierMinSeparation;
            for (int i = 0; i < placedPiers.Count; i++)
            {
                if ((p2 - placedPiers[i]).sqrMagnitude < minSepSq)
                    return false;
            }

            for (int i = 0; i < groundRoads.Count; i++)
            {
                GroundRoadObstacle road = groundRoads[i];
                if (p2.x < road.MinX || p2.x > road.MaxX || p2.y < road.MinZ || p2.y > road.MaxZ)
                    continue;

                Vector3[] poly = road.Polyline;
                for (int k = 1; k < poly.Length; k++)
                {
                    Vector2 a = new Vector2(poly[k - 1].x, poly[k - 1].z);
                    Vector2 b = new Vector2(poly[k].x, poly[k].z);
                    if (PolylineMath2D.DistSqPointToSegment(p2, a, b) < road.ClearanceRadiusSq)
                        return false;
                }
            }

            for (int i = 0; i < waterObstacles.Count; i++)
            {
                WaterObstacle water = waterObstacles[i];
                if (p2.x < water.MinX || p2.x > water.MaxX || p2.y < water.MinZ || p2.y > water.MaxZ)
                    continue;

                if (water.IsArea)
                {
                    bool inOuter = PolylineMath2D.IsPointInPolygonXZ(p2, water.OuterPolygon);
                    bool inHole = false;
                    if (inOuter && water.InnerHoles != null)
                    {
                        for (int h = 0; h < water.InnerHoles.Count; h++)
                        {
                            var ring = water.InnerHoles[h]?.Points;
                            if (ring != null && ring.Length >= 3 && PolylineMath2D.IsPointInPolygonXZ(p2, ring))
                            {
                                inHole = true;
                                break;
                            }
                        }
                    }

                    if (inOuter && !inHole) return false;

                    // Keep pier column clear of the shoreline edge as well.
                    Vector3[] outer = water.OuterPolygon;
                    for (int k = 0; k < outer.Length; k++)
                    {
                        Vector3 v0 = outer[k];
                        Vector3 v1 = outer[(k + 1) % outer.Length];
                        if (PolylineMath2D.DistSqPointToSegment(p2, new Vector2(v0.x, v0.z), new Vector2(v1.x, v1.z)) < water.ClearanceRadiusSq)
                            return false;
                    }
                }
                else
                {
                    Vector3[] line = water.Centerline;
                    for (int k = 1; k < line.Length; k++)
                    {
                        Vector2 a = new Vector2(line[k - 1].x, line[k - 1].z);
                        Vector2 b = new Vector2(line[k].x, line[k].z);
                        if (PolylineMath2D.DistSqPointToSegment(p2, a, b) < water.ClearanceRadiusSq)
                            return false;
                    }
                }
            }

            return true;
        }

        private static void EmitTPier(MeshBlueprint bp, in CrossSectionFrame f, float centerU, float shaftU)
        {
            float deckBottomY = f.YDeckBot;
            float capTopY = deckBottomY + 0.02f;
            float capBottomY = deckBottomY - PierCapHeight;
            float capTipBottomY = deckBottomY - PierCapTipHeight;
            float shaftTopY = deckBottomY - (PierCapHeight - 0.05f);
            float shaftBottomY = PierGroundAnchorY;

            if (shaftTopY <= shaftBottomY + 0.10f) return;

            float outerSpan = f.UOuterR - f.UOuterL;
            float shaftHalfAcross = PierShaftWidthAcross * 0.5f;
            float shaftHalfAlong = PierShaftLengthAlong * 0.5f;
            float capHalfAcross = Mathf.Max(shaftHalfAcross + 0.35f, outerSpan * PierCapDeckWidthRatio * 0.5f);
            float capHalfAlong = PierCapLengthAlong * 0.5f;

            float shaftMinU = shaftU - shaftHalfAcross;
            float shaftMaxU = shaftU + shaftHalfAcross;
            float capMinU = Mathf.Min(centerU - capHalfAcross, shaftMinU - 0.25f);
            float capMaxU = Mathf.Max(centerU + capHalfAcross, shaftMaxU + 0.25f);

            Vector3 frameOrigin = new Vector3(f.Center.x, 0f, f.Center.z);
            Vector3 right = f.Right;
            Vector3 fwd = f.Forward;

            Vector3 Pt(float u, float y, float w) =>
                new Vector3(
                    frameOrigin.x + right.x * u + fwd.x * w,
                    y,
                    frameOrigin.z + right.z * u + fwd.z * w);

            // --- 1. Vertical concrete shaft (from y = -0.15 m up into cap) ---
            EmitColumnShaft(bp, frameOrigin, right, fwd, shaftMinU, shaftMaxU, shaftBottomY, shaftTopY, shaftHalfAlong);

            // --- 2. Haunched T-head / cantilever pier cap directly under box-girder soffit ---
            float capW = (capMaxU - capMinU) * UvScale;
            float capL = PierCapLengthAlong * UvScale;
            float shaftW = (shaftMaxU - shaftMinU) * UvScale;
            float leftHaunchSpan = (shaftMinU - capMinU) * UvScale;
            float rightHaunchSpan = (capMaxU - shaftMaxU) * UvScale;

            for (int side = -1; side <= 1; side += 2)
            {
                float w = side * capHalfAlong;
                Vector3 nrm = side > 0 ? fwd : -fwd;

                Vector3 outerTipTopL = Pt(capMinU, capTopY, w);
                Vector3 outerTipBotL = Pt(capMinU, capTipBottomY, w);
                Vector3 shaftTopL = Pt(shaftMinU, capTopY, w);
                Vector3 shaftBotL = Pt(shaftMinU, capBottomY, w);
                Vector3 shaftTopR = Pt(shaftMaxU, capTopY, w);
                Vector3 shaftBotR = Pt(shaftMaxU, capBottomY, w);
                Vector3 outerTipTopR = Pt(capMaxU, capTopY, w);
                Vector3 outerTipBotR = Pt(capMaxU, capTipBottomY, w);

                AddQuad(bp, outerTipBotL, shaftBotL, shaftTopL, outerTipTopL, nrm, 0f, leftHaunchSpan, 0f, PierCapHeight * UvScale);
                AddQuad(bp, shaftBotL, shaftBotR, shaftTopR, shaftTopL, nrm, 0f, shaftW, 0f, PierCapHeight * UvScale);
                AddQuad(bp, shaftBotR, outerTipBotR, outerTipTopR, shaftTopR, nrm, 0f, rightHaunchSpan, 0f, PierCapHeight * UvScale);
            }

            // Cap top face (under deck)
            AddQuad(bp,
                Pt(capMinU, capTopY, -capHalfAlong),
                Pt(capMinU, capTopY, +capHalfAlong),
                Pt(capMaxU, capTopY, +capHalfAlong),
                Pt(capMaxU, capTopY, -capHalfAlong),
                Vector3.up, 0f, capW, 0f, capL);

            // Cap left & right end faces
            AddQuad(bp,
                Pt(capMinU, capTipBottomY, +capHalfAlong),
                Pt(capMinU, capTipBottomY, -capHalfAlong),
                Pt(capMinU, capTopY, -capHalfAlong),
                Pt(capMinU, capTopY, +capHalfAlong),
                -right, 0f, capL, 0f, PierCapTipHeight * UvScale);

            AddQuad(bp,
                Pt(capMaxU, capTipBottomY, -capHalfAlong),
                Pt(capMaxU, capTipBottomY, +capHalfAlong),
                Pt(capMaxU, capTopY, +capHalfAlong),
                Pt(capMaxU, capTopY, -capHalfAlong),
                right, 0f, capL, 0f, PierCapTipHeight * UvScale);

            // Cap left & right sloped haunch undersides + center soffit
            AddQuad(bp,
                Pt(capMinU, capTipBottomY, -capHalfAlong),
                Pt(capMinU, capTipBottomY, +capHalfAlong),
                Pt(shaftMinU, capBottomY, +capHalfAlong),
                Pt(shaftMinU, capBottomY, -capHalfAlong),
                (Vector3.down - right * 0.35f).normalized, 0f, capL, 0f, leftHaunchSpan);

            AddQuad(bp,
                Pt(shaftMinU, capBottomY, -capHalfAlong),
                Pt(shaftMinU, capBottomY, +capHalfAlong),
                Pt(shaftMaxU, capBottomY, +capHalfAlong),
                Pt(shaftMaxU, capBottomY, -capHalfAlong),
                Vector3.down, 0f, capL, 0f, shaftW);

            AddQuad(bp,
                Pt(shaftMaxU, capBottomY, -capHalfAlong),
                Pt(shaftMaxU, capBottomY, +capHalfAlong),
                Pt(capMaxU, capTipBottomY, +capHalfAlong),
                Pt(capMaxU, capTipBottomY, -capHalfAlong),
                (Vector3.down + right * 0.35f).normalized, 0f, capL, 0f, rightHaunchSpan);
        }

        private static void EmitPortalPier(MeshBlueprint bp, in CrossSectionFrame f, float centerU, float leftShaftU, float rightShaftU)
        {
            float deckBottomY = f.YDeckBot;
            float beamTopY = deckBottomY + 0.02f;
            float beamBottomY = deckBottomY - PortalBeamHeight;
            float shaftTopY = beamBottomY + 0.05f;
            float shaftBottomY = PierGroundAnchorY;

            if (shaftTopY <= shaftBottomY + 0.10f) return;

            float outerSpan = f.UOuterR - f.UOuterL;
            float colHalfAcross = PortalColumnWidthAcross * 0.5f;
            float shaftHalfAlong = PierShaftLengthAlong * 0.5f;
            float capHalfAcross = Mathf.Max(colHalfAcross + 0.35f, outerSpan * PierCapDeckWidthRatio * 0.5f);
            float beamHalfAlong = PierCapLengthAlong * 0.5f;

            float beamMinU = Mathf.Min(leftShaftU - colHalfAcross - 0.20f, centerU - capHalfAcross);
            float beamMaxU = Mathf.Max(rightShaftU + colHalfAcross + 0.20f, centerU + capHalfAcross);

            Vector3 frameOrigin = new Vector3(f.Center.x, 0f, f.Center.z);
            Vector3 right = f.Right;
            Vector3 fwd = f.Forward;

            // Left & right vertical straddle columns anchored at y = -0.15 m
            EmitColumnShaft(bp, frameOrigin, right, fwd,
                leftShaftU - colHalfAcross, leftShaftU + colHalfAcross, shaftBottomY, shaftTopY, shaftHalfAlong);
            EmitColumnShaft(bp, frameOrigin, right, fwd,
                rightShaftU - colHalfAcross, rightShaftU + colHalfAcross, shaftBottomY, shaftTopY, shaftHalfAlong);

            // Continuous horizontal concrete crosshead beam spanning both columns under the box-girder soffit
            Vector3 Pt(float u, float y, float w) =>
                new Vector3(
                    frameOrigin.x + right.x * u + fwd.x * w,
                    y,
                    frameOrigin.z + right.z * u + fwd.z * w);

            float beamW = (beamMaxU - beamMinU) * UvScale;
            float beamH = (beamTopY - beamBottomY) * UvScale;
            float beamL = PierCapLengthAlong * UvScale;

            Vector3 b0 = Pt(beamMinU, beamBottomY, -beamHalfAlong);
            Vector3 b1 = Pt(beamMaxU, beamBottomY, -beamHalfAlong);
            Vector3 b2 = Pt(beamMaxU, beamBottomY, +beamHalfAlong);
            Vector3 b3 = Pt(beamMinU, beamBottomY, +beamHalfAlong);

            Vector3 t0 = Pt(beamMinU, beamTopY, -beamHalfAlong);
            Vector3 t1 = Pt(beamMaxU, beamTopY, -beamHalfAlong);
            Vector3 t2 = Pt(beamMaxU, beamTopY, +beamHalfAlong);
            Vector3 t3 = Pt(beamMinU, beamTopY, +beamHalfAlong);

            AddQuad(bp, b0, b1, t1, t0, -fwd, 0f, beamW, 0f, beamH);
            AddQuad(bp, b2, b3, t3, t2, fwd, 0f, beamW, 0f, beamH);
            AddQuad(bp, b3, b0, t0, t3, -right, 0f, beamL, 0f, beamH);
            AddQuad(bp, b1, b2, t2, t1, right, 0f, beamL, 0f, beamH);
            AddQuad(bp, t0, t3, t2, t1, Vector3.up, 0f, beamW, 0f, beamL);
            AddQuad(bp, b0, b3, b2, b1, Vector3.down, 0f, beamW, 0f, beamL);
        }

        private static void EmitColumnShaft(
            MeshBlueprint bp,
            Vector3 frameOrigin,
            Vector3 right,
            Vector3 fwd,
            float uMin,
            float uMax,
            float yMin,
            float yMax,
            float halfAlong)
        {
            Vector3 Pt(float u, float y, float w) =>
                new Vector3(
                    frameOrigin.x + right.x * u + fwd.x * w,
                    y,
                    frameOrigin.z + right.z * u + fwd.z * w);

            Vector3 sb0 = Pt(uMin, yMin, -halfAlong);
            Vector3 sb1 = Pt(uMax, yMin, -halfAlong);
            Vector3 sb2 = Pt(uMax, yMin, +halfAlong);
            Vector3 sb3 = Pt(uMin, yMin, +halfAlong);

            Vector3 st0 = Pt(uMin, yMax, -halfAlong);
            Vector3 st1 = Pt(uMax, yMax, -halfAlong);
            Vector3 st2 = Pt(uMax, yMax, +halfAlong);
            Vector3 st3 = Pt(uMin, yMax, +halfAlong);

            float shaftH = (yMax - yMin) * UvScale;
            float shaftW = (uMax - uMin) * UvScale;
            float shaftL = (halfAlong * 2f) * UvScale;

            AddQuad(bp, sb0, sb1, st1, st0, -fwd, 0f, shaftW, 0f, shaftH);
            AddQuad(bp, sb1, sb2, st2, st1, right, 0f, shaftL, 0f, shaftH);
            AddQuad(bp, sb2, sb3, st3, st2, fwd, 0f, shaftW, 0f, shaftH);
            AddQuad(bp, sb3, sb0, st0, st3, -right, 0f, shaftL, 0f, shaftH);
            AddQuad(bp, sb0, sb3, sb2, sb1, Vector3.down, 0f, shaftW, 0f, shaftL);
        }

        private static CrossSectionFrame SampleFrameAtDistance(CrossSectionFrame[] frames, float targetDist)
        {
            if (targetDist <= frames[0].DistAlong) return frames[0];
            int last = frames.Length - 1;
            if (targetDist >= frames[last].DistAlong) return frames[last];

            for (int i = 1; i < frames.Length; i++)
            {
                if (frames[i].DistAlong >= targetDist)
                {
                    ref readonly CrossSectionFrame a = ref frames[i - 1];
                    ref readonly CrossSectionFrame b = ref frames[i];
                    float span = b.DistAlong - a.DistAlong;
                    float t = span > 1e-4f ? Mathf.Clamp01((targetDist - a.DistAlong) / span) : 0f;

                    Vector3 fwd = Vector3.Lerp(a.Forward, b.Forward, t);
                    fwd.y = 0f;
                    fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : a.Forward;
                    Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                    if (right.sqrMagnitude < 1e-4f) right = a.Right;

                    return new CrossSectionFrame
                    {
                        Center = Vector3.Lerp(a.Center, b.Center, t),
                        Forward = fwd,
                        Right = right,
                        DistAlong = targetDist,
                        LeftOff = Mathf.Lerp(a.LeftOff, b.LeftOff, t),
                        RightOff = Mathf.Lerp(a.RightOff, b.RightOff, t),
                        UOuterL = Mathf.Lerp(a.UOuterL, b.UOuterL, t),
                        UInnerL = Mathf.Lerp(a.UInnerL, b.UInnerL, t),
                        UInnerTopL = Mathf.Lerp(a.UInnerTopL, b.UInnerTopL, t),
                        UWebTopL = Mathf.Lerp(a.UWebTopL, b.UWebTopL, t),
                        UWebBotL = Mathf.Lerp(a.UWebBotL, b.UWebBotL, t),
                        UWebBotR = Mathf.Lerp(a.UWebBotR, b.UWebBotR, t),
                        UWebTopR = Mathf.Lerp(a.UWebTopR, b.UWebTopR, t),
                        UInnerTopR = Mathf.Lerp(a.UInnerTopR, b.UInnerTopR, t),
                        UInnerR = Mathf.Lerp(a.UInnerR, b.UInnerR, t),
                        UOuterR = Mathf.Lerp(a.UOuterR, b.UOuterR, t),
                        YParapetTop = Mathf.Lerp(a.YParapetTop, b.YParapetTop, t),
                        YDeckTop = Mathf.Lerp(a.YDeckTop, b.YDeckTop, t),
                        YFasciaBot = Mathf.Lerp(a.YFasciaBot, b.YFasciaBot, t),
                        YWingSoffit = Mathf.Lerp(a.YWingSoffit, b.YWingSoffit, t),
                        YDeckBot = Mathf.Lerp(a.YDeckBot, b.YDeckBot, t)
                    };
                }
            }

            return frames[last];
        }

        private static bool HasStraightElevatedContinuation(
            CanonicalRoadSegment seg,
            bool atStart,
            sbyte effLayer,
            IReadOnlyList<CanonicalRoadSegment> contextSegments,
            out long bestNeighborId)
        {
            bestNeighborId = long.MaxValue;
            if (contextSegments == null || seg?.Polyline == null || seg.Polyline.Length < 2)
                return false;

            ulong nodeId = atStart ? seg.StartNodeId : seg.EndNodeId;
            Vector3 endpoint = atStart ? seg.Polyline[0] : seg.Polyline[seg.Polyline.Length - 1];
            Vector3 dirSelfInto = atStart
                ? PolylineMath2D.FlattenNormalize(seg.Polyline[1] - seg.Polyline[0])
                : PolylineMath2D.FlattenNormalize(seg.Polyline[seg.Polyline.Length - 2] - seg.Polyline[seg.Polyline.Length - 1]);
            if (dirSelfInto.sqrMagnitude < 1e-4f) return false;

            bool found = false;
            for (int i = 0; i < contextSegments.Count; i++)
            {
                var other = contextSegments[i];
                if (other == null || other.SegmentId == seg.SegmentId || !IsViaductEligible(other))
                    continue;
                if (BridgeElevationResolver.ResolveEffectiveLayer(other, contextSegments) != effLayer)
                    continue;

                bool matchStart = (nodeId != 0UL && other.StartNodeId == nodeId)
                    || PolylineMath2D.SqrDistXZ(endpoint, other.Polyline[0]) <= EndpointConnectTolSq;
                bool matchEnd = (nodeId != 0UL && other.EndNodeId == nodeId)
                    || PolylineMath2D.SqrDistXZ(endpoint, other.Polyline[other.Polyline.Length - 1]) <= EndpointConnectTolSq;

                if (!matchStart && !matchEnd) continue;

                Vector3 dirOtherInto = matchStart
                    ? PolylineMath2D.FlattenNormalize(other.Polyline[1] - other.Polyline[0])
                    : PolylineMath2D.FlattenNormalize(other.Polyline[other.Polyline.Length - 2] - other.Polyline[other.Polyline.Length - 1]);
                if (dirOtherInto.sqrMagnitude < 1e-4f) continue;

                if (Vector3.Dot(dirSelfInto, dirOtherInto) < ContinuationMinDot)
                {
                    found = true;
                    if (other.SegmentId < bestNeighborId) bestNeighborId = other.SegmentId;
                }
            }

            return found;
        }

        private static List<GroundRoadObstacle> BuildGroundRoadObstacles(IReadOnlyList<CanonicalRoadSegment> segments)
        {
            var list = new List<GroundRoadObstacle>();
            if (segments == null) return list;

            for (int i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                if (seg == null || seg.IsTunnel || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;
                if (!IsVehicular(seg.RoadClass)) continue;

                bool isGround = seg.Layer == 0 || BridgeElevationResolver.ResolveEffectiveLayer(seg, segments) == 0;
                if (!isGround) continue;

                RoadWidthTaperSolver.GetBaseOffsets(seg, out float leftOff, out float rightOff);
                float halfWidth = Mathf.Max(leftOff, rightOff);
                float clearance = halfWidth + PierGroundRoadClearanceMargin;

                ComputeAabbXZ(seg.Polyline, clearance, out float minX, out float maxX, out float minZ, out float maxZ);
                list.Add(new GroundRoadObstacle
                {
                    Polyline = seg.Polyline,
                    ClearanceRadiusSq = clearance * clearance,
                    MinX = minX,
                    MaxX = maxX,
                    MinZ = minZ,
                    MaxZ = maxZ
                });
            }

            return list;
        }

        private static List<WaterObstacle> BuildWaterObstacles(IReadOnlyList<CanonicalWaterBody> waterBodies)
        {
            var list = new List<WaterObstacle>();
            if (waterBodies == null) return list;

            for (int i = 0; i < waterBodies.Count; i++)
            {
                var wb = waterBodies[i];
                if (wb == null) continue;

                if (wb.IsArea)
                {
                    if (wb.OuterPolygonLocal == null || wb.OuterPolygonLocal.Length < 3) continue;
                    float pad = PierWaterClearanceMargin;
                    ComputeAabbXZ(wb.OuterPolygonLocal, pad, out float minX, out float maxX, out float minZ, out float maxZ);
                    list.Add(new WaterObstacle
                    {
                        IsArea = true,
                        OuterPolygon = wb.OuterPolygonLocal,
                        InnerHoles = wb.InnerHoles,
                        ClearanceRadiusSq = pad * pad,
                        MinX = minX,
                        MaxX = maxX,
                        MinZ = minZ,
                        MaxZ = maxZ
                    });
                }
                else
                {
                    if (wb.CenterlineLocal == null || wb.CenterlineLocal.Length < 2) continue;
                    float clearance = Mathf.Max(0.5f, wb.Width * 0.5f) + PierWaterClearanceMargin;
                    ComputeAabbXZ(wb.CenterlineLocal, clearance, out float minX, out float maxX, out float minZ, out float maxZ);
                    list.Add(new WaterObstacle
                    {
                        IsArea = false,
                        Centerline = wb.CenterlineLocal,
                        ClearanceRadiusSq = clearance * clearance,
                        MinX = minX,
                        MaxX = maxX,
                        MinZ = minZ,
                        MaxZ = maxZ
                    });
                }
            }

            return list;
        }

        private static void ComputeAabbXZ(Vector3[] pts, float pad, out float minX, out float maxX, out float minZ, out float maxZ)
        {
            minX = float.MaxValue;
            maxX = float.MinValue;
            minZ = float.MaxValue;
            maxZ = float.MinValue;
            for (int i = 0; i < pts.Length; i++)
            {
                Vector3 p = pts[i];
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;
            }
            minX -= pad;
            maxX += pad;
            minZ -= pad;
            maxZ += pad;
        }

        private static float ComputeLengthXZ(List<Vector3> pts)
        {
            float sum = 0f;
            for (int i = 1; i < pts.Count; i++)
            {
                Vector3 d = pts[i] - pts[i - 1];
                d.y = 0f;
                sum += d.magnitude;
            }
            return sum;
        }

        private static Vector3 ComputeForwardXZ(List<Vector3> pts, int i)
        {
            Vector3 fwd;
            if (i == 0)
                fwd = pts[1] - pts[0];
            else if (i == pts.Count - 1)
                fwd = pts[i] - pts[i - 1];
            else
                fwd = PolylineMath2D.FlattenNormalize(pts[i] - pts[i - 1])
                    + PolylineMath2D.FlattenNormalize(pts[i + 1] - pts[i]);

            fwd.y = 0f;
            return fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
        }

        private static void AddExtrudedQuad(
            MeshBlueprint bp,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
            Vector3 outwardHint,
            float u0, float u1, float v0, float v1)
        {
            AddQuad(bp, p0, p1, p2, p3, outwardHint, u0, u1, v0, v1);
        }

        private static void AddPlanarCapQuad(
            MeshBlueprint bp,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
            Vector3 outwardHint,
            float uMin, float uMax, float yMin, float yMax)
        {
            AddQuad(bp, p0, p1, p2, p3, outwardHint, uMin * UvScale, uMax * UvScale, yMin * UvScale, yMax * UvScale);
        }

        /// <summary>
        /// Emits a flat-shaded quad (p0, p1, p2, p3) in perimeter order, automatically orienting
        /// Unity clockwise triangle winding to match <paramref name="outwardHint"/>.
        /// </summary>
        private static void AddQuad(
            MeshBlueprint bp,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
            Vector3 outwardHint,
            float u0, float u1, float v0, float v1)
        {
            Vector3 cross = Vector3.Cross(p1 - p0, p2 - p0);
            if (cross.sqrMagnitude < 1e-10f)
            {
                cross = Vector3.Cross(p2 - p0, p3 - p0);
                if (cross.sqrMagnitude < 1e-10f) return;
            }

            bool align = Vector3.Dot(cross, outwardHint) >= 0f;
            Vector3 normal = align ? cross.normalized : (-cross).normalized;

            int baseIdx = bp.Vertices.Count;
            bp.Vertices.Add(p0);
            bp.Vertices.Add(p1);
            bp.Vertices.Add(p2);
            bp.Vertices.Add(p3);

            bp.Normals.Add(normal);
            bp.Normals.Add(normal);
            bp.Normals.Add(normal);
            bp.Normals.Add(normal);

            bp.Uvs.Add(new Vector2(u0, v0));
            bp.Uvs.Add(new Vector2(u0, v1));
            bp.Uvs.Add(new Vector2(u1, v1));
            bp.Uvs.Add(new Vector2(u1, v0));

            var tris = bp.GetSubmeshTriangles(0);
            if (align)
            {
                tris.Add(baseIdx);
                tris.Add(baseIdx + 1);
                tris.Add(baseIdx + 2);

                tris.Add(baseIdx);
                tris.Add(baseIdx + 2);
                tris.Add(baseIdx + 3);
            }
            else
            {
                tris.Add(baseIdx);
                tris.Add(baseIdx + 2);
                tris.Add(baseIdx + 1);

                tris.Add(baseIdx);
                tris.Add(baseIdx + 3);
                tris.Add(baseIdx + 2);
            }
        }
    }
}
