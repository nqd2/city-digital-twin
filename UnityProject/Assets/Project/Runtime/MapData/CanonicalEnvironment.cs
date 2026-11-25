using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Runtime.MapData
{
    public enum WaterBodyKind : byte
    {
        Lake = 0,
        Pond = 1,
        River = 2,
        Canal = 3,
        Stream = 4,
        Drain = 5,
        Reservoir = 6,
        Basin = 7
    }

    public enum LandAreaKind : byte
    {
        Park = 0,
        Garden = 1,
        Grass = 2,
        Forest = 3,
        Flowerbed = 4,
        Playground = 5,
        Square = 6,
        Parking = 7,
        RoadArea = 8,
        Campus = 9,
        ResidentialBlock = 10,
        Commercial = 11,
        Industrial = 12,
        Sports = 13
    }

    public enum TreeLeafType : byte
    {
        Unknown = 0,
        Broadleaved = 1,
        Needleleaved = 2,
        Palm = 3
    }

    /// <summary>
    /// Serializable closed 2D/3D polygon ring (Unity JsonUtility / ScriptableObject cannot serialize jagged arrays).
    /// </summary>
    [Serializable]
    public class PolygonRing
    {
        public Vector3[] Points = Array.Empty<Vector3>();

        public PolygonRing() { }

        public PolygonRing(Vector3[] points)
        {
            Points = points ?? Array.Empty<Vector3>();
        }
    }

    /// <summary>
    /// Canonical representation of a water body (lake, pond, river, canal, stream) from OpenStreetMap.
    /// Area bodies store OuterPolygonLocal + InnerHoles (islands); linear waterways store CenterlineLocal + Width.
    /// </summary>
    [Serializable]
    public class CanonicalWaterBody
    {
        public ulong OsmId;
        public string Name = "";
        public WaterBodyKind Kind = WaterBodyKind.Lake;
        public bool IsArea = true;
        public float Width = 8.0f;
        public Vector3[] OuterPolygonLocal = Array.Empty<Vector3>();
        public List<PolygonRing> InnerHoles = new List<PolygonRing>();
        public Vector3[] CenterlineLocal = Array.Empty<Vector3>();
    }

    /// <summary>
    /// Canonical representation of green space, plaza, parking, or road polygon area from OpenStreetMap.
    /// </summary>
    [Serializable]
    public class CanonicalLandArea
    {
        public ulong OsmId;
        public string Name = "";
        public LandAreaKind Kind = LandAreaKind.Park;
        public Vector3[] OuterPolygonLocal = Array.Empty<Vector3>();
        public List<PolygonRing> InnerHoles = new List<PolygonRing>();
    }

    /// <summary>
    /// Canonical representation of an individual tree (natural=tree or sampled from natural=tree_row).
    /// </summary>
    [Serializable]
    public class CanonicalTree
    {
        public ulong OsmNodeId;
        public Vector3 Position;
        public float HeightMeters = 7.5f;
        public float CanopyRadius = 3.2f;
        public TreeLeafType LeafType = TreeLeafType.Broadleaved;
        public int Seed;
    }
}
