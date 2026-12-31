using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.RoadNetwork
{
    /// <summary>
    /// Metadata header recording coordinate origin, bounding box, timestamps, and provenance hashes.
    /// </summary>
    [Serializable]
    public class MapMetadata
    {
        public string SourceHash = "";
        public string CacheKey = "";
        public string SourceContentHash = "";
        public string DatasetVersion = "";
        public string TimestampUtc = "";
        public double OriginLatitude;
        public double OriginLongitude;
        public double OriginElevation;
        public float RadiusMeters;
        public float ScaleCorrection = 1.0f;
        public Bounds BoundingBoxLocal;
        public int SegmentCount;
        public int LaneCount;
        public int JunctionCount;
        public int RestrictionCount;
        public int BuildingCount;
        public int WaterBodyCount;
        public int LandAreaCount;
        public int TreeCount;
        public string AttributionNotice = "© OpenStreetMap contributors (ODbL)";
    }

    /// <summary>
    /// Top-level canonical map data contract (F-04).
    /// Acts as the single source of truth between the OSM Importer, RoadMesh Renderer,
    /// TrafficSim Directed Lane Graph Baker, and NavMesh Baker.
    /// </summary>
    [Serializable]
    public class RoadNetworkData
    {
        public MapMetadata Metadata = new MapMetadata();
        public List<CanonicalRoadSegment> Segments = new List<CanonicalRoadSegment>();
        public List<CanonicalLane> Lanes = new List<CanonicalLane>();
        public List<CanonicalJunction> Junctions = new List<CanonicalJunction>();
        public List<TurnRestriction> Restrictions = new List<TurnRestriction>();
        public List<CanonicalBuilding> Buildings = new List<CanonicalBuilding>();
        public List<CanonicalWaterBody> WaterBodies = new List<CanonicalWaterBody>();
        public List<CanonicalLandArea> LandAreas = new List<CanonicalLandArea>();
        public List<CanonicalTree> Trees = new List<CanonicalTree>();

        // Fast runtime lookup dictionaries (populated via BuildIndexes)
        [NonSerialized] private Dictionary<long, CanonicalRoadSegment> _segmentMap;
        [NonSerialized] private Dictionary<string, CanonicalLane> _laneMap;
        [NonSerialized] private Dictionary<ulong, CanonicalJunction> _junctionMap;

        public IReadOnlyDictionary<long, CanonicalRoadSegment> SegmentMap
        {
            get
            {
                if (_segmentMap == null) BuildIndexes();
                return _segmentMap;
            }
        }

        public IReadOnlyDictionary<string, CanonicalLane> LaneMap
        {
            get
            {
                if (_laneMap == null) BuildIndexes();
                return _laneMap;
            }
        }

        public IReadOnlyDictionary<ulong, CanonicalJunction> JunctionMap
        {
            get
            {
                if (_junctionMap == null) BuildIndexes();
                return _junctionMap;
            }
        }

        public void BuildIndexes()
        {
            _segmentMap = new Dictionary<long, CanonicalRoadSegment>(Segments.Count);
            foreach (var seg in Segments)
            {
                if (seg != null)
                {
                    _segmentMap[seg.SegmentId] = seg;
                }
            }

            _laneMap = new Dictionary<string, CanonicalLane>(Lanes.Count);
            foreach (var lane in Lanes)
            {
                if (lane != null && !string.IsNullOrEmpty(lane.LaneId))
                {
                    _laneMap[lane.LaneId] = lane;
                }
            }

            _junctionMap = new Dictionary<ulong, CanonicalJunction>(Junctions.Count);
            foreach (var junc in Junctions)
            {
                if (junc != null)
                {
                    _junctionMap[junc.JunctionId] = junc;
                }
            }

            // Sync metadata counts
            Metadata.SegmentCount = Segments.Count;
            Metadata.LaneCount = Lanes.Count;
            Metadata.JunctionCount = Junctions.Count;
            Metadata.RestrictionCount = Restrictions.Count;
            Metadata.BuildingCount = Buildings != null ? Buildings.Count : 0;
            Metadata.WaterBodyCount = WaterBodies != null ? WaterBodies.Count : 0;
            Metadata.LandAreaCount = LandAreas != null ? LandAreas.Count : 0;
            Metadata.TreeCount = Trees != null ? Trees.Count : 0;
        }

        public bool TryGetSegment(long segmentId, out CanonicalRoadSegment segment)
        {
            if (_segmentMap == null) BuildIndexes();
            return _segmentMap.TryGetValue(segmentId, out segment);
        }

        public bool TryGetLane(string laneId, out CanonicalLane lane)
        {
            if (string.IsNullOrEmpty(laneId))
            {
                lane = null;
                return false;
            }

            if (_laneMap == null) BuildIndexes();
            return _laneMap.TryGetValue(laneId, out lane);
        }

        public bool TryGetJunction(ulong junctionId, out CanonicalJunction junction)
        {
            if (_junctionMap == null) BuildIndexes();
            return _junctionMap.TryGetValue(junctionId, out junction);
        }

        public void Clear()
        {
            Segments.Clear();
            Lanes.Clear();
            Junctions.Clear();
            Restrictions.Clear();
            Buildings?.Clear();
            WaterBodies?.Clear();
            LandAreas?.Clear();
            Trees?.Clear();
            _segmentMap?.Clear();
            _laneMap?.Clear();
            _junctionMap?.Clear();
        }
    }
}
