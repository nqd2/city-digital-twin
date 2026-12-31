using System;
using Project.WorldStreaming.Spatial;

namespace Project.WorldStreaming.Data
{
    public sealed class OfflineStoreManifest
    {
        public string format = OfflineChunkStore.ManifestFormat;
        public int schema_version = (int)OfflineChunkStore.SupportedSchemaVersion;
        public string snapshot_id = string.Empty;
        public string snapshot_status = OfflineChunkStore.VerifiedStatus;
        public string source_pbf_sha256 = string.Empty;
        public string attribution = "© OpenStreetMap contributors (ODbL)";
        public double origin_lat;
        public double origin_lon;
        public double scale_correction = 1.0;
        public float chunk_size_meters = WorldChunkGrid.DefaultChunkSizeMeters;
        public int min_chunk_x;
        public int max_chunk_x;
        public int min_chunk_z;
        public int max_chunk_z;
        public int indexed_chunk_count;
        public int element_count;
    }

    public sealed class OfflineChunkIndexEntry
    {
        public ChunkCoord Coord;
        public long PackOffset;
        public int TotalLength;
        public int TrafficLength;
        public int GeometryLength;
        public uint PayloadCrc32;
        public float MinX;
        public float MaxX;
        public float MinZ;
        public float MaxZ;
        public ChunkCoord[] OwnerDependencies = Array.Empty<ChunkCoord>();
    }

    public sealed class OfflineStoreBakeReport
    {
        public string OutputDirectory = string.Empty;
        public string SnapshotId = string.Empty;
        public float ChunkSizeMeters;
        public int MinChunkX;
        public int MaxChunkX;
        public int MinChunkZ;
        public int MaxChunkZ;
        public int IndexedChunkCount;
        public int ElementCount;
        public int TotalRoadSegments;
        public int TotalLanes;
        public int TotalJunctions;
        public int TotalBuildings;
        public int TotalLosslessFeatures;
        public long PackSizeBytes;
    }


    internal struct ElementLocatorRow : IComparable<ElementLocatorRow>
    {
        public byte Kind;
        public ulong OsmId;
        public int OwnerCx;
        public int OwnerCz;
        public float WorldX;
        public float WorldZ;

        public int CompareTo(ElementLocatorRow other)
        {
            int cmp = Kind.CompareTo(other.Kind);
            return cmp != 0 ? cmp : OsmId.CompareTo(other.OsmId);
        }
    }
}
