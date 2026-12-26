using System.Collections.Generic;
using Project.Geometry.Core.Environment;
using Project.Geometry.Unity.Materials;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Runtime Unity scene builder for chunked 3D urban trees and shallow roadside pocket trees.
    /// </summary>
    public sealed class TreeSceneBuilder
    {
        private readonly IEnvironmentMaterialProvider _materials;

        public TreeSceneBuilder(IEnvironmentMaterialProvider materials)
        {
            _materials = materials;
        }

        public GameObject Build(RoadNetworkData data, Transform envRoot)
        {
            if (data == null || envRoot == null) return null;

            var instances = TreeScatterPlanner.CollectTreePlacements(data);
            if (instances.Count == 0) return null;

            return BuildChunkedTreeObject("Trees", "TreeChunk", instances, envRoot);
        }

        public GameObject BuildPocketTrees(IReadOnlyList<Vector3> spots, Transform envRoot)
        {
            if (spots == null || spots.Count == 0 || envRoot == null) return null;

            var instances = TreeScatterPlanner.CollectPocketTreePlacements(spots, minSpacing: 3.5f);
            if (instances.Count == 0) return null;

            return BuildChunkedTreeObject("PocketTrees", "PocketTreeChunk", instances, envRoot);
        }

        private GameObject BuildChunkedTreeObject(
            string rootName,
            string chunkPrefix,
            List<Project.Geometry.Core.Environment.TreeInstance> instances,
            Transform envRoot)
        {
            var treesRoot = new GameObject(rootName);
            treesRoot.transform.SetParent(envRoot, false);

            Material barkMat = _materials?.GetTreeBarkMaterial();
            Material foliageMat = _materials?.GetTreeFoliageMaterial();
            var mats = new[] { barkMat, foliageMat };

            var chunks = TreeMeshBuilder.BuildChunkedBlueprints(instances, chunkPrefix);
            foreach (var kv in chunks)
            {
                var bp = kv.Value;
                if (bp.IsEmpty) continue;

                UnityMeshFactory.CreateMultiMaterialMeshObject(
                    $"{chunkPrefix}_{kv.Key.cx}_{kv.Key.cz}",
                    treesRoot.transform,
                    bp,
                    mats,
                    addCollider: false,
                    castShadows: true,
                    receiveShadows: true);
            }

            return treesRoot;
        }
    }
}
