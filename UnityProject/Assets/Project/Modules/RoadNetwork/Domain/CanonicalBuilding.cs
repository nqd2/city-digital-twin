using System;
using UnityEngine;

namespace Project.RoadNetwork
{
    /// <summary>
    /// Canonical representation of an OpenStreetMap building polygon structure (F-02).
    /// Stores local footprint vertices, levels, height, roof shape, and semantic tags.
    /// </summary>
    [Serializable]
    public class CanonicalBuilding
    {
        public ulong OsmWayId;
        public sbyte Layer; // OSM grade; untagged buildings and legacy assets are at ground level.
        public string Name = "";
        public string BuildingType = "yes";
        public float Height = 10.5f; // default 3 floors * 3.5m
        public float MinHeight = 0f; // OSM min_height; 0 for grounded buildings and legacy assets.
        public float BuildingLevels = 3;
        public string RoofShape = "flat";
        public Vector3[] FootprintLocal;
        public ulong[] OsmNodeIds;

        public Vector3 Center
        {
            get
            {
                if (FootprintLocal == null || FootprintLocal.Length == 0) return Vector3.zero;
                Vector3 sum = Vector3.zero;
                for (int i = 0; i < FootprintLocal.Length; i++)
                {
                    sum += FootprintLocal[i];
                }
                return sum / FootprintLocal.Length;
            }
        }
    }
}
