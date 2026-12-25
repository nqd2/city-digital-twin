using System.Collections.Generic;
using Project.Geometry.Editor.Hanoi;
using Project.Geometry.Unity;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Editor facade for chunked 3D urban trees and shallow roadside pocket trees.
    /// </summary>
    public class TreeScatterGenerator
    {
        public GameObject Generate(RoadNetworkData data, Transform envRoot)
        {
            var builder = new TreeSceneBuilder(HanoiMaterialManager.EditorProvider);
            return builder.Build(data, envRoot);
        }

        public GameObject GeneratePocketTrees(List<Vector3> spots, Transform envRoot)
        {
            var builder = new TreeSceneBuilder(HanoiMaterialManager.EditorProvider);
            return builder.BuildPocketTrees(spots, envRoot);
        }
    }
}
