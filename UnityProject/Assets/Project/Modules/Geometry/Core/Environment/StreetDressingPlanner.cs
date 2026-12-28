using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Core.Sidewalks;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    public enum StreetDressingKind
    {
        Tree = 0,
        ArterialPole = 1,
        AlleyPole = 2,
        PlanterBox = 3,
        ScooterA = 4,
        ScooterB = 5,
        UmbrellaStall = 6,
        PlasticStools = 7,
        TrashBin = 8,
        TrafficSign = 9
    }

    public struct StreetDressingPlacement
    {
        public Vector3 Position;
        public Vector3 Forward;
        public float Scale;
        public StreetDressingKind Kind;
        public int VariantIndex;
    }

    public enum PedestrianPlacementRole
    {
        Idle = 0,
        WalkSidewalk = 1,
        SitTeaStall = 2,
        StandTalk = 3,
        TrafficPolice = 4
    }

    public struct PedestrianPlacement
    {
        public Vector3 Position;
        public Vector3 Forward;
        public Vector3 WalkEnd;
        public float WalkSpeed;
        public float InitialPhaseSeconds;
        public PedestrianPlacementRole Role;
        public int CharacterIndex;
    }

    public sealed class StreetDressingPlan
    {
        public readonly List<StreetDressingPlacement> Items = new List<StreetDressingPlacement>(64);
        public readonly List<PedestrianPlacement> Pedestrians = new List<PedestrianPlacement>(16);
        public MeshBlueprint Powerlines;
    }

    /// <summary>
    /// Pure C# worker-safe deterministic planner for Vietnamese urban street dressing:
    /// boulevard &amp; sidewalk trees, streetlamp/utility poles, sagging overhead catenary powerlines,
    /// and curb/frontage sidewalk clutter (parked scooters, umbrellas, plastic stools, bins, signs).
    /// Enforces strict carriageway &amp; building clearance so nothing ever encroaches onto asphalt.
    /// </summary>
    public static class StreetDressingPlanner
    {
        public const float PowerlineBaseHeight = 5.45f;
        public const float MinPowerlineClearanceHeight = 4.70f;

        public static StreetDressingPlan PlanForChunk(
            RoadNetworkData owned,
            RoadNetworkData context,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            bool hasSidewalks)
        {
            var plan = new StreetDressingPlan();
            RoadNetworkData src = context ?? owned;
            if (owned?.Segments == null || owned.Segments.Count == 0 || src?.Segments == null)
                return plan;

            var majorOneways = CollectMajorOneways(src);
            var powerBp = new MeshBlueprint("Chunk_Powerlines", 256);

            for (int s = 0; s < owned.Segments.Count; s++)
            {
                var seg = owned.Segments[s];
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2)
                    continue;
                if (IsNonVehicular(seg.RoadClass))
                    continue;

                float halfW = (seg.TotalWidth > 0f ? seg.TotalWidth : 4.6f) * 0.5f;
                float walkW = hasSidewalks ? SidewalkMetrics.GetSidewalkWidth(seg) : 0f;
                float kerbW = (hasSidewalks && walkW > 0.05f) ? SidewalkMetrics.KerbWidth : 0f;
                bool isArterial = IsArterial(seg.RoadClass);
                bool isAlley = seg.RoadClass == RoadClass.Service || seg.RoadClass == RoadClass.LivingStreet;

                if (walkW < 0.8f && !isAlley) continue;

                float totalLen = ComputePolylineLength(seg.Polyline);
                if (totalLen < 12f) continue;

                // Evaluate both sides (+1 = right of forward, -1 = left of forward)
                for (int sideIdx = 0; sideIdx < 2; sideIdx++)
                {
                    float sideSign = sideIdx == 0 ? 1f : -1f;
                    int segSeed = unchecked((int)(seg.SegmentId * 397L) ^ (sideIdx * 7919));

                    // Detect if this side faces the dual-carriageway central median
                    SampleAlongPolyline(seg.Polyline, totalLen * 0.5f, out Vector3 midPt, out Vector3 midFwd);
                    Vector3 midRight = Vector3.Cross(Vector3.up, midFwd).normalized * sideSign;
                    bool isMedianSide = isArterial && seg.Oneway != OnewayType.TwoWay &&
                        IsTowardOtherMajorOneway(new Vector2(midPt.x, midPt.z), new Vector2(midRight.x, midRight.z), new Vector2(midFwd.x, midFwd.z), seg.SegmentId, majorOneways);

                    // 1. Utility / Streetlamp Poles + Sagging Catenary Powerlines (every 26m on arterials, 24m on alleys)
                    float poleStep = isArterial ? 28f : 24f;
                    float poleOffset = halfW + kerbW + 0.22f;
                    float sidewalkY = isAlley ? 0f : SidewalkMetrics.KerbHeight;
                    var poleAnchors = new List<Vector3>(8);

                    if (!isMedianSide || sideIdx == 0)
                    {
                        for (float d = 7.0f; d <= totalLen - 6.0f; d += poleStep)
                        {
                            SampleAlongPolyline(seg.Polyline, d, out Vector3 pt, out Vector3 fwd);
                            Vector3 outDir = Vector3.Cross(Vector3.up, fwd).normalized * sideSign;
                            Vector3 pos = pt + outDir * poleOffset;
                            pos.y = sidewalkY;

                            if (!IsClearOfOtherRoads(pos, seg.SegmentId, minMargin: 0.45f, src))
                                continue;

                            // Collect anchor for powerlines across chunk boundary so wires stay continuous
                            poleAnchors.Add(pos);

                            if (!IsInBounds(pos, minX, maxX, minZ, maxZ))
                                continue;

                            // Face pole luminaire arm toward the street (-outDir)
                            plan.Items.Add(new StreetDressingPlacement
                            {
                                Position = pos,
                                Forward = -outDir,
                                Scale = 1.0f,
                                Kind = isArterial ? StreetDressingKind.ArterialPole : StreetDressingKind.AlleyPole,
                                VariantIndex = 0
                            });
                        }

                        // Emit 5 sagging overhead cables between consecutive poles along this sidewalk
                        if (!isMedianSide && poleAnchors.Count >= 2)
                        {
                            for (int p = 0; p < poleAnchors.Count - 1; p++)
                            {
                                Vector3 a = poleAnchors[p];
                                Vector3 b = poleAnchors[p + 1];
                                Vector3 mid = (a + b) * 0.5f;
                                if (!IsInBounds(mid, minX, maxX, minZ, maxZ)) continue;
                                float span = Vector3.Distance(a, b);
                                if (span < 4f || span > 42f) continue;

                                Vector3 dir = (b - a).normalized;
                                Vector3 perp = Vector3.Cross(Vector3.up, dir).normalized;
                                AppendCatenaryBundle(powerBp, a, b, perp, isArterial ? 5 : 4, segSeed + p * 31);
                            }
                        }
                    }

                    // 2. Urban Trees (boulevard median row + outer sidewalk row staggered between poles)
                    float treeStep = isMedianSide ? 16.5f : (isArterial ? 21.0f : 22.0f);
                    float treeOffset = isMedianSide
                        ? (halfW + kerbW + 2.45f)
                        : (halfW + kerbW + 0.24f);

                    if (!isAlley)
                    {
                        for (float d = 14.5f; d <= totalLen - 9.0f; d += treeStep)
                        {
                            SampleAlongPolyline(seg.Polyline, d, out Vector3 pt, out Vector3 fwd);
                            Vector3 outDir = Vector3.Cross(Vector3.up, fwd).normalized * sideSign;
                            Vector3 pos = pt + outDir * treeOffset;
                            pos.y = sidewalkY;

                            if (!IsInBounds(pos, minX, maxX, minZ, maxZ)) continue;
                            if (!IsClearOfOtherRoads(pos, seg.SegmentId, minMargin: isMedianSide ? 1.8f : 0.45f, src)) continue;
                            if (IsInsideAnyBuilding(pos, pad: 1.2f, src)) continue;

                            int h = HashInt(segSeed ^ Mathf.RoundToInt(d * 10f));
                            float yaw = (h & 255) * (Mathf.PI * 2f / 256f);
                            Vector3 treeFwd = new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw));
                            float scale = isMedianSide
                                ? (0.95f + ((h >> 8) & 31) / 31f * 0.28f)
                                : (0.78f + ((h >> 8) & 31) / 31f * 0.24f);

                            plan.Items.Add(new StreetDressingPlacement
                            {
                                Position = pos,
                                Forward = treeFwd,
                                Scale = scale,
                                Kind = StreetDressingKind.Tree,
                                VariantIndex = (h & 3)
                            });

                            if (!isMedianSide)
                            {
                                plan.Items.Add(new StreetDressingPlacement
                                {
                                    Position = pos,
                                    Forward = outDir,
                                    Scale = 0.82f,
                                    Kind = StreetDressingKind.PlanterBox,
                                    VariantIndex = 0
                                });
                            }
                        }
                    }

                    // 3. Vietnamese Sidewalk Clutter (parked scooters, tea stools, umbrellas, bins, signs)
                    // Tucked near the shopfront edge (halfW + kerb + walkW - 0.32m) so pedestrian corridor stays clear!
                    if (!isMedianSide && !isAlley && walkW >= 1.35f)
                    {
                        float frontageStripOffset = halfW + kerbW + walkW - 0.34f;
                        for (float d = 10.5f; d <= totalLen - 8.5f; d += 11.5f)
                        {
                            int h = HashInt(segSeed ^ Mathf.RoundToInt(d * 17f) ^ 0x51A7);
                            int roll = h % 10;
                            if (roll >= 6) continue; // Keep ~60% active clusters, 40% breathing room

                            SampleAlongPolyline(seg.Polyline, d, out Vector3 pt, out Vector3 fwd);
                            Vector3 outDir = Vector3.Cross(Vector3.up, fwd).normalized * sideSign;
                            Vector3 pos = pt + outDir * frontageStripOffset;
                            pos.y = sidewalkY;

                            if (!IsInBounds(pos, minX, maxX, minZ, maxZ)) continue;
                            if (!IsClearOfOtherRoads(pos, seg.SegmentId, minMargin: 0.75f, src)) continue;
                            if (IsInsideAnyBuilding(pos, pad: 0.35f, src)) continue;

                            if (roll <= 2)
                            {
                                // Pair of parked scooters aligned roughly parallel to the storefront
                                int count = (h & 1) == 0 ? 2 : 1;
                                for (int k = 0; k < count; k++)
                                {
                                    Vector3 sp = pos + fwd * (k * 1.15f);
                                    if (!IsInBounds(sp, minX, maxX, minZ, maxZ)) continue;
                                    if (!IsClearOfOtherRoads(sp, seg.SegmentId, minMargin: 0.65f, src)) continue;
                                    Vector3 sFwd = Quaternion.Euler(0f, ((h >> (4 + k * 3)) & 15) * 2.5f - 18f, 0f) * fwd;
                                    plan.Items.Add(new StreetDressingPlacement
                                    {
                                        Position = sp,
                                        Forward = sFwd.normalized,
                                        Scale = 1.0f,
                                        Kind = ((h + k) & 1) == 0 ? StreetDressingKind.ScooterA : StreetDressingKind.ScooterB,
                                        VariantIndex = (h + k) & 1
                                    });
                                }
                            }
                            else if (roll == 3)
                            {
                                // Tea-stall plastic stools tucked against shopfront + 1 seated PS2 patron
                                plan.Items.Add(new StreetDressingPlacement
                                {
                                    Position = pos,
                                    Forward = -outDir,
                                    Scale = 0.92f,
                                    Kind = StreetDressingKind.PlasticStools,
                                    VariantIndex = 0
                                });
                                Vector3 sitPos = pos + fwd * 0.42f;
                                plan.Pedestrians.Add(new PedestrianPlacement
                                {
                                    Position = sitPos,
                                    Forward = -fwd,
                                    WalkEnd = sitPos,
                                    WalkSpeed = 0f,
                                    InitialPhaseSeconds = (h & 63) * 0.17f,
                                    Role = PedestrianPlacementRole.SitTeaStall,
                                    CharacterIndex = h
                                });
                            }
                            else if (roll == 4)
                            {
                                // Street bin near curb
                                Vector3 binPos = pt + outDir * (halfW + kerbW + 0.30f);
                                binPos.y = sidewalkY;
                                if (IsInBounds(binPos, minX, maxX, minZ, maxZ) &&
                                    IsClearOfOtherRoads(binPos, seg.SegmentId, minMargin: 0.45f, src))
                                {
                                    plan.Items.Add(new StreetDressingPlacement
                                    {
                                        Position = binPos,
                                        Forward = -outDir,
                                        Scale = 1.0f,
                                        Kind = StreetDressingKind.TrashBin,
                                        VariantIndex = 0
                                    });
                                }
                            }
                            else
                            {
                                // Traffic sign near curb approaching intersections
                                Vector3 signPos = pt + outDir * (halfW + kerbW + 0.30f);
                                signPos.y = sidewalkY;
                                if (IsInBounds(signPos, minX, maxX, minZ, maxZ) &&
                                    IsClearOfOtherRoads(signPos, seg.SegmentId, minMargin: 0.45f, src))
                                {
                                    plan.Items.Add(new StreetDressingPlacement
                                    {
                                        Position = signPos,
                                        Forward = -fwd,
                                        Scale = 1.0f,
                                        Kind = StreetDressingKind.TrafficSign,
                                        VariantIndex = 0
                                    });
                                }
                            }
                        }

                        // 4. Rigged PS2 Sidewalk Walkers, Standing Shoppers & Junction Traffic Police (CSGT)
                        float walkLaneOffset = halfW + kerbW + 0.78f;
                        for (float d = 10.0f; d <= totalLen - 12.0f; d += 18.0f)
                        {
                            SampleAlongPolyline(seg.Polyline, d, out Vector3 pA, out Vector3 fwdA);
                            Vector3 outA = Vector3.Cross(Vector3.up, fwdA).normalized * sideSign;
                            Vector3 startPos = pA + outA * walkLaneOffset;
                            startPos.y = sidewalkY;

                            if (!IsInBounds(startPos, minX, maxX, minZ, maxZ)) continue;
                            if (!IsClearOfOtherRoads(startPos, seg.SegmentId, minMargin: 0.55f, src)) continue;
                            if (IsInsideAnyBuilding(startPos, pad: 0.45f, src)) continue;

                            int ph = HashInt(segSeed ^ Mathf.RoundToInt(d * 29f) ^ 0x3C91);
                            float span = Mathf.Min(18.0f, totalLen - d - 4.0f);
                            SampleAlongPolyline(seg.Polyline, d + span, out Vector3 pB, out Vector3 fwdB);
                            Vector3 outB = Vector3.Cross(Vector3.up, fwdB).normalized * sideSign;
                            Vector3 endPos = pB + outB * walkLaneOffset;
                            endPos.y = sidewalkY;

                            bool canWalk = span >= 6.0f &&
                                           IsClearOfOtherRoads(endPos, seg.SegmentId, minMargin: 0.55f, src) &&
                                           !IsInsideAnyBuilding(endPos, pad: 0.45f, src);

                            if (canWalk && (ph % 3) != 0)
                            {
                                plan.Pedestrians.Add(new PedestrianPlacement
                                {
                                    Position = startPos,
                                    Forward = (endPos - startPos).normalized,
                                    WalkEnd = endPos,
                                    WalkSpeed = 1.15f + (ph & 7) * 0.06f,
                                    InitialPhaseSeconds = ((ph >> 4) & 63) * 0.35f,
                                    Role = PedestrianPlacementRole.WalkSidewalk,
                                    CharacterIndex = ph
                                });
                            }
                            else
                            {
                                // Standing talking pedestrian tucked near shopfront
                                Vector3 standPos = pA + outA * (halfW + kerbW + walkW - 0.42f);
                                standPos.y = sidewalkY;
                                if (IsInBounds(standPos, minX, maxX, minZ, maxZ) &&
                                    !IsInsideAnyBuilding(standPos, pad: 0.35f, src))
                                {
                                    plan.Pedestrians.Add(new PedestrianPlacement
                                    {
                                        Position = standPos,
                                        Forward = -outA,
                                        WalkEnd = standPos,
                                        WalkSpeed = 0f,
                                        InitialPhaseSeconds = ((ph >> 3) & 63) * 0.25f,
                                        Role = PedestrianPlacementRole.StandTalk,
                                        CharacterIndex = ph
                                    });
                                }
                            }
                        }

                        // Place 1 CSGT Traffic Police officer near major arterial junction approach
                        if (isArterial && totalLen >= 25.0f && (segSeed & 1) == 0)
                        {
                            SampleAlongPolyline(seg.Polyline, 9.0f, out Vector3 pPol, out Vector3 fwdPol);
                            Vector3 outPol = Vector3.Cross(Vector3.up, fwdPol).normalized * sideSign;
                            Vector3 polPos = pPol + outPol * (halfW + kerbW + 0.45f);
                            polPos.y = sidewalkY;
                            if (IsInBounds(polPos, minX, maxX, minZ, maxZ) &&
                                IsClearOfOtherRoads(polPos, seg.SegmentId, minMargin: 0.45f, src) &&
                                !IsInsideAnyBuilding(polPos, pad: 0.45f, src))
                            {
                                plan.Pedestrians.Add(new PedestrianPlacement
                                {
                                    Position = polPos,
                                    Forward = (-outPol - fwdPol * 0.5f).normalized,
                                    WalkEnd = polPos,
                                    WalkSpeed = 0f,
                                    InitialPhaseSeconds = 0.5f,
                                    Role = PedestrianPlacementRole.TrafficPolice,
                                    CharacterIndex = 0
                                });
                            }
                        }
                    }
                }
            }

            if (!powerBp.IsEmpty)
            {
                plan.Powerlines = powerBp;
            }
            return plan;
        }

        private static void AppendCatenaryBundle(
            MeshBlueprint bp,
            Vector3 poleA,
            Vector3 poleB,
            Vector3 perp,
            int cableCount,
            int seed)
        {
            const int segments = 6;
            const float halfThick = 0.018f;
            var tris = bp.GetSubmeshTriangles(0);

            for (int c = 0; c < cableCount; c++)
            {
                float lat = (c - (cableCount - 1) * 0.5f) * 0.14f;
                int h = HashInt(seed + c * 97);
                float baseH = PowerlineBaseHeight + ((h & 7) - 3) * 0.055f;
                float sag = 0.28f + ((h >> 4) & 7) * 0.045f;
                // Enforce strict clearance above buses (3.2m) and trucks
                sag = Mathf.Min(sag, Mathf.Max(0.10f, baseH - MinPowerlineClearanceHeight));

                Vector3 pStart = poleA + perp * lat + Vector3.up * baseH;
                Vector3 pEnd = poleB + perp * lat + Vector3.up * baseH;

                for (int i = 0; i < segments; i++)
                {
                    float t0 = i / (float)segments;
                    float t1 = (i + 1) / (float)segments;
                    Vector3 q0 = Vector3.Lerp(pStart, pEnd, t0) - Vector3.up * (4f * sag * t0 * (1f - t0));
                    Vector3 q1 = Vector3.Lerp(pStart, pEnd, t1) - Vector3.up * (4f * sag * t1 * (1f - t1));

                    // Crossed vertical + horizontal ribbon so cable is visible from both street level and overhead
                    AddThinCableQuad(bp, tris, q0, q1, Vector3.up * halfThick, perp);
                    AddThinCableQuad(bp, tris, q0, q1, perp * halfThick, Vector3.up);
                }
            }
        }

        private static void AddThinCableQuad(
            MeshBlueprint bp,
            List<int> tris,
            Vector3 a,
            Vector3 b,
            Vector3 halfOff,
            Vector3 normal)
        {
            int idx = bp.Vertices.Count;
            bp.Vertices.Add(a - halfOff);
            bp.Vertices.Add(b - halfOff);
            bp.Vertices.Add(a + halfOff);
            bp.Vertices.Add(b + halfOff);
            bp.Normals.Add(normal);
            bp.Normals.Add(normal);
            bp.Normals.Add(normal);
            bp.Normals.Add(normal);
            bp.Uvs.Add(Vector2.zero);
            bp.Uvs.Add(Vector2.right);
            bp.Uvs.Add(Vector2.up);
            bp.Uvs.Add(Vector2.one);
            tris.Add(idx + 0); tris.Add(idx + 2); tris.Add(idx + 1);
            tris.Add(idx + 2); tris.Add(idx + 3); tris.Add(idx + 1);
        }

        private static bool IsClearOfOtherRoads(Vector3 pos, long selfSegId, float minMargin, RoadNetworkData context)
        {
            if (context?.Segments == null) return true;
            Vector2 p2 = new Vector2(pos.x, pos.z);
            for (int i = 0; i < context.Segments.Count; i++)
            {
                var seg = context.Segments[i];
                if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2) continue;
                if (IsNonVehicular(seg.RoadClass)) continue;

                float halfW = (seg.TotalWidth > 0f ? seg.TotalWidth : 4.6f) * 0.5f;
                float thresh = seg.SegmentId == selfSegId ? (halfW + 0.25f) : (halfW + minMargin);
                float threshSq = thresh * thresh;
                var poly = seg.Polyline;
                for (int k = 0; k < poly.Length - 1; k++)
                {
                    Vector2 a = new Vector2(poly[k].x, poly[k].z);
                    Vector2 b = new Vector2(poly[k + 1].x, poly[k + 1].z);
                    if (PolylineMath2D.DistSqPointToSegment(p2, a, b) < threshSq)
                        return false;
                }
            }
            return true;
        }

        private static bool IsInsideAnyBuilding(Vector3 pos, float pad, RoadNetworkData context)
        {
            if (context?.Buildings == null) return false;
            Vector2 p = new Vector2(pos.x, pos.z);
            for (int i = 0; i < context.Buildings.Count; i++)
            {
                var b = context.Buildings[i];
                if (b?.FootprintLocal == null || b.FootprintLocal.Length < 3 || b.MinHeight >= 2.5f) continue;

                float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                var fp = b.FootprintLocal;
                for (int k = 0; k < fp.Length; k++)
                {
                    if (fp[k].x < minX) minX = fp[k].x;
                    if (fp[k].x > maxX) maxX = fp[k].x;
                    if (fp[k].z < minZ) minZ = fp[k].z;
                    if (fp[k].z > maxZ) maxZ = fp[k].z;
                }
                if (p.x >= minX - pad && p.x <= maxX + pad && p.y >= minZ - pad && p.y <= maxZ + pad)
                    return true;
            }
            return false;
        }

        private static List<CanonicalRoadSegment> CollectMajorOneways(RoadNetworkData data)
        {
            var list = new List<CanonicalRoadSegment>(8);
            if (data?.Segments == null) return list;
            for (int i = 0; i < data.Segments.Count; i++)
            {
                var s = data.Segments[i];
                if (s == null || s.Layer != 0 || s.Oneway == OnewayType.TwoWay || s.Polyline == null || s.Polyline.Length < 2)
                    continue;
                if (IsArterial(s.RoadClass)) list.Add(s);
            }
            return list;
        }

        private static bool IsTowardOtherMajorOneway(
            Vector2 origin, Vector2 outDir, Vector2 tangent, long selfId, List<CanonicalRoadSegment> majors)
        {
            if (majors == null || majors.Count < 2) return false;
            float[] probes = { 10f, 18f, 28f, 38f };
            for (int p = 0; p < probes.Length; p++)
            {
                Vector2 probe = origin + outDir * probes[p];
                for (int i = 0; i < majors.Count; i++)
                {
                    var other = majors[i];
                    if (other.SegmentId == selfId) continue;
                    float rad = (other.TotalWidth > 0f ? other.TotalWidth * 0.5f : 5f) + 6f;
                    float radSq = rad * rad;
                    var poly = other.Polyline;
                    for (int k = 0; k < poly.Length - 1; k++)
                    {
                        Vector2 a = new Vector2(poly[k].x, poly[k].z);
                        Vector2 b = new Vector2(poly[k + 1].x, poly[k + 1].z);
                        if (PolylineMath2D.DistSqPointToSegment(probe, a, b) <= radSq)
                        {
                            Vector2 od = (b - a).normalized;
                            if (Mathf.Abs(Vector2.Dot(tangent, od)) > 0.65f)
                                return true;
                        }
                    }
                }
            }
            return false;
        }

        private static bool IsInBounds(Vector3 p, float minX, float maxX, float minZ, float maxZ)
        {
            return p.x >= minX && p.x < maxX && p.z >= minZ && p.z < maxZ;
        }

        private static bool IsArterial(RoadClass rc)
        {
            return rc == RoadClass.Motorway || rc == RoadClass.Trunk || rc == RoadClass.Primary || rc == RoadClass.Secondary;
        }

        private static bool IsNonVehicular(RoadClass rc)
        {
            return rc == RoadClass.Footway || rc == RoadClass.Cycleway || rc == RoadClass.Pedestrian ||
                   rc == RoadClass.Track || rc == RoadClass.Other;
        }

        private static float ComputePolylineLength(Vector3[] poly)
        {
            float sum = 0f;
            for (int i = 1; i < poly.Length; i++)
                sum += Vector2.Distance(new Vector2(poly[i - 1].x, poly[i - 1].z), new Vector2(poly[i].x, poly[i].z));
            return sum;
        }

        private static void SampleAlongPolyline(Vector3[] poly, float dist, out Vector3 pos, out Vector3 fwd)
        {
            float acc = 0f;
            for (int i = 1; i < poly.Length; i++)
            {
                Vector3 a = poly[i - 1]; a.y = 0f;
                Vector3 b = poly[i]; b.y = 0f;
                float seg = Vector3.Distance(a, b);
                if (seg < 1e-4f) continue;
                if (acc + seg >= dist || i == poly.Length - 1)
                {
                    float t = Mathf.Clamp01((dist - acc) / seg);
                    pos = Vector3.Lerp(a, b, t);
                    fwd = (b - a) / seg;
                    return;
                }
                acc += seg;
            }
            pos = poly[0];
            pos.y = 0f;
            fwd = Vector3.forward;
        }

        private static int HashInt(int x)
        {
            unchecked
            {
                uint u = (uint)x;
                u = ((u >> 16) ^ u) * 0x45d9f3bu;
                u = ((u >> 16) ^ u) * 0x45d9f3bu;
                u = (u >> 16) ^ u;
                return (int)(u & 0x7FFFFFFFu);
            }
        }
    }
}
