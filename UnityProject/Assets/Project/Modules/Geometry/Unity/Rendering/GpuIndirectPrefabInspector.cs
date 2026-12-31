using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Geometry.Unity.Rendering
{
    /// <summary>
    /// Inspects and caches static prop prefabs eligible for GPU indirect instanced rendering
    /// based on shader <c>GpuIndirect=True</c> tags and mesh submesh topology.
    /// </summary>
    internal sealed class GpuIndirectPrefabInspector
    {
        internal sealed class PrefabPart
        {
            public Mesh Mesh;
            public int SubmeshIndex;
            public Material Material;
            public Matrix4x4 LocalMatrix;
            public Bounds LocalBounds;
        }

        internal sealed class CachedPrefabTemplate
        {
            public bool Supported;
            public List<PrefabPart> Parts;
        }

        private const string GpuIndirectShaderTag = "GpuIndirect";

        private readonly Dictionary<int, CachedPrefabTemplate> _cache = new Dictionary<int, CachedPrefabTemplate>();

        public CachedPrefabTemplate GetOrInspect(GameObject prefab)
        {
            int id = prefab.GetInstanceID();
            if (_cache.TryGetValue(id, out var cached)) return cached;

            var tpl = new CachedPrefabTemplate { Supported = true, Parts = new List<PrefabPart>() };
            var filters = CollectTargetMeshFilters(prefab);
            Matrix4x4 rootInv = prefab.transform.worldToLocalMatrix;

            for (int i = 0; i < filters.Count; i++)
            {
                var mf = filters[i];
                var mr = mf.GetComponent<MeshRenderer>();
                if (mf.sharedMesh == null || mr == null || !mr.enabled) continue;

                var mats = mr.sharedMaterials;
                if (mats == null || mats.Length == 0)
                {
                    tpl.Supported = false;
                    break;
                }

                Matrix4x4 localMat = rootInv * mf.transform.localToWorldMatrix;
                int subCount = Mathf.Min(mf.sharedMesh.subMeshCount, mats.Length);
                for (int s = 0; s < subCount; s++)
                {
                    Material mat = mats[s];
                    if (mat == null || mat.shader == null ||
                        !string.Equals(mat.GetTag(GpuIndirectShaderTag, false), "True", StringComparison.OrdinalIgnoreCase))
                    {
                        tpl.Supported = false;
                        break;
                    }

                    tpl.Parts.Add(new PrefabPart
                    {
                        Mesh = mf.sharedMesh,
                        SubmeshIndex = s,
                        Material = mat,
                        LocalMatrix = localMat,
                        LocalBounds = mf.sharedMesh.bounds
                    });
                }

                if (!tpl.Supported) break;
            }

            if (tpl.Parts.Count == 0) tpl.Supported = false;
            _cache[id] = tpl;
            return tpl;
        }

        public void Clear()
        {
            _cache.Clear();
        }

        private static List<MeshFilter> CollectTargetMeshFilters(GameObject prefab)
        {
            var result = new List<MeshFilter>(4);
            var lodGroup = prefab.GetComponentInChildren<LODGroup>(true);
            if (lodGroup != null)
            {
                LOD[] lods = lodGroup.GetLODs();
                if (lods != null && lods.Length > 0 && lods[0].renderers != null)
                {
                    for (int i = 0; i < lods[0].renderers.Length; i++)
                    {
                        Renderer ren = lods[0].renderers[i];
                        if (ren == null) continue;
                        var mf = ren.GetComponent<MeshFilter>();
                        if (mf != null) result.Add(mf);
                    }
                    if (result.Count > 0) return result;
                }
            }

            result.AddRange(prefab.GetComponentsInChildren<MeshFilter>(true));
            return result;
        }

        public static Bounds TransformBounds(Bounds local, Matrix4x4 m)
        {
            Vector3 c = m.MultiplyPoint3x4(local.center);
            Vector3 e = local.extents;
            Vector3 ax = new Vector3(Mathf.Abs(m.m00), Mathf.Abs(m.m10), Mathf.Abs(m.m20)) * e.x;
            Vector3 ay = new Vector3(Mathf.Abs(m.m01), Mathf.Abs(m.m11), Mathf.Abs(m.m21)) * e.y;
            Vector3 az = new Vector3(Mathf.Abs(m.m02), Mathf.Abs(m.m12), Mathf.Abs(m.m22)) * e.z;
            return new Bounds(c, (ax + ay + az) * 2f);
        }
    }
}
