using System;
using System.Collections.Generic;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Spatial;

namespace Project.WorldStreaming.Topology
{
    /// <summary>
    /// Maintains canonical cross-chunk road topology across resident chunks and deterministically
    /// stitches any contiguous chunk window into a self-contained <see cref="RoadNetworkData"/>
    /// with zero duplicate IDs and zero dangling boundary references.
    /// </summary>
    public sealed class CrossChunkTopologyGraph
    {
        private readonly Dictionary<ChunkCoord, ChunkPayload> _chunks = new Dictionary<ChunkCoord, ChunkPayload>();
        private readonly Dictionary<ulong, ChunkCoord> _junctionOwners = new Dictionary<ulong, ChunkCoord>();
        private readonly Dictionary<long, ChunkCoord> _segmentOwners = new Dictionary<long, ChunkCoord>();

        public int LoadedChunkCount => _chunks.Count;
        public int TopologyRevision { get; private set; }

        public bool ContainsChunk(ChunkCoord coord) => _chunks.ContainsKey(coord);

        public void CopyLoadedChunks(List<ChunkCoord> destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            destination.Clear();
            foreach (var kv in _chunks) destination.Add(kv.Key);
        }

        public bool TryGetPayload(ChunkCoord coord, out ChunkPayload payload) =>
            _chunks.TryGetValue(coord, out payload);

        public bool TryGetSegmentOwner(long segmentId, out ChunkCoord owner) =>
            _segmentOwners.TryGetValue(segmentId, out owner);

        public bool TryGetJunctionOwner(ulong junctionId, out ChunkCoord owner) =>
            _junctionOwners.TryGetValue(junctionId, out owner);

        public void RegisterChunk(ChunkPayload payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));

            if (_chunks.TryGetValue(payload.Coord, out ChunkPayload current))
            {
                // Pure visual LOD0 <-> LOD1 rebuilds reuse the identical underlying OwnedNetwork payload.
                // Do not unregister/re-register or bump TopologyRevision when road topology is unchanged.
                if (ReferenceEquals(current, payload) || ReferenceEquals(current.OwnedNetwork, payload.OwnedNetwork))
                {
                    return;
                }

                UnregisterChunk(payload.Coord);
            }

            _chunks[payload.Coord] = payload;
            var owned = payload.OwnedNetwork;

            if (owned.Segments != null)
            {
                for (int i = 0; i < owned.Segments.Count; i++)
                {
                    var seg = owned.Segments[i];
                    if (seg != null) _segmentOwners[seg.SegmentId] = payload.Coord;
                }
            }

            if (owned.Junctions != null)
            {
                for (int i = 0; i < owned.Junctions.Count; i++)
                {
                    var junc = owned.Junctions[i];
                    if (junc != null) _junctionOwners[junc.JunctionId] = payload.Coord;
                }
            }

