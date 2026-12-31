using System;
using System.Collections.Generic;
using Project.Geometry.Core.Environment;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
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

        public GameObject Build(RoadNetworkData data, Transform envRoot, GeometryResourceOwner owner = null)
        {
            if (data == null || envRoot == null) return null;

            var instances = TreeScatterPlanner.CollectTreePlacements(data);
            if (instances.Count == 0) return null;

            return BuildChunkedTreeObject("Trees", "TreeChunk", instances, envRoot, owner);
        }

        public IEnvironmentGeometryInstance BuildInstance(
            RoadNetworkData data,
            Transform parent = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (data == null) return null;

            var owner = new GeometryResourceOwner(isPersistentAsset);
            try
            {
                var instances = TreeScatterPlanner.CollectTreePlacements(data);
                if (instances.Count == 0)
                {
                    owner.Dispose();
                    return null;
                }

                GameObject root = BuildChunkedTreeObject("Trees", "TreeChunk", instances, parent, owner);
                owner.SetRoot(root);
                var refs = new EnvironmentSceneReferences { Root = root, TreesRoot = root.transform };
                return new EnvironmentGeometryInstance(root, refs, owner);
            }
            catch
            {
                owner.Dispose();
                throw;
            }
        }

        public GameObject BuildPocketTrees(IReadOnlyList<Vector3> spots, Transform envRoot, GeometryResourceOwner owner = null)
        {
            if (spots == null || spots.Count == 0 || envRoot == null) return null;

            var instances = TreeScatterPlanner.CollectPocketTreePlacements(spots, minSpacing: 3.5f);
            if (instances.Count == 0) return null;

            return BuildChunkedTreeObject("PocketTrees", "PocketTreeChunk", instances, envRoot, owner);
        }

        public IEnvironmentGeometryInstance BuildPocketTreesInstance(
            IReadOnlyList<Vector3> spots,
            Transform parent = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (spots == null || spots.Count == 0) return null;

            var owner = new GeometryResourceOwner(isPersistentAsset);
            try
            {
                var instances = TreeScatterPlanner.CollectPocketTreePlacements(spots, minSpacing: 3.5f);
                if (instances.Count == 0)
                {
                    owner.Dispose();
                    return null;
                }

                GameObject root = BuildChunkedTreeObject("PocketTrees", "PocketTreeChunk", instances, parent, owner);
                owner.SetRoot(root);
                var refs = new EnvironmentSceneReferences { Root = root, PocketTreesRoot = root.transform };
                return new EnvironmentGeometryInstance(root, refs, owner);
            }
            catch
            {
                owner.Dispose();
                throw;
            }
        }

        private GameObject BuildChunkedTreeObject(
            string rootName,
            string chunkPrefix,
            List<Project.Geometry.Core.Environment.TreeInstance> instances,
            Transform envRoot,
            GeometryResourceOwner owner)
        {
            var treesRoot = new GameObject(rootName);
            if (envRoot != null) treesRoot.transform.SetParent(envRoot, false);
            owner?.TrackOwnedGameObject(treesRoot);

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
                    receiveShadows: true,
                    owner: owner);
            }

            return treesRoot;
        }
    }
}
