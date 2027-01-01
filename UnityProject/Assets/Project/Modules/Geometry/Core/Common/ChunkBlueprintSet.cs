using System.Collections.Generic;
using Project.Geometry.Core.Environment;
using Project.Geometry.Core.Buildings;
using Project.RoadNetwork;

namespace Project.Geometry.Core.Common
{
    /// <summary>
    /// Pure C# container of pre-computed <see cref="MeshBlueprint"/>s for a single world chunk at
    /// either LOD0 (full detail) or LOD1 (batched proxy). Contains zero UnityEngine.Object references
    /// so it can be constructed entirely on a background worker thread.
    /// </summary>
    public sealed class ChunkBlueprintSet
    {
        public bool IsLod0;
        public Buildings.StreetLotPlanResult StreetLots { get; internal set; }
        public Buildings.BuildingClearanceMap BuildingClearance { get; internal set; }
        public readonly List<MeshBlueprint> RoadRibbons = new List<MeshBlueprint>();
        public readonly List<MeshBlueprint> JunctionSurfaces = new List<MeshBlueprint>();

        public MeshBlueprint YellowMarkings;
        public MeshBlueprint WhiteMarkings;
        public MeshBlueprint EdgeMarkings;

        public MeshBlueprint Sidewalk;
        public MeshBlueprint Kerb;
        public MeshBlueprint CornerApron;
        public MeshBlueprint ElevatedViaducts;

        public MeshBlueprint Lod1RoadProxy;
        public MeshBlueprint Lod1BuildingProxy;

        public MeshBlueprint WaterLakes;
        public MeshBlueprint WaterRivers;
        public MeshBlueprint WaterEmbankments;
        public readonly Dictionary<LandAreaKind, MeshBlueprint> LandAreas = new Dictionary<LandAreaKind, MeshBlueprint>();
        public readonly Dictionary<FeatureVisualCategory, MeshBlueprint> FeatureMeshes = new Dictionary<FeatureVisualCategory, MeshBlueprint>();
        public MeshBlueprint TechnicalOverlayMesh;
        public readonly List<FeatureTraceEntry> FeatureTraces = new List<FeatureTraceEntry>();
        public MeshBlueprint GroundPlane;
        public StreetDressingPlan StreetDressing;

        public int TotalVertexCount { get; private set; }
        public int TotalTriangleCount { get; private set; }
        public long EstimatedMemoryBytes { get; private set; }

        public void ComputeMetrics()
        {
            int verts = 0;
            int tris = 0;

            void Accum(MeshBlueprint bp)
            {
                if (bp == null || bp.IsEmpty) return;
                verts += bp.Vertices.Count;
                for (int i = 0; i < bp.SubmeshTriangles.Count; i++)
                {
                    tris += bp.SubmeshTriangles[i].Count / 3;
                }
            }

            for (int i = 0; i < RoadRibbons.Count; i++) Accum(RoadRibbons[i]);
            for (int i = 0; i < JunctionSurfaces.Count; i++) Accum(JunctionSurfaces[i]);
            Accum(YellowMarkings);
            Accum(WhiteMarkings);
            Accum(EdgeMarkings);
            Accum(Sidewalk);
            Accum(Kerb);
            Accum(CornerApron);
            Accum(ElevatedViaducts);
            Accum(Lod1RoadProxy);
            Accum(Lod1BuildingProxy);
            Accum(WaterLakes);
            Accum(WaterRivers);
            Accum(WaterEmbankments);
            foreach (var kv in LandAreas) Accum(kv.Value);
            foreach (var kv in FeatureMeshes) Accum(kv.Value);
            Accum(TechnicalOverlayMesh);
            Accum(GroundPlane);
            if (StreetDressing != null) Accum(StreetDressing.Powerlines);

            TotalVertexCount = verts;
            TotalTriangleCount = tris;
            // Approximate GPU+CPU footprint: ~48 bytes/vertex (pos+norm+uv+color) + 12 bytes/triangle
            EstimatedMemoryBytes = (long)verts * 48L + (long)tris * 12L;
        }
    }
}