            TopologyRevision++;
        }

        public bool UnregisterChunk(ChunkCoord coord)
        {
            if (!_chunks.TryGetValue(coord, out ChunkPayload existing))
            {
                return false;
            }

            _chunks.Remove(coord);

            var owned = existing.OwnedNetwork;
            if (owned.Segments != null)
            {
                for (int i = 0; i < owned.Segments.Count; i++)
                {
                    var seg = owned.Segments[i];
                    if (seg != null && _segmentOwners.TryGetValue(seg.SegmentId, out var owner) && owner == coord)
                    {
                        _segmentOwners.Remove(seg.SegmentId);
                    }
                }
            }

            if (owned.Junctions != null)
            {
                for (int i = 0; i < owned.Junctions.Count; i++)
                {
                    var junc = owned.Junctions[i];
                    if (junc != null && _junctionOwners.TryGetValue(junc.JunctionId, out var owner) && owner == coord)
                    {
                        _junctionOwners.Remove(junc.JunctionId);
                    }
                }
            }

            TopologyRevision++;
            return true;
        }

        public void Clear()
        {
            _chunks.Clear();
            _junctionOwners.Clear();
            _segmentOwners.Clear();
            TopologyRevision++;
        }

        /// <summary>
        /// Enumerates all cross-chunk boundary ports where an owned segment's endpoint node
        /// lies outside the segment's owning chunk.
        /// </summary>
        public List<BoundaryPort> CollectBoundaryPorts()
        {
            var ports = new List<BoundaryPort>();
            var sortedCoords = new List<ChunkCoord>(_chunks.Keys);
            sortedCoords.Sort();

            for (int c = 0; c < sortedCoords.Count; c++)
            {
                ChunkCoord coord = sortedCoords[c];
                ChunkPayload payload = _chunks[coord];
                var segs = payload.OwnedNetwork.Segments;
                if (segs == null) continue;

                for (int i = 0; i < segs.Count; i++)
                {
                    var seg = segs[i];
                    if (seg == null) continue;
                    TryAddPort(seg.StartNodeId, seg.SegmentId, coord, ports);
                    TryAddPort(seg.EndNodeId, seg.SegmentId, coord, ports);
                }
            }

            return ports;
        }

        /// <summary>
        /// Deterministically stitches the requested chunk window (or all loaded chunks if null)
        /// into a canonical <see cref="RoadNetworkData"/>. Junction connections and turn curves
        /// are filtered strictly to segments/lanes present in the window so partial unloads
        /// never leave dangling references.
        /// </summary>
        public RoadNetworkData BuildStitchedNetwork(IEnumerable<ChunkCoord> windowCoords = null)
        {
            var selectedCoords = new List<ChunkCoord>();
            if (windowCoords == null)
            {
                selectedCoords.AddRange(_chunks.Keys);
            }
            else
            {
                var seen = new HashSet<ChunkCoord>();
                foreach (ChunkCoord c in windowCoords)
                {
                    if (_chunks.ContainsKey(c) && seen.Add(c))
                    {
                        selectedCoords.Add(c);
                    }
                }
            }

            selectedCoords.Sort();

            var stitched = new RoadNetworkData();
            var segIds = new HashSet<long>();
            var laneIds = new HashSet<string>(StringComparer.Ordinal);
            var juncMap = new Dictionary<ulong, CanonicalJunction>();
            var restrictionKeys = new HashSet<string>(StringComparer.Ordinal);
            bool metadataCopied = false;

            // Pass 1: Collect owned segments, lanes, and restrictions deterministically.
            for (int c = 0; c < selectedCoords.Count; c++)
            {
                ChunkPayload payload = _chunks[selectedCoords[c]];
                RoadNetworkData owned = payload.OwnedNetwork;

                if (!metadataCopied && owned.Metadata != null)
                {
                    stitched.Metadata = new MapMetadata
                    {
                        OriginLatitude = owned.Metadata.OriginLatitude,
                        OriginLongitude = owned.Metadata.OriginLongitude,
                        OriginElevation = owned.Metadata.OriginElevation,
                        ScaleCorrection = owned.Metadata.ScaleCorrection,
                        DatasetVersion = owned.Metadata.DatasetVersion,
                        AttributionNotice = owned.Metadata.AttributionNotice
                    };
                    metadataCopied = true;
                }

                if (owned.Segments != null)
                {
                    for (int i = 0; i < owned.Segments.Count; i++)
                    {
                        var seg = owned.Segments[i];
                        if (seg != null && segIds.Add(seg.SegmentId))
                        {
                            stitched.Segments.Add(seg);
                        }
                    }
                }

                if (owned.Lanes != null)
                {
                    for (int i = 0; i < owned.Lanes.Count; i++)
                    {
                        var lane = owned.Lanes[i];
                        if (lane != null && !string.IsNullOrEmpty(lane.LaneId) && laneIds.Add(lane.LaneId))
                        {
                            stitched.Lanes.Add(lane);
                        }
                    }
                }

                if (owned.Junctions != null)
                {
                    for (int i = 0; i < owned.Junctions.Count; i++)
                    {
                        var j = owned.Junctions[i];
                        if (j != null && !juncMap.ContainsKey(j.JunctionId))
                        {
                            juncMap[j.JunctionId] = j;
                        }
                    }
                }

                if (owned.Restrictions != null)
                {
                    for (int i = 0; i < owned.Restrictions.Count; i++)
                    {
                        var r = owned.Restrictions[i];
                        if (r == null) continue;
                        string key = $"{r.FromWayId}:{r.ViaNodeId}:{r.ToWayId}:{(int)r.RestrictionType}";
                        if (restrictionKeys.Add(key))
                        {
                            stitched.Restrictions.Add(r);
                        }
                    }
                }
            }

            // Include boundary halo junctions referenced by included segments so endpoint topology stays closed.
            for (int c = 0; c < selectedCoords.Count; c++)
            {
                ChunkPayload payload = _chunks[selectedCoords[c]];
                for (int i = 0; i < payload.BoundaryHaloJunctions.Count; i++)
                {
                    var hj = payload.BoundaryHaloJunctions[i];
                    if (hj != null && !juncMap.ContainsKey(hj.JunctionId))
                    {
                        juncMap[hj.JunctionId] = hj;
                    }
                }
            }

            // Deterministic ordering independent of chunk load order.
            stitched.Segments.Sort((a, b) => a.SegmentId.CompareTo(b.SegmentId));
            stitched.Lanes.Sort((a, b) => string.CompareOrdinal(a.LaneId, b.LaneId));

            var sortedJuncIds = new List<ulong>(juncMap.Keys);
            sortedJuncIds.Sort();

            // Pass 2: Clone & filter junction connection lists strictly to segments/lanes present in the window.
            for (int i = 0; i < sortedJuncIds.Count; i++)
            {
                CanonicalJunction src = juncMap[sortedJuncIds[i]];
                var filtered = new CanonicalJunction
                {
                    JunctionId = src.JunctionId,
                    OsmNodeId = src.OsmNodeId,
                    Position = src.Position,
                    Layer = src.Layer,
                    ControlType = src.ControlType,
                    SignalCycleTime = src.SignalCycleTime
                };

                if (src.ConnectedSegmentIds != null)
                {
                    for (int k = 0; k < src.ConnectedSegmentIds.Count; k++)
                    {
                        long sid = src.ConnectedSegmentIds[k];
                        if (segIds.Contains(sid)) filtered.ConnectedSegmentIds.Add(sid);
                    }
                }

                if (filtered.ConnectedSegmentIds.Count == 0)
                {
                    continue;
                }

                if (src.IncomingLaneIds != null)
                {
                    for (int k = 0; k < src.IncomingLaneIds.Count; k++)
                    {
                        string lid = src.IncomingLaneIds[k];
                        if (laneIds.Contains(lid)) filtered.IncomingLaneIds.Add(lid);
                    }
                }

                if (src.OutgoingLaneIds != null)
                {
                    for (int k = 0; k < src.OutgoingLaneIds.Count; k++)
                    {
                        string lid = src.OutgoingLaneIds[k];
                        if (laneIds.Contains(lid)) filtered.OutgoingLaneIds.Add(lid);
                    }
                }

                if (src.TurnConnections != null)
                {
                    for (int k = 0; k < src.TurnConnections.Count; k++)
                    {
                        var tc = src.TurnConnections[k];
                        if (tc != null && laneIds.Contains(tc.FromLaneId) && laneIds.Contains(tc.ToLaneId))
                        {
                            filtered.TurnConnections.Add(tc);
                        }
                    }
                }

                stitched.Junctions.Add(filtered);
            }

            stitched.BuildIndexes();
            return stitched;
        }

        private void TryAddPort(ulong nodeId, long segmentId, ChunkCoord segmentOwner, List<BoundaryPort> ports)
        {
            if (nodeId == 0) return;
            if (_chunks.TryGetValue(segmentOwner, out var payload) &&
                payload.OwnedNetwork.JunctionMap.ContainsKey(nodeId))
            {
                return; // Internal junction owned by the same chunk
            }

            bool stitched = _junctionOwners.TryGetValue(nodeId, out ChunkCoord juncOwner);
            ports.Add(new BoundaryPort(nodeId, segmentId, segmentOwner, juncOwner, stitched));
        }
    }
}
