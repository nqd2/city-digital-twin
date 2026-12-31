using System.Collections.Generic;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Unity.Materials;
using UnityEngine;

namespace Project.Configuration.Hanoi
{
    /// <summary>
    /// Runtime ScriptableObject holding pre-baked Hanoi material and prefab references for
    /// zero-AssetDatabase runtime geometry streaming and Player builds.
    /// </summary>
    [CreateAssetMenu(fileName = "HanoiMaterialCatalog", menuName = "CityDigitalTwin/Hanoi Material Catalog")]
    public class HanoiMaterialCatalog : ScriptableObject,
        IHanoiMaterialProvider,
        IRoadMaterialProvider,
        IEnvironmentMaterialProvider,
        IBuildingMaterialProvider,
        IBuildingVariantCatalog,
        IBuildingPrefabProvider,
        IBuildingVariantMeshProvider,
        IStreetDressingProvider
    {
        [Header("Architecture & Roads")]
        public Material KitMaterial;
        public Material GlassMaterial;
        public Material AsphaltMaterial;
        public Material SidewalkMaterial;
        public Material KerbMaterial;

        [Header("Environment & Nature")]
        public Material WaterLakeMaterial;
        public Material WaterRiverMaterial;
        public Material GrassMaterial;
        public Material ParkMaterial;
        public Material FlowerbedMaterial;
        public Material PlazaMaterial;
        public Material ParkingMaterial;
        public Material GroundPlaneMaterial;
        public Material ShoreKerbMaterial;
        public Material TreeBarkMaterial;
        public Material TreeFoliageMaterial;

        [Header("Building Library")]
        public List<BuildingVariant> BuildingLibrary = new List<BuildingVariant>();

        [Header("Street Dressing (Trees, Poles, Clutter, Pedestrians)")]
        public List<GameObject> TreePrefabs = new List<GameObject>();
        public GameObject StreetLampArterialPrefab;
        public GameObject UtilityPoleAlleyPrefab;
        public GameObject PlanterBoxPrefab;
        public List<GameObject> SidewalkClutterPrefabs = new List<GameObject>();
        public List<GameObject> ScooterPrefabs = new List<GameObject>();
        public Material PowerlineMaterial;
        public List<GameObject> CharacterPrefabsPS2 = new List<GameObject>();
        public GameObject TrafficPolicePrefabPS2;
        public GameObject ProtagonistPrefab;

        [Header("Vehicles (Normalized 3D Traffic Meshes)")]
        public Mesh MotorbikeMesh;
        public Mesh MotorbikeCompactMesh;
        public Mesh MotorbikeHighWheelMesh;
        public Mesh MotorbikeStoppedMesh;
        public Mesh MotorbikeCompactStoppedMesh;
        public Mesh MotorbikeHighWheelStoppedMesh;
        public Mesh SedanMesh;
        public Mesh SuvMesh;
        public Mesh TruckMesh;
        public Mesh BusMesh;

        private readonly Dictionary<string, Mesh> _scaledVariantMeshCache = new Dictionary<string, Mesh>();

        public Material GetKitMaterial() => KitMaterial;
        public Material GetFacadeKitMaterial() => KitMaterial;
        public ITrimAtlasProvider TrimAtlas => HanoiTrimAtlasAdapter.Instance;
        public Material GetGlassMaterial() => GlassMaterial;
        public Material GetAsphaltMaterial() => AsphaltMaterial;
        public Material GetSidewalkMaterial() => SidewalkMaterial;
        public Material GetKerbMaterial() => KerbMaterial;
        public Material GetWaterLakeMaterial() => WaterLakeMaterial;
        public Material GetWaterRiverMaterial() => WaterRiverMaterial;
        public Material GetGrassMaterial() => GrassMaterial;
        public Material GetParkMaterial() => ParkMaterial;
        public Material GetFlowerbedMaterial() => FlowerbedMaterial;
        public Material GetPlazaMaterial() => PlazaMaterial;
        public Material GetParkingMaterial() => ParkingMaterial;
        public Material GetRoadAreaMaterial() => AsphaltMaterial;
        public Material GetGroundPlaneMaterial() => GroundPlaneMaterial;
        public Material GetShoreKerbMaterial() => ShoreKerbMaterial != null ? ShoreKerbMaterial : KerbMaterial;
        public Material GetTreeBarkMaterial() => TreeBarkMaterial;
        public Material GetTreeFoliageMaterial() => TreeFoliageMaterial;
        public IReadOnlyList<BuildingVariant> LoadBuildingLibrary() => BuildingLibrary;

        public IReadOnlyList<BuildingVariantSpec> GetBuildingVariants()
        {
            return HanoiTrimAtlasAdapter.ToVariantSpecs(BuildingLibrary);
        }

        public GameObject GetBuildingVariantPrefab(int libraryIndex)
        {
            var lib = BuildingLibrary;
            if (lib == null || libraryIndex < 0 || libraryIndex >= lib.Count)
                return null;
            var variant = lib[libraryIndex];
            return variant != null ? variant.gameObject : null;
        }

        public Mesh AcquireTwoSubmeshVariantMesh(int libraryIndex, float scaleX, float scaleZ, out bool callerOwnsMesh)
        {
            callerOwnsMesh = false;
            var lib = BuildingLibrary;
            if (lib == null || libraryIndex < 0 || libraryIndex >= lib.Count)
                return null;
            var variant = lib[libraryIndex];
            Mesh mesh = BuildTwoSubmeshVariantMesh(variant, scaleX, scaleZ);
            callerOwnsMesh = mesh != null;
            return mesh;
        }

        public IReadOnlyList<GameObject> GetTreePrefabs() => TreePrefabs;
        public GameObject GetArterialPolePrefab() => StreetLampArterialPrefab;
        public GameObject GetAlleyPolePrefab() => UtilityPoleAlleyPrefab;
        public GameObject GetPlanterBoxPrefab() => PlanterBoxPrefab;
        public IReadOnlyList<GameObject> GetSidewalkClutterPrefabs() => SidewalkClutterPrefabs;
        public GameObject GetScooterPrefab(int variantIndex)
        {
            if (ScooterPrefabs == null || ScooterPrefabs.Count == 0) return null;
            int idx = ((variantIndex % ScooterPrefabs.Count) + ScooterPrefabs.Count) % ScooterPrefabs.Count;
            return ScooterPrefabs[idx];
        }
        public Material GetPowerlineMaterial() => PowerlineMaterial;
        public IReadOnlyList<GameObject> GetCharacterPrefabs() => CharacterPrefabsPS2;
        public GameObject GetTrafficPolicePrefab() => TrafficPolicePrefabPS2;

        private void OnDisable()
        {
            ClearScaledMeshCache();
        }

        public void SetNightLights(float fraction)
        {
            fraction = Mathf.Clamp01(fraction);
            if (KitMaterial != null && KitMaterial.HasProperty("_NightLights"))
                KitMaterial.SetFloat("_NightLights", fraction);
            if (GlassMaterial != null && GlassMaterial.HasProperty("_NightLights"))
                GlassMaterial.SetFloat("_NightLights", fraction);
        }

        public Mesh BuildTwoSubmeshVariantMesh(BuildingVariant variant, float scaleX, float scaleZ)
        {
            return BuildTwoSubmeshVariantMesh(variant, scaleX, scaleZ, _scaledVariantMeshCache);
        }

        public void ClearScaledMeshCache()
        {
            foreach (var kv in _scaledVariantMeshCache)
            {
                if (kv.Value != null)
                {
                    if (Application.isPlaying) Destroy(kv.Value);
                    else DestroyImmediate(kv.Value);
                }
            }
            _scaledVariantMeshCache.Clear();
        }

        /// <summary>
        /// Runtime-safe 2-submesh variant mesh builder (submesh 0 = walls/details, submesh 1 = roof faces)
        /// from a library variant's LOD0 mesh, scaled to match lot width (x) and depthScale (z).
        /// </summary>
        public static Mesh BuildTwoSubmeshVariantMesh(
            BuildingVariant variant,
            float scaleX,
            float scaleZ,
            Dictionary<string, Mesh> templateCache)
        {
            if (variant == null) return null;

            Mesh sourceMesh = null;
            var mfs = variant.GetComponentsInChildren<MeshFilter>(true);
            foreach (var mf in mfs)
            {
                if (mf != null && mf.sharedMesh != null && mf.name.EndsWith("_LOD0"))
                {
                    sourceMesh = mf.sharedMesh;
                    break;
                }
            }
            if (sourceMesh == null && mfs.Length > 0)
            {
                sourceMesh = mfs[0].sharedMesh;
            }
            if (sourceMesh == null) return null;

            string key = $"{variant.variantId}_{scaleX:F2}_{scaleZ:F2}";
            Mesh template = null;
            if (templateCache == null || !templateCache.TryGetValue(key, out template) || template == null)
            {
                template = CreateScaledTwoSubmeshMesh(sourceMesh, scaleX, scaleZ);
                template.name = $"{variant.variantId}_Mesh";
                if (templateCache != null)
                {
                    templateCache[key] = template;
                }
            }

            return Instantiate(template);
        }

        private static Mesh CreateScaledTwoSubmeshMesh(Mesh src, float scaleX, float scaleZ)
        {
            Vector3[] srcVerts = src.vertices;
            Vector3[] srcNorms = src.normals;
            Vector4[] srcTangents = src.tangents;
            Vector2[] srcUv0 = src.uv;
            Vector2[] srcUv1 = src.uv2;
            Color32[] srcColors = src.colors32;

            int vCount = srcVerts.Length;
            Vector3[] verts = new Vector3[vCount];
            Vector3[] norms = srcNorms != null && srcNorms.Length == vCount ? new Vector3[vCount] : null;

            Vector3 invScale = new Vector3(1f / Mathf.Max(scaleX, 0.05f), 1f, 1f / Mathf.Max(scaleZ, 0.05f));
            for (int i = 0; i < vCount; i++)
            {
                verts[i] = new Vector3(srcVerts[i].x * scaleX, srcVerts[i].y, srcVerts[i].z * scaleZ);
                if (norms != null)
                {
                    norms[i] = Vector3.Scale(srcNorms[i], invScale).normalized;
                }
            }

            Rect roofRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Roof);
            Rect rooftopRect = HanoiTrimRegions.GetUvRect(HanoiTrimRegions.Region.Rooftop);

            var wallTris = new List<int>();
            var roofTris = new List<int>();

            float maxY = 0f;
            for (int i = 0; i < vCount; i++)
            {
                if (verts[i].y > maxY) maxY = verts[i].y;
            }
            float roofThresholdY = Mathf.Max(2.5f, maxY - 3.6f);

            for (int sm = 0; sm < src.subMeshCount; sm++)
            {
                int[] tris = src.GetTriangles(sm);
                for (int t = 0; t < tris.Length; t += 3)
                {
                    int i0 = tris[t];
                    int i1 = tris[t + 1];
                    int i2 = tris[t + 2];

                    bool isRoof = false;
                    if (srcUv0 != null && srcUv0.Length == vCount)
                    {
                        Vector2 uvMid = (srcUv0[i0] + srcUv0[i1] + srcUv0[i2]) / 3f;
                        if (roofRect.Contains(uvMid) || rooftopRect.Contains(uvMid))
                        {
                            isRoof = true;
                        }
                    }
                    if (!isRoof && norms != null)
                    {
                        float ny = (norms[i0].y + norms[i1].y + norms[i2].y) / 3f;
                        float ym = (verts[i0].y + verts[i1].y + verts[i2].y) / 3f;
                        if (ny > 0.65f && ym >= roofThresholdY)
                        {
                            isRoof = true;
                        }
                    }

                    var target = isRoof ? roofTris : wallTris;
                    target.Add(i0);
                    target.Add(i1);
                    target.Add(i2);
                }
            }

            if (roofTris.Count == 0 && wallTris.Count >= 3)
            {
                int last = wallTris.Count - 3;
                roofTris.Add(wallTris[last]);
                roofTris.Add(wallTris[last + 1]);
                roofTris.Add(wallTris[last + 2]);
                wallTris.RemoveRange(last, 3);
            }
            else if (wallTris.Count == 0 && roofTris.Count >= 3)
            {
                int last = roofTris.Count - 3;
                wallTris.Add(roofTris[last]);
                wallTris.Add(roofTris[last + 1]);
                wallTris.Add(roofTris[last + 2]);
                roofTris.RemoveRange(last, 3);
            }

            Mesh dst = new Mesh();
            dst.vertices = verts;
            if (norms != null) dst.normals = norms;
            if (srcTangents != null && srcTangents.Length == vCount) dst.tangents = srcTangents;
            if (srcUv0 != null && srcUv0.Length == vCount) dst.uv = srcUv0;
            if (srcUv1 != null && srcUv1.Length == vCount) dst.uv2 = srcUv1;
            if (srcColors != null && srcColors.Length == vCount) dst.colors32 = srcColors;

            dst.subMeshCount = 2;
            dst.SetTriangles(wallTris, 0);
            dst.SetTriangles(roofTris, 1);
            if (norms == null) dst.RecalculateNormals();
            dst.RecalculateBounds();
            return dst;
        }
    }
}
