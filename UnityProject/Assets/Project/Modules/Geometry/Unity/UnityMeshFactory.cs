using Project.Geometry.Core.Common;
using Project.Geometry.Unity.Resources;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Converts pure <see cref="MeshBlueprint"/> instances into Unity <see cref="Mesh"/> and
    /// <see cref="GameObject"/> hierarchies with zero UnityEditor dependencies.
    /// </summary>
    public static class UnityMeshFactory
    {
        public static Mesh BuildMesh(MeshBlueprint blueprint)
        {
            if (blueprint == null || blueprint.IsEmpty) return null;

            var mesh = new Mesh
            {
                name = string.IsNullOrEmpty(blueprint.Name) ? "ProceduralMesh" : blueprint.Name,
                indexFormat = blueprint.Vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };

            mesh.SetVertices(blueprint.Vertices);
            if (blueprint.Normals.Count == blueprint.Vertices.Count)
                mesh.SetNormals(blueprint.Normals);
            if (blueprint.Uvs.Count == blueprint.Vertices.Count)
                mesh.SetUVs(0, blueprint.Uvs);
            if (blueprint.Uv1.Count == blueprint.Vertices.Count)
                mesh.SetUVs(1, blueprint.Uv1);
            if (blueprint.Uv2.Count == blueprint.Vertices.Count)
                mesh.SetUVs(2, blueprint.Uv2);
            if (blueprint.Colors.Count == blueprint.Vertices.Count)
                mesh.SetColors(blueprint.Colors);

            int subCount = blueprint.SubmeshTriangles.Count;
            mesh.subMeshCount = subCount;
            for (int sm = 0; sm < subCount; sm++)
            {
                mesh.SetTriangles(blueprint.SubmeshTriangles[sm], sm);
            }

            if (blueprint.Normals.Count != blueprint.Vertices.Count)
                mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        public static GameObject CreateMeshObject(
            string objectName,
            Transform parent,
            MeshBlueprint blueprint,
            Material material,
            bool addCollider = false,
            bool castShadows = true,
            bool receiveShadows = true,
            GeometryResourceOwner owner = null)
        {
            Mesh mesh = BuildMesh(blueprint);
            if (mesh == null) return null;

            owner?.RegisterOwnedMesh(mesh);

            var go = new GameObject(objectName);
            if (parent != null) go.transform.SetParent(parent, false);

            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            mr.receiveShadows = receiveShadows;

            if (owner != null && material != null)
            {
                owner.RegisterSharedMaterialIfUntracked(material);
            }

            MeshCollider col = addCollider ? go.AddComponent<MeshCollider>() : null;

            if (owner != null)
            {
                owner.AttachMesh(mf, col, mesh, ownsMesh: true);
            }
            else
            {
                mf.sharedMesh = mesh;
                if (col != null) col.sharedMesh = mesh;
            }

            return go;
        }

        public static GameObject CreateMultiMaterialMeshObject(
            string objectName,
            Transform parent,
            MeshBlueprint blueprint,
            Material[] materials,
            bool addCollider = false,
            bool castShadows = true,
            bool receiveShadows = true,
            GeometryResourceOwner owner = null)
        {
            Mesh mesh = BuildMesh(blueprint);
            if (mesh == null) return null;

            owner?.RegisterOwnedMesh(mesh);

            var go = new GameObject(objectName);
            if (parent != null) go.transform.SetParent(parent, false);

            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = materials;
            mr.shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            mr.receiveShadows = receiveShadows;

            if (owner != null && materials != null)
            {
                for (int i = 0; i < materials.Length; i++)
                {
                    if (materials[i] != null)
                    {
                        owner.RegisterSharedMaterialIfUntracked(materials[i]);
                    }
                }
            }

            MeshCollider col = addCollider ? go.AddComponent<MeshCollider>() : null;

            if (owner != null)
            {
                owner.AttachMesh(mf, col, mesh, ownsMesh: true);
            }
            else
            {
                mf.sharedMesh = mesh;
                if (col != null) col.sharedMesh = mesh;
            }

            return go;
        }
    }
}
