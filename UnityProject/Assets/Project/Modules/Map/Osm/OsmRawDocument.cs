using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Map.Osm
{
    /// <summary>
    /// Raw OpenStreetMap node parsed from XML with projected local coordinates.
    /// </summary>
    public class RawOsmNode
    {
        public ulong Id;
        public double Latitude;
        public double Longitude;
        public Vector3 LocalPosition;
        public Dictionary<string, string> Tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Raw OpenStreetMap way parsed from XML.
    /// </summary>
    public class RawOsmWay
    {
        public ulong Id;
        public List<ulong> NodeRefs = new List<ulong>();
        public Dictionary<string, string> Tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Member reference belonging to a raw OpenStreetMap relation.
    /// </summary>
    public class RawOsmRelationMember
    {
        public string Type;
        public ulong Ref;
        public string Role;
    }

    /// <summary>
    /// Raw OpenStreetMap relation parsed from XML.
    /// </summary>
    public class RawOsmRelation
    {
        public ulong Id;
        public Dictionary<string, string> Tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<RawOsmRelationMember> Members = new List<RawOsmRelationMember>();
    }

    /// <summary>
    /// Intermediate representation of a parsed OpenStreetMap XML document in local metric space.
    /// Has zero dependency on RoadNetwork domain types.
    /// </summary>
    public class OsmRawDocument
    {
        public double OriginLatitude;
        public double OriginLongitude;
        public float ScaleCorrectionFactor = 1.0f;
        public Bounds LocalBounds;

        public Dictionary<ulong, RawOsmNode> Nodes = new Dictionary<ulong, RawOsmNode>();
        public List<RawOsmWay> Ways = new List<RawOsmWay>();
        public Dictionary<ulong, RawOsmWay> WayMap = new Dictionary<ulong, RawOsmWay>();
        public List<RawOsmRelation> Relations = new List<RawOsmRelation>();
        public List<RawOsmRelation> Multipolygons = new List<RawOsmRelation>();
    }
}
