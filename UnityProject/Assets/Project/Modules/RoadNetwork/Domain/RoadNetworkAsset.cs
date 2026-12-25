using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

namespace Project.RoadNetwork
{
    /// <summary>
    /// ScriptableObject container for persisting canonical RoadNetworkData as an asset.
    /// Enables editor inspection, caching, and versioned asset serialization.
    /// </summary>
    [MovedFrom(true, "Project.Runtime.MapData", "Project.Runtime.MapData", "RoadNetworkAsset")]
    [CreateAssetMenu(fileName = "RoadNetworkData", menuName = "TrafficSim/Road Network Data", order = 1)]
    public class RoadNetworkAsset : ScriptableObject
    {
        [SerializeField]
        private RoadNetworkData _data = new RoadNetworkData();

        public RoadNetworkData Data
        {
            get => _data;
            set => _data = value;
        }

        private void OnEnable()
        {
            if (_data != null)
            {
                _data.BuildIndexes();
            }
        }
    }
}
