using System.Collections.Generic;
using System.Threading;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Environment;
using Project.Geometry.Core.Roads;
using Project.Geometry.Core.Sidewalks;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Common
{
    /// <summary>
    /// Thread-safe pure C# facade generating complete <see cref="ChunkBlueprintSet"/> payloads for
    /// LOD0 (full detail with boundary-halo taper/sidewalk continuity) and LOD1 (batched proxy).
    /// Zero UnityEngine.Mesh / GameObject calls — safe to run on background worker threads.
    /// </summary>
    public static class ChunkMeshBlueprintGenerator
    {
        public const float DefaultMeshSpacing = 5.0f;
        public const float LayerElevationStep = 5.0f;
        public const float GroundElevationY = -0.45f;

        public static ChunkBlueprintSet BuildLod0(
            RoadNetworkData owned,
            RoadNetworkData haloContext,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            CancellationToken cancellationToken = default,
            IPolygonTriangulator2D triangulator = null)
        {
            var set = new ChunkBlueprintSet { IsLod0 = true };
            if (owned == null) return set;

            triangulator ??= EarClippingTriangulator2D.Instance;
            RoadNetworkData context = haloContext ?? owned;

            cancellationToken.ThrowIfCancellationRequested();

            // 1. Roads + Markings (taper solver computed over haloContext for seamless border widths)
            MeshBlueprint deadEndRoadCaps = null;
            MeshBlueprint deadEndKerbs = null;
            if (owned.Segments != null && owned.Segments.Count > 0)
            {
                RoadWidthTaperSolver taperSolver = RoadWidthTaperSolver.Build(context);
                var yellow = new MeshBlueprint("Markings_YellowCenter_Mesh", 512);
                var white = new MeshBlueprint("Markings_WhiteLane_Mesh", 512);
                var edge = new MeshBlueprint("Markings_WhiteEdge_Mesh", 256);
                deadEndRoadCaps = new MeshBlueprint("DeadEnd_Caps_Mesh", 64);
                deadEndKerbs = new MeshBlueprint("DeadEnd_Kerbs_Mesh", 64);

                var nodeDegree = BuildEndpointDegreeMap(context);

                for (int i = 0; i < owned.Segments.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var seg = owned.Segments[i];
                    if (seg?.Polyline == null || seg.Polyline.Length < 2) continue;

                    var pts = PolylineMath2D.ResamplePolyline(seg.Polyline, DefaultMeshSpacing);
                    if (pts.Count < 2) continue;

                    RoadWidthTaperSolver.GetBaseOffsets(seg, out float leftOff, out float rightOff);
                    float elev = seg.Layer * LayerElevationStep;

                    var runs = new List<List<Vector3>>(1) { pts };
                    MeshBlueprint ribbon = RoadRibbonBuilder.BuildMultiRunRibbonBlueprint(
                        $"Road_{seg.SegmentId}", runs, leftOff, rightOff, elev, taperSolver, seg.SegmentId);
                    if (!ribbon.IsEmpty)
                    {
                        set.RoadRibbons.Add(ribbon);
                    }

                    bool subsumedStub = IsSubsumedByWiderRoad(seg, context);

                    if (!subsumedStub)
                    {
                        bool trimStart = !IsStraightContinuationEndpoint(seg, atStart: true, context, nodeDegree);
                        bool trimEnd = !IsStraightContinuationEndpoint(seg, atStart: false, context, nodeDegree);
                        Vector3 segDir = pts[pts.Count - 1] - pts[0];
                        segDir.y = 0f;
                        float phaseOffset = segDir.sqrMagnitude > 1e-4f
                            ? Vector3.Dot(pts[0], segDir.normalized)
                            : 0f;

                        float extraStartTrim = ComputeWiderRoadOverlapTrim(seg, pts, fromStart: true, context);
                        float extraEndTrim = ComputeWiderRoadOverlapTrim(seg, pts, fromStart: false, context);

                        RoadMarkingBuilder.EmitSegmentBoundaryMarkings(
                            seg, pts, elev, yellow, white, edge, taperSolver, trimStart, trimEnd, phaseOffset,
                            highVisibilityWidths: true, extraStartTrim: extraStartTrim, extraEndTrim: extraEndTrim);
                    }

                    if (!subsumedStub && IsVehicularCapEligible(seg))
                    {
                        if (IsTrueDeadEndEndpoint(seg, atStart: true, nodeDegree))
                        {
                            Vector3 dirAway = pts[0] - pts[1];
                            JunctionSurfaceBuilder.AppendDeadEndCap(
                                pts[0], dirAway, leftOff, rightOff, elev, !seg.IsNarrowAlley,
                                deadEndRoadCaps, deadEndKerbs);
                        }
                        if (IsTrueDeadEndEndpoint(seg, atStart: false, nodeDegree))
                        {
                            Vector3 dirAway = pts[pts.Count - 1] - pts[pts.Count - 2];
                            JunctionSurfaceBuilder.AppendDeadEndCap(
                                pts[pts.Count - 1], dirAway, leftOff, rightOff, elev, !seg.IsNarrowAlley,
                                deadEndRoadCaps, deadEndKerbs);
                        }
                    }
                }

                if (!yellow.IsEmpty) set.YellowMarkings = yellow;
                if (!white.IsEmpty) set.WhiteMarkings = white;
                if (!edge.IsEmpty) set.EdgeMarkings = edge;

                // 2. Junction surfaces for owned junctions using haloContext for full arm perimeter
                if (owned.Junctions != null)
                {
                    for (int i = 0; i < owned.Junctions.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var junc = owned.Junctions[i];
                        var surfaces = JunctionSurfaceBuilder.BuildJunctionSurfaces(
                            junc, context, LayerElevationStep, taperSolver, triangulator);
                        for (int s = 0; s < surfaces.Count; s++)
                        {
                            if (surfaces[s].Blueprint != null && !surfaces[s].Blueprint.IsEmpty)
                            {
                                set.JunctionSurfaces.Add(surfaces[s].Blueprint);
                            }
                        }
                    }
                }

                if (deadEndRoadCaps != null && !deadEndRoadCaps.IsEmpty)
                {
                    set.JunctionSurfaces.Add(deadEndRoadCaps);
                }

                // 3. Sidewalks, kerbs, and corner aprons (built over owned segments with halo awareness)
                cancellationToken.ThrowIfCancellationRequested();
                SidewalkMeshSet sw = SidewalkMeshBuilder.Build(context, ownedSegments: owned.Segments);
                if (!sw.Sidewalk.IsEmpty) set.Sidewalk = sw.Sidewalk;
                if (deadEndKerbs != null && !deadEndKerbs.IsEmpty)
                {
                    AppendBlueprint(sw.Kerb, deadEndKerbs);
                }
                if (!sw.Kerb.IsEmpty) set.Kerb = sw.Kerb;
                if (!sw.CornerApron.IsEmpty) set.CornerApron = sw.CornerApron;
            }

            // 4. Water & Land areas
            cancellationToken.ThrowIfCancellationRequested();
            if (owned.WaterBodies != null && owned.WaterBodies.Count > 0)
            {
                WaterMeshSet water = WaterMeshBuilder.Build(owned.WaterBodies, triangulator);
                if (!water.Lakes.IsEmpty) set.WaterLakes = water.Lakes;
                if (!water.RiversAndCanals.IsEmpty) set.WaterRivers = water.RiversAndCanals;
                if (!water.ShorelineEmbankments.IsEmpty) set.WaterEmbankments = water.ShorelineEmbankments;
            }

            if (owned.LandAreas != null && owned.LandAreas.Count > 0)
            {
                // Unclipped land polygons can span roads owned by adjacent chunks. Keep the
                // entire land stack (-0.005 to +0.14 m) above the base and below layer 0.
                const float landBaseY = GroundElevationY + 0.10f;
                var lands = LandAreaMeshBuilder.Build(owned.LandAreas, triangulator, landBaseY);
                foreach (var kv in lands)
                {
                    if (kv.Value != null && !kv.Value.IsEmpty)
                    {
                        set.LandAreas[kv.Key] = kv.Value;
                    }
                }
            }

            // 5. Vietnamese street dressing plan (trees, utility poles, sagging catenary powerlines, sidewalk clutter)
            cancellationToken.ThrowIfCancellationRequested();
            if (owned.Segments != null && owned.Segments.Count > 0)
            {
                set.StreetDressing = StreetDressingPlanner.PlanForChunk(
                    owned, context, minX, maxX, minZ, maxZ, hasSidewalks: true);
            }

            // 6. Chunk-aligned base ground quad
            set.GroundPlane = BuildChunkGroundQuad(minX, maxX, minZ, maxZ, GroundElevationY);
            set.ComputeMetrics();
            return set;
        }

        public static ChunkBlueprintSet BuildLod1(
            RoadNetworkData owned,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            CancellationToken cancellationToken = default,
            IPolygonTriangulator2D triangulator = null)
        {
            var set = new ChunkBlueprintSet { IsLod0 = false };
            if (owned == null) return set;

            triangulator ??= EarClippingTriangulator2D.Instance;
            cancellationToken.ThrowIfCancellationRequested();

            if (owned.Segments != null && owned.Segments.Count > 0)
            {
                MeshBlueprint roadProxy = Lod1RoadRibbonBuilder.BuildBatchedRibbon(owned.Segments);
                if (!roadProxy.IsEmpty) set.Lod1RoadProxy = roadProxy;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (owned.Buildings != null && owned.Buildings.Count > 0)
            {
                MeshBlueprint bldgProxy = Lod1BuildingProxyBuilder.BuildBatchedProxy(
                    owned.Buildings, triangulator: triangulator, roadSegments: owned.Segments);
                if (!bldgProxy.IsEmpty) set.Lod1BuildingProxy = bldgProxy;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (owned.WaterBodies != null && owned.WaterBodies.Count > 0)
            {
                WaterMeshSet water = WaterMeshBuilder.Build(owned.WaterBodies, triangulator);
                if (!water.Lakes.IsEmpty) set.WaterLakes = water.Lakes;
                if (!water.RiversAndCanals.IsEmpty) set.WaterRivers = water.RiversAndCanals;
            }

            set.GroundPlane = BuildChunkGroundQuad(minX, maxX, minZ, maxZ, GroundElevationY);
            set.ComputeMetrics();
            return set;
        }

        private static MeshBlueprint BuildChunkGroundQuad(float minX, float maxX, float minZ, float maxZ, float y)
        {
            var bp = new MeshBlueprint("Chunk_GroundPlane", 4);
            bp.AddUpwardQuad(
                new Vector3(minX, y, minZ),
                new Vector3(maxX, y, minZ),
                new Vector3(minX, y, maxZ),
                new Vector3(maxX, y, maxZ));
            // As in EnvironmentSceneBuilder, material tiling is per metre, not per chunk.
            for (int i = 0; i < bp.Vertices.Count; i++)
            {
                Vector3 v = bp.Vertices[i];
                bp.Uvs[i] = new Vector2(v.x, v.z);
            }
            return bp;
        }

        private static bool IsVehicularCapEligible(CanonicalRoadSegment seg)
        {
            return seg != null &&
                   seg.RoadClass != RoadClass.Footway &&
                   seg.RoadClass != RoadClass.Cycleway &&
                   seg.RoadClass != RoadClass.Pedestrian &&
                   seg.RoadClass != RoadClass.Track &&
                   seg.RoadClass != RoadClass.Other;
        }

        private static bool IsSubsumedByWiderRoad(CanonicalRoadSegment seg, RoadNetworkData context)
        {
            if (seg == null || seg.Layer != 0 || seg.Polyline == null || seg.Polyline.Length < 2 || context?.Segments == null)
                return false;
            if (!IsVehicularCapEligible(seg)) return false;

            float segLen = seg.Length > 0f ? seg.Length : PolylineMath2D.ComputePolylineLengthXZ(seg.Polyline);
            if (segLen >= 4.5f || seg.TotalWidth >= 8.0f) return false;

            Vector3 pStart = seg.Polyline[0];
            Vector3 pEnd = seg.Polyline[seg.Polyline.Length - 1];
            Vector2 s2 = new Vector2(pStart.x, pStart.z);
            Vector2 e2 = new Vector2(pEnd.x, pEnd.z);
            Vector2 m2 = (s2 + e2) * 0.5f;

            for (int i = 0; i < context.Segments.Count; i++)
            {
                var other = context.Segments[i];
                if (other == null || other.SegmentId == seg.SegmentId || other.Layer != 0 ||
                    other.Polyline == null || other.Polyline.Length < 2)
                    continue;
                if (!IsVehicularCapEligible(other) || other.TotalWidth < seg.TotalWidth + 4.0f)
                    continue;

                float radius = other.TotalWidth * 0.5f + 0.5f;
                float radSq = radius * radius;
                bool covS = false, covM = false, covE = false;

                for (int k = 0; k < other.Polyline.Length - 1; k++)
                {
                    Vector2 a = new Vector2(other.Polyline[k].x, other.Polyline[k].z);
                    Vector2 b = new Vector2(other.Polyline[k + 1].x, other.Polyline[k + 1].z);
                    if (!covS && PolylineMath2D.DistSqPointToSegment(s2, a, b) <= radSq) covS = true;
                    if (!covM && PolylineMath2D.DistSqPointToSegment(m2, a, b) <= radSq) covM = true;
                    if (!covE && PolylineMath2D.DistSqPointToSegment(e2, a, b) <= radSq) covE = true;
                    if (covS && covM && covE) return true;
                }
            }

            return false;
        }

        /// <summary>
        /// When a narrower side road starts or ends inside a wider arterial carriageway (e.g. an alley
        /// connected via a 1 m footway-crossing stub), trims its lane markings back to the arterial's kerb edge.
        /// </summary>
        private static float ComputeWiderRoadOverlapTrim(
            CanonicalRoadSegment seg,
            List<Vector3> pts,
            bool fromStart,
            RoadNetworkData context)
        {
            if (seg == null || seg.Layer != 0 || seg.TotalWidth >= 9.0f || pts == null || pts.Count < 2 || context?.Segments == null)
                return 0f;

            Vector3 ep = fromStart ? pts[0] : pts[pts.Count - 1];
            Vector2 ep2 = new Vector2(ep.x, ep.z);
            float maxTrim = 0f;

            for (int i = 0; i < context.Segments.Count; i++)
            {
                var other = context.Segments[i];
                if (other == null || other.SegmentId == seg.SegmentId || other.Layer != 0 ||
                    other.Polyline == null || other.Polyline.Length < 2)
                    continue;
                if (!IsVehicularCapEligible(other) || other.TotalWidth < seg.TotalWidth + 4.0f)
                    continue;

                float radius = other.TotalWidth * 0.5f + 0.35f;
                float radSq = radius * radius;
                bool epInside = false;
                for (int k = 0; k < other.Polyline.Length - 1; k++)
                {
                    Vector2 a = new Vector2(other.Polyline[k].x, other.Polyline[k].z);
                    Vector2 b = new Vector2(other.Polyline[k + 1].x, other.Polyline[k + 1].z);
                    if (PolylineMath2D.DistSqPointToSegment(ep2, a, b) <= radSq)
                    {
                        epInside = true;
                        break;
                    }
                }
                if (!epInside) continue;

                // Walk along pts from this end until we exit the wider road's carriageway
                float walked = 0f;
                int count = pts.Count;
                for (int step = 1; step < count; step++)
                {
                    Vector3 prev = fromStart ? pts[step - 1] : pts[count - step];
                    Vector3 curr = fromStart ? pts[step] : pts[count - 1 - step];
                    float segD = Vector3.Distance(prev, curr);
                    Vector2 c2 = new Vector2(curr.x, curr.z);

                    bool currInside = false;
                    for (int k = 0; k < other.Polyline.Length - 1; k++)
                    {
                        Vector2 a = new Vector2(other.Polyline[k].x, other.Polyline[k].z);
                        Vector2 b = new Vector2(other.Polyline[k + 1].x, other.Polyline[k + 1].z);
                        if (PolylineMath2D.DistSqPointToSegment(c2, a, b) <= radSq)
                        {
                            currInside = true;
                            break;
                        }
                    }

                    if (!currInside)
                    {
                        // Binary-refine exact kerb exit along [prev, curr]
                        float lo = 0f, hi = 1f;
                        for (int it = 0; it < 5; it++)
                        {
                            float mid = (lo + hi) * 0.5f;
                            Vector3 mp = Vector3.Lerp(prev, curr, mid);
                            Vector2 mp2 = new Vector2(mp.x, mp.z);
                            bool mIn = false;
                            for (int k = 0; k < other.Polyline.Length - 1; k++)
                            {
                                Vector2 a = new Vector2(other.Polyline[k].x, other.Polyline[k].z);
                                Vector2 b = new Vector2(other.Polyline[k + 1].x, other.Polyline[k + 1].z);
                                if (PolylineMath2D.DistSqPointToSegment(mp2, a, b) <= radSq) { mIn = true; break; }
                            }
                            if (mIn) lo = mid; else hi = mid;
                        }
                        maxTrim = Mathf.Max(maxTrim, walked + segD * hi);
                        break;
                    }

                    walked += segD;
                    if (walked > radius * 2.2f)
                    {
                        maxTrim = Mathf.Max(maxTrim, walked);
                        break;
                    }
                }
            }

            return maxTrim;
        }

        private static Dictionary<ulong, List<CanonicalRoadSegment>> BuildEndpointDegreeMap(RoadNetworkData context)
        {
            var map = new Dictionary<ulong, List<CanonicalRoadSegment>>();
            if (context?.Segments == null) return map;

            for (int i = 0; i < context.Segments.Count; i++)
            {
                var seg = context.Segments[i];
                if (seg == null) continue;
                RegisterEndpoint(map, seg.StartNodeId, seg);
                if (seg.EndNodeId != seg.StartNodeId)
                    RegisterEndpoint(map, seg.EndNodeId, seg);
            }
            return map;
        }

        private static void RegisterEndpoint(
            Dictionary<ulong, List<CanonicalRoadSegment>> map,
            ulong nodeId,
            CanonicalRoadSegment seg)
        {
            if (nodeId == 0UL) return;
            if (!map.TryGetValue(nodeId, out var list))
            {
                list = new List<CanonicalRoadSegment>(2);
                map[nodeId] = list;
            }
            list.Add(seg);
        }

        private static bool IsTrueDeadEndEndpoint(
            CanonicalRoadSegment seg,
            bool atStart,
            Dictionary<ulong, List<CanonicalRoadSegment>> nodeDegree)
        {
            ulong nodeId = atStart ? seg.StartNodeId : seg.EndNodeId;
            if (nodeId == 0UL || !nodeDegree.TryGetValue(nodeId, out var list)) return false;
            return list.Count == 1;
        }

        private static bool IsStraightContinuationEndpoint(
            CanonicalRoadSegment seg,
            bool atStart,
            RoadNetworkData context,
            Dictionary<ulong, List<CanonicalRoadSegment>> nodeDegree)
        {
            if (seg == null || seg.Polyline == null || seg.Polyline.Length < 2) return false;
            ulong nodeId = atStart ? seg.StartNodeId : seg.EndNodeId;
            if (nodeId == 0UL || !nodeDegree.TryGetValue(nodeId, out var list) || list.Count != 2)
                return false;

            CanonicalRoadSegment other = ReferenceEquals(list[0], seg) ? list[1] : list[0];
            if (other == null || other.Polyline == null || other.Polyline.Length < 2) return false;
            if (other.Layer != seg.Layer || other.IsNarrowAlley != seg.IsNarrowAlley || other.Oneway != seg.Oneway)
                return false;

            Vector3 dirSelfOut = atStart
                ? (seg.Polyline[1] - seg.Polyline[0])
                : (seg.Polyline[seg.Polyline.Length - 2] - seg.Polyline[seg.Polyline.Length - 1]);
            dirSelfOut.y = 0f;

            bool otherAtStart = other.StartNodeId == nodeId;
            Vector3 dirOtherOut = otherAtStart
                ? (other.Polyline[1] - other.Polyline[0])
                : (other.Polyline[other.Polyline.Length - 2] - other.Polyline[other.Polyline.Length - 1]);
            dirOtherOut.y = 0f;

            if (dirSelfOut.sqrMagnitude < 1e-6f || dirOtherOut.sqrMagnitude < 1e-6f) return false;
            dirSelfOut.Normalize();
            dirOtherOut.Normalize();

            // Two opposite outgoing vectors have dot ≈ -1 on a straight-through continuation.
            return Vector3.Dot(dirSelfOut, dirOtherOut) < -0.7f;
        }

        private static void AppendBlueprint(MeshBlueprint dst, MeshBlueprint src)
        {
            if (dst == null || src == null || src.IsEmpty) return;
            int offset = dst.Vertices.Count;
            dst.Vertices.AddRange(src.Vertices);
            dst.Normals.AddRange(src.Normals);
            dst.Uvs.AddRange(src.Uvs);
            if (src.Colors.Count > 0 && dst.Colors.Count == offset)
                dst.Colors.AddRange(src.Colors);

            var dstTris = dst.GetSubmeshTriangles(0);
            var srcTris = src.GetSubmeshTriangles(0);
            for (int i = 0; i < srcTris.Count; i++)
                dstTris.Add(srcTris[i] + offset);
        }
    }
}
