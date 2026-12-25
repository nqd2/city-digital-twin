using System;
using UnityEngine;

namespace Project.Runtime.MapData
{
    /// <summary>
    /// Canonical representation of an OpenStreetMap building polygon structure (F-02).
    /// Stores local footprint vertices, levels, height, roof shape, and semantic tags.
    /// </summary>
    [Serializable]
    public class CanonicalBuilding
    {
        public ulong OsmWayId;
        public string Name = "";
        public string BuildingType = "yes";
        public float Height = 10.5f; // default 3 floors * 3.5m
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
