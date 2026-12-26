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
            if (owned.Segments != null && owned.Segments.Count > 0)
            {
                RoadWidthTaperSolver taperSolver = RoadWidthTaperSolver.Build(context);
                var yellow = new MeshBlueprint("Markings_YellowCenter_Mesh", 512);
                var white = new MeshBlueprint("Markings_WhiteLane_Mesh", 512);
                var edge = new MeshBlueprint("Markings_WhiteEdge_Mesh", 256);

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

                    RoadMarkingBuilder.EmitSegmentBoundaryMarkings(seg, pts, elev, yellow, white, edge, taperSolver);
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

                // 3. Sidewalks, kerbs, and corner aprons (built over owned segments with halo awareness)
                cancellationToken.ThrowIfCancellationRequested();
                SidewalkMeshSet sw = SidewalkMeshBuilder.Build(owned);
                if (!sw.Sidewalk.IsEmpty) set.Sidewalk = sw.Sidewalk;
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
                var lands = LandAreaMeshBuilder.Build(owned.LandAreas, triangulator);
                foreach (var kv in lands)
                {
                    if (kv.Value != null && !kv.Value.IsEmpty)
                    {
                        set.LandAreas[kv.Key] = kv.Value;
                    }
                }
            }

            // 5. Chunk-aligned base ground quad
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
                MeshBlueprint bldgProxy = Lod1BuildingProxyBuilder.BuildBatchedProxy(owned.Buildings, triangulator: triangulator);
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
            return bp;
        }
    }
}
