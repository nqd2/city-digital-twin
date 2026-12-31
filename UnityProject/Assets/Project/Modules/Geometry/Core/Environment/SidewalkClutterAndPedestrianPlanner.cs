using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    /// <summary>
    /// Pure C# worker-safe planner for sidewalk frontage clutter (parked scooters, tea-stall stools,
    /// trash bins, traffic signs) and pedestrian spawn/patrol placements (walkers, standing shoppers,
    /// seated patrons, and arterial traffic police).
    /// </summary>
    internal static class SidewalkClutterAndPedestrianPlanner
    {
        internal static void PlanForSidewalkSide(
            CanonicalRoadSegment seg,
            float totalLen,
            float halfW,
            float walkW,
            float kerbW,
            float sidewalkY,
            bool isArterial,
            bool isAlley,
            bool isMedianSide,
            float sideSign,
            int segSeed,
            RoadNetworkData context,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            StreetDressingPlan plan)
        {
            if (isMedianSide || isAlley || walkW < 1.35f)
                return;

            PlanSidewalkClutter(
                seg, totalLen, halfW, walkW, kerbW, sidewalkY,
                sideSign, segSeed, context, minX, maxX, minZ, maxZ, plan);

            PlanPedestriansAndTrafficPolice(
                seg, totalLen, halfW, walkW, kerbW, sidewalkY,
                isArterial, sideSign, segSeed, context, minX, maxX, minZ, maxZ, plan);
        }

        private static void PlanSidewalkClutter(
            CanonicalRoadSegment seg,
            float totalLen,
            float halfW,
            float walkW,
            float kerbW,
            float sidewalkY,
            float sideSign,
            int segSeed,
            RoadNetworkData context,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            StreetDressingPlan plan)
        {
            // Tucked near the shopfront edge (halfW + kerb + walkW - 0.34m) so pedestrian corridor stays clear.
            float frontageStripOffset = halfW + kerbW + walkW - 0.34f;
            for (float d = 10.5f; d <= totalLen - 8.5f; d += 11.5f)
            {
                int h = StreetDressingPlanner.HashInt(segSeed ^ Mathf.RoundToInt(d * 17f) ^ 0x51A7);
                int roll = h % 10;
                if (roll >= 6) continue; // Keep ~60% active clusters, 40% breathing room

                StreetDressingPlanner.SampleAlongPolyline(seg.Polyline, d, out Vector3 pt, out Vector3 fwd);
                Vector3 outDir = Vector3.Cross(Vector3.up, fwd).normalized * sideSign;
                Vector3 pos = pt + outDir * frontageStripOffset;
                pos.y = sidewalkY;

                if (!StreetDressingPlanner.IsInBounds(pos, minX, maxX, minZ, maxZ)) continue;
                if (!StreetDressingPlanner.IsClearOfOtherRoads(pos, seg.SegmentId, minMargin: 0.75f, context)) continue;
                if (StreetDressingPlanner.IsInsideAnyBuilding(pos, pad: 0.35f, context)) continue;

                if (roll <= 2)
                {
                    // Pair of parked scooters aligned roughly parallel to the storefront
                    int count = (h & 1) == 0 ? 2 : 1;
                    for (int k = 0; k < count; k++)
                    {
                        Vector3 sp = pos + fwd * (k * 1.15f);
                        if (!StreetDressingPlanner.IsInBounds(sp, minX, maxX, minZ, maxZ)) continue;
                        if (!StreetDressingPlanner.IsClearOfOtherRoads(sp, seg.SegmentId, minMargin: 0.65f, context)) continue;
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
                    // Tea-stall plastic stools tucked against shopfront + 1 seated patron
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
                    if (StreetDressingPlanner.IsInBounds(binPos, minX, maxX, minZ, maxZ) &&
                        StreetDressingPlanner.IsClearOfOtherRoads(binPos, seg.SegmentId, minMargin: 0.45f, context))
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
                    if (StreetDressingPlanner.IsInBounds(signPos, minX, maxX, minZ, maxZ) &&
                        StreetDressingPlanner.IsClearOfOtherRoads(signPos, seg.SegmentId, minMargin: 0.45f, context))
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
        }

        private static void PlanPedestriansAndTrafficPolice(
            CanonicalRoadSegment seg,
            float totalLen,
            float halfW,
            float walkW,
            float kerbW,
            float sidewalkY,
            bool isArterial,
            float sideSign,
            int segSeed,
            RoadNetworkData context,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            StreetDressingPlan plan)
        {
            // Rigged Sidewalk Walkers & Standing Shoppers
            float walkLaneOffset = halfW + kerbW + 0.78f;
            for (float d = 10.0f; d <= totalLen - 12.0f; d += 18.0f)
            {
                StreetDressingPlanner.SampleAlongPolyline(seg.Polyline, d, out Vector3 pA, out Vector3 fwdA);
                Vector3 outA = Vector3.Cross(Vector3.up, fwdA).normalized * sideSign;
                Vector3 startPos = pA + outA * walkLaneOffset;
                startPos.y = sidewalkY;

                if (!StreetDressingPlanner.IsInBounds(startPos, minX, maxX, minZ, maxZ)) continue;
                if (!StreetDressingPlanner.IsClearOfOtherRoads(startPos, seg.SegmentId, minMargin: 0.55f, context)) continue;
                if (StreetDressingPlanner.IsInsideAnyBuilding(startPos, pad: 0.45f, context)) continue;

                int ph = StreetDressingPlanner.HashInt(segSeed ^ Mathf.RoundToInt(d * 29f) ^ 0x3C91);
                float span = Mathf.Min(18.0f, totalLen - d - 4.0f);
                StreetDressingPlanner.SampleAlongPolyline(seg.Polyline, d + span, out Vector3 pB, out Vector3 fwdB);
                Vector3 outB = Vector3.Cross(Vector3.up, fwdB).normalized * sideSign;
                Vector3 endPos = pB + outB * walkLaneOffset;
                endPos.y = sidewalkY;

                bool canWalk = span >= 6.0f &&
                               StreetDressingPlanner.IsClearOfOtherRoads(endPos, seg.SegmentId, minMargin: 0.55f, context) &&
                               !StreetDressingPlanner.IsInsideAnyBuilding(endPos, pad: 0.45f, context);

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
                    if (StreetDressingPlanner.IsInBounds(standPos, minX, maxX, minZ, maxZ) &&
                        !StreetDressingPlanner.IsInsideAnyBuilding(standPos, pad: 0.35f, context))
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

            // Place 1 Traffic Police officer near major arterial junction approach
            if (isArterial && totalLen >= 25.0f && (segSeed & 1) == 0)
            {
                StreetDressingPlanner.SampleAlongPolyline(seg.Polyline, 9.0f, out Vector3 pPol, out Vector3 fwdPol);
                Vector3 outPol = Vector3.Cross(Vector3.up, fwdPol).normalized * sideSign;
                Vector3 polPos = pPol + outPol * (halfW + kerbW + 0.45f);
                polPos.y = sidewalkY;
                if (StreetDressingPlanner.IsInBounds(polPos, minX, maxX, minZ, maxZ) &&
                    StreetDressingPlanner.IsClearOfOtherRoads(polPos, seg.SegmentId, minMargin: 0.45f, context) &&
                    !StreetDressingPlanner.IsInsideAnyBuilding(polPos, pad: 0.45f, context))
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
