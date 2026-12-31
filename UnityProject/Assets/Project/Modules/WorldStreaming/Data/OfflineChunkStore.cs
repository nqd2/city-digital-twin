using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Project.Foundation.Spatial;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.WorldStreaming.Data
{
    /// <summary>
    /// Citywide read-only offline disk <see cref="IChunkDataSource"/> backed by <c>manifest.json</c>,
    /// <c>index.bin</c> (<c>"OCIX"</c>), <c>elements.idx</c> (<c>"OCEL"</c>), and <c>chunks.pack</c> (<c>"OCPK"</c>).
    /// Never performs HTTP or Overpass requests; verifies schema version, verified snapshot status,
    /// index table CRC-32, and per-chunk payload CRC-32.
    /// </summary>
    public sealed class OfflineChunkStore : IChunkDataSource, IDisposable
    {
        public const string ManifestFormat = "offline_chunk_store_v1";
        public const uint SupportedSchemaVersion = 1u;
        public const string VerifiedStatus = "verified";

        public const string ManifestFileName = "manifest.json";
        public const string IndexFileName = "index.bin";
        public const string ElementsFileName = "elements.idx";
        public const string PackFileName = "chunks.pack";




        private readonly string _storeDirectory;
        private readonly string _packPath;
        private readonly string _elementsPath;
        private readonly OfflineStoreManifest _manifest;
        private readonly Dictionary<ChunkCoord, OfflineChunkIndexEntry> _indexEntries;
        private readonly List<ChunkCoord> _indexedChunks;
        private readonly uint _elementRecordCount;
        private readonly SemaphoreSlim _ioGate;
        private readonly int _maxConcurrentReads;
        private readonly Dictionary<ChunkCoord, ChunkPayload> _visualSources = new Dictionary<ChunkCoord, ChunkPayload>();
        private readonly Queue<ChunkCoord> _visualOrder = new Queue<ChunkCoord>();
        private int _visualSourceBytes;
        private bool _disposed;

        public WorldChunkGrid Grid { get; }
        public OfflineStoreManifest Manifest => _manifest;
        public string StoreDirectory => _storeDirectory;
        public int IndexedChunkCount => _indexEntries.Count;
        public int ElementCount => (int)_elementRecordCount;
        public int MaxConcurrentReads => _maxConcurrentReads;
        public IReadOnlyList<ChunkCoord> IndexedChunks => _indexedChunks;

        public OfflineChunkStore(string storeDirectory, int maxConcurrentReads = 4)
        {
            if (string.IsNullOrWhiteSpace(storeDirectory))
            {
                throw new ArgumentException("Store directory path is required.", nameof(storeDirectory));
            }

            _storeDirectory = Path.GetFullPath(storeDirectory);
            if (!Directory.Exists(_storeDirectory))
            {
                throw new DirectoryNotFoundException($"Offline chunk store directory not found: {_storeDirectory}");
            }

            _maxConcurrentReads = Math.Max(1, maxConcurrentReads);
            _ioGate = new SemaphoreSlim(_maxConcurrentReads, _maxConcurrentReads);

            string manifestPath = Path.Combine(_storeDirectory, ManifestFileName);
            string indexPath = Path.Combine(_storeDirectory, IndexFileName);
            _elementsPath = Path.Combine(_storeDirectory, ElementsFileName);
            _packPath = Path.Combine(_storeDirectory, PackFileName);

            if (!File.Exists(manifestPath)) throw new FileNotFoundException("Missing offline store manifest.json.", manifestPath);
            if (!File.Exists(indexPath)) throw new FileNotFoundException("Missing offline store index.bin.", indexPath);
            if (!File.Exists(_elementsPath)) throw new FileNotFoundException("Missing offline store elements.idx.", _elementsPath);
            if (!File.Exists(_packPath)) throw new FileNotFoundException("Missing offline store chunks.pack.", _packPath);

            _manifest = OfflineChunkBinaryCodec.LoadAndValidateManifest(manifestPath);

            var origin = new CoordinateTransform(_manifest.origin_lat, _manifest.origin_lon, 0.0);
            Grid = new WorldChunkGrid(_manifest.chunk_size_meters, origin);

            long packFileLength = OfflineChunkBinaryCodec.VerifyPackHeader(_packPath);
            _indexEntries = OfflineChunkBinaryCodec.LoadAndValidateIndex(indexPath, _manifest.indexed_chunk_count, packFileLength);
            _elementRecordCount = OfflineChunkBinaryCodec.VerifyElementsHeader(_elementsPath, _manifest.element_count);

            _indexedChunks = new List<ChunkCoord>(_indexEntries.Keys);
            _indexedChunks.Sort();
        }

        public bool CanProvideChunk(ChunkCoord coord)
        {
            return coord.X >= _manifest.min_chunk_x &&
                   coord.X <= _manifest.max_chunk_x &&
                   coord.Z >= _manifest.min_chunk_z &&
                   coord.Z <= _manifest.max_chunk_z;
        }

        /// <summary>
        /// Returns true if <paramref name="coord"/> has non-empty serialized data in <c>chunks.pack</c>.
        /// Roadless chunks inside dataset bounds return false here while <see cref="CanProvideChunk"/> returns true.
        /// </summary>
        public bool HasIndexedPayload(ChunkCoord coord)
        {
            return _indexEntries.ContainsKey(coord);
        }

        public bool TryGetIndexEntry(ChunkCoord coord, out OfflineChunkIndexEntry entry)
        {
            return _indexEntries.TryGetValue(coord, out entry);
        }

        public Task<ChunkPayload> LoadChunkAsync(ChunkCoord coord, CancellationToken cancellationToken = default)
        {
            return LoadInternalAsync(coord, trafficOnly: false, cancellationToken);
        }

        /// <summary>Full owned payload plus a worker-built spatial view for visual planning only.</summary>
        public Task<ChunkPayload> LoadVisualChunkAsync(ChunkCoord coord, CancellationToken cancellationToken = default)
        {
            return LoadInternalAsync(coord, trafficOnly: false, cancellationToken, visual: true);
        }

        public Task<ChunkPayload> LoadTrafficSliceAsync(ChunkCoord coord, CancellationToken cancellationToken = default)
        {
            return LoadInternalAsync(coord, trafficOnly: true, cancellationToken);
        }

        /// <summary>
        /// Performs an O(log N) 25-byte fixed-record binary search directly on <c>elements.idx</c>
        /// without loading the citywide element directory into RAM.
        /// </summary>
        public bool TryLocateElement(OsmElementKind kind, ulong osmId, out ChunkCoord ownerChunk, out Vector3 worldPos)
        {
            ThrowIfDisposed();
            ownerChunk = default;
            worldPos = Vector3.zero;

            if (kind == OsmElementKind.None || _elementRecordCount == 0)
            {
                return false;
            }

            byte targetKind = (byte)kind;
            byte[] recordBuf = new byte[OfflineChunkBinaryCodec.ElementRecordBytes];

            using (var fs = new FileStream(_elementsPath, FileMode.Open, FileAccess.Read, FileShare.Read, 256, FileOptions.RandomAccess))
            {
                long lo = 0;
                long hi = (long)_elementRecordCount - 1L;

                while (lo <= hi)
                {
                    long mid = lo + ((hi - lo) >> 1);
                    long offset = OfflineChunkBinaryCodec.ElementIndexHeaderBytes + mid * OfflineChunkBinaryCodec.ElementRecordBytes;
                    fs.Seek(offset, SeekOrigin.Begin);
                    OfflineChunkBinaryCodec.ReadExact(fs, recordBuf, 0, OfflineChunkBinaryCodec.ElementRecordBytes);

                    byte recKind = recordBuf[0];
                    ulong recId = BitConverter.ToUInt64(recordBuf, 1);

                    int cmp = recKind.CompareTo(targetKind);
                    if (cmp == 0) cmp = recId.CompareTo(osmId);

                    if (cmp == 0)
                    {
                        int cx = BitConverter.ToInt32(recordBuf, 9);
                        int cz = BitConverter.ToInt32(recordBuf, 13);
                        float wx = BitConverter.ToSingle(recordBuf, 17);
                        float wz = BitConverter.ToSingle(recordBuf, 21);
                        ownerChunk = new ChunkCoord(cx, cz);
                        worldPos = new Vector3(wx, 0f, wz);
                        return true;
                    }

                    if (cmp < 0) lo = mid + 1L;
                    else hi = mid - 1L;
                }
            }

            return false;
        }

        /// <summary>
        /// Verifies the CRC-32 and <c>"CHNK"</c> record framing of every indexed chunk in <c>chunks.pack</c>.
        /// Throws <see cref="InvalidDataException"/> on any corruption.
        /// </summary>
        public int VerifyAllChunkChecksums()
        {
            ThrowIfDisposed();

            var entries = new List<OfflineChunkIndexEntry>(_indexEntries.Values);
            entries.Sort((a, b) => a.PackOffset.CompareTo(b.PackOffset));

            using (var fs = new FileStream(_packPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    OfflineChunkIndexEntry entry = entries[i];
                    byte[] buffer = new byte[entry.TotalLength];
                    fs.Seek(entry.PackOffset, SeekOrigin.Begin);
                    OfflineChunkBinaryCodec.ReadExact(fs, buffer, 0, entry.TotalLength);
                    ValidateChunkRecordBuffer(entry, buffer);
                }
            }

            return entries.Count;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_visualSources)
            {
                _visualSources.Clear();
                _visualOrder.Clear();
                _visualSourceBytes = 0;
            }
            _ioGate.Dispose();
        }

        private async Task<ChunkPayload> LoadInternalAsync(
            ChunkCoord coord,
            bool trafficOnly,
            CancellationToken ct,
            bool visual = false)
        {
            ThrowIfDisposed();
            ct.ThrowIfCancellationRequested();

            if (!CanProvideChunk(coord) || !_indexEntries.TryGetValue(coord, out OfflineChunkIndexEntry entry))
            {
                return CreateEmptyPayload(coord);
            }

            await _ioGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ThrowIfDisposed();
                ct.ThrowIfCancellationRequested();

                return await Task.Run(() => visual
                    ? ReadVisualChunk(entry, ct)
                    : ReadAndDeserializeChunk(entry, trafficOnly, ct), ct).ConfigureAwait(false);
            }
            finally
            {
                if (!_disposed)
                {
                    try { _ioGate.Release(); }
                    catch (ObjectDisposedException) { }
                }
            }
        }

        private ChunkPayload ReadVisualChunk(OfflineChunkIndexEntry entry, CancellationToken ct)
        {
            // All reads run under the existing I/O permit; never re-enter the gate for neighbours.
            var source = ReadVisualSource(entry, ct);
            var context = new ChunkVisualContext(source, Grid, BuildChunkMetadata());
            foreach (var coord in context.CollectSources(Grid, _indexEntries))
            {
                ct.ThrowIfCancellationRequested();
                if (coord != entry.Coord && _indexEntries.TryGetValue(coord, out var neighbour))
                    context.Include(ReadVisualSource(neighbour, ct).OwnedNetwork);
            }
            ct.ThrowIfCancellationRequested();
            return context.Finish(source);
        }

        private ChunkPayload ReadVisualSource(OfflineChunkIndexEntry entry, CancellationToken ct)
        {
            // Cache only verified, unaugmented payloads so overlapping requests cannot accumulate halos.
            // Bound both count and serialized weight; never hold the lock during I/O or decoding.
            const int maxEntries = 48;
            const int maxBytes = 8 * 1024 * 1024;
            lock (_visualSources)
            {
                if (_visualSources.TryGetValue(entry.Coord, out var cached)) return cached;
            }
            var source = ReadAndDeserializeChunk(entry, false, ct);
            ct.ThrowIfCancellationRequested();
            if (entry.TotalLength > maxBytes) return source;
            lock (_visualSources)
            {
                ThrowIfDisposed();
                if (_visualSources.TryGetValue(entry.Coord, out var cached)) return cached;
                while (_visualOrder.Count >= maxEntries || _visualSourceBytes + entry.TotalLength > maxBytes)
                {
                    var oldest = _visualOrder.Dequeue();
                    _visualSources.Remove(oldest);
                    _visualSourceBytes -= _indexEntries[oldest].TotalLength;
                }
                _visualOrder.Enqueue(entry.Coord);
                _visualSources.Add(entry.Coord, source);
                _visualSourceBytes += entry.TotalLength;
            }
            return source;
        }

        private ChunkPayload ReadAndDeserializeChunk(
            OfflineChunkIndexEntry entry,
            bool trafficOnly,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            int bytesToRead = entry.TotalLength;
            byte[] buffer = new byte[bytesToRead];

            using (var fs = new FileStream(_packPath, FileMode.Open, FileAccess.Read, FileShare.Read, 32768, FileOptions.Asynchronous | FileOptions.RandomAccess))
            {
                if (entry.PackOffset < 0 || entry.PackOffset + bytesToRead > fs.Length)
                {
                    throw new InvalidDataException(
                        $"Truncated chunks.pack while reading chunk {entry.Coord} at offset {entry.PackOffset} (+{bytesToRead} > {fs.Length}).");
                }

                fs.Seek(entry.PackOffset, SeekOrigin.Begin);
                OfflineChunkBinaryCodec.ReadExact(fs, buffer, 0, bytesToRead);
            }

            ct.ThrowIfCancellationRequested();
            ValidateChunkRecordBuffer(entry, buffer);

            var owned = new RoadNetworkData
            {
                Metadata = BuildChunkMetadata()
            };

            List<CanonicalRoadSegment> haloSegments;
            List<CanonicalJunction> haloJunctions;
            List<LosslessOsmFeatureRecord> rawFeatures;

            using (var ms = new MemoryStream(buffer, OfflineChunkBinaryCodec.ChunkRecordHeaderBytes, entry.TotalLength - OfflineChunkBinaryCodec.ChunkRecordHeaderBytes, writable: false))
            using (var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true))
            {
                long streamAStart = ms.Position;
                OfflineChunkBinaryCodec.ReadStreamA(reader, owned, out haloSegments, out haloJunctions);
                long streamARead = ms.Position - streamAStart;
                if (streamARead != entry.TrafficLength)
                {
                    throw new InvalidDataException(
                        $"Chunk {entry.Coord} Stream A byte count mismatch: read {streamARead}, expected {entry.TrafficLength}.");
                }

                if (trafficOnly || entry.GeometryLength == 0)
                {
                    rawFeatures = new List<LosslessOsmFeatureRecord>(0);
                }
                else
                {
                    ct.ThrowIfCancellationRequested();
                    long streamBStart = ms.Position;
                    OfflineChunkBinaryCodec.ReadStreamB(reader, owned, out rawFeatures);
                    long streamBRead = ms.Position - streamBStart;
                    if (streamBRead != entry.GeometryLength)
                    {
                        throw new InvalidDataException(
                            $"Chunk {entry.Coord} Stream B byte count mismatch: read {streamBRead}, expected {entry.GeometryLength}.");
                    }
                }
            }

            owned.BuildIndexes();
            var bounds = new ChunkBounds2D(entry.MinX, entry.MaxX, entry.MinZ, entry.MaxZ);
            return new ChunkPayload(
                entry.Coord,
                bounds,
                owned,
                haloSegments,
                haloJunctions,
                rawFeatures,
                entry.OwnerDependencies);
        }

        private static void ValidateChunkRecordBuffer(OfflineChunkIndexEntry entry, byte[] buffer)
        {
            if (buffer.Length < OfflineChunkBinaryCodec.ChunkRecordHeaderBytes ||
                entry.TrafficLength < 0 ||
                entry.GeometryLength < 0 ||
                OfflineChunkBinaryCodec.ChunkRecordHeaderBytes + entry.TrafficLength + entry.GeometryLength != entry.TotalLength)
            {
                throw new InvalidDataException($"Corrupt chunk length framing for {entry.Coord} in offline index.");
            }

            uint actualCrc = ComputeCrc32(buffer, 0, buffer.Length);
            if (actualCrc != entry.PayloadCrc32)
            {
                throw new InvalidDataException(
                    $"CRC-32 mismatch in chunks.pack for chunk {entry.Coord}: expected 0x{entry.PayloadCrc32:X8}, got 0x{actualCrc:X8}.");
            }

            for (int i = 0; i < 4; i++)
            {
                if (buffer[i] != OfflineChunkBinaryCodec.ChunkRecordMagic[i])
                {
                    throw new InvalidDataException($"Invalid CHNK record header magic at offset {entry.PackOffset} for {entry.Coord}.");
                }
            }

            int recCx = BitConverter.ToInt32(buffer, 4);
            int recCz = BitConverter.ToInt32(buffer, 8);
            if (recCx != entry.Coord.X || recCz != entry.Coord.Z)
            {
                throw new InvalidDataException(
                    $"Chunk coordinate mismatch at offset {entry.PackOffset}: expected {entry.Coord}, got ({recCx}, {recCz}).");
            }
        }

        private ChunkPayload CreateEmptyPayload(ChunkCoord coord)
        {
            var net = new RoadNetworkData { Metadata = BuildChunkMetadata() };
            return new ChunkPayload(coord, Grid.GetChunkBounds(coord), net);
        }

        private MapMetadata BuildChunkMetadata()
        {
            return new MapMetadata
            {
                SourceHash = _manifest.source_pbf_sha256 ?? string.Empty,
                SourceContentHash = _manifest.source_pbf_sha256 ?? string.Empty,
                DatasetVersion = _manifest.snapshot_id ?? string.Empty,
                OriginLatitude = _manifest.origin_lat,
                OriginLongitude = _manifest.origin_lon,
                OriginElevation = 0.0,
                ScaleCorrection = (float)_manifest.scale_correction,
                AttributionNotice = _manifest.attribution ?? "© OpenStreetMap contributors (ODbL)"
            };
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(OfflineChunkStore));
        }


        public static OfflineStoreBakeReport BakeFromProjectedStream(
            Stream osmpStream,
            string outputDirectory,
            float chunkSizeMeters = WorldChunkGrid.DefaultChunkSizeMeters,
            RoadWidthCalibrationMode widthMode = RoadWidthCalibrationMode.VietnamUrbanRealistic) =>
            OfflineChunkBaker.BakeFromProjectedStream(osmpStream, outputDirectory, chunkSizeMeters, widthMode);

        public static OfflineStoreBakeReport BakeFromProjectedDocument(
            ProjectedOsmDocument projDoc,
            string outputDirectory,
            float chunkSizeMeters = WorldChunkGrid.DefaultChunkSizeMeters,
            RoadWidthCalibrationMode widthMode = RoadWidthCalibrationMode.VietnamUrbanRealistic) =>
            OfflineChunkBaker.BakeFromProjectedDocument(projDoc, outputDirectory, chunkSizeMeters, widthMode);

        public static uint ComputeCrc32(byte[] data, int offset, int length) =>
            OfflineChunkBinaryCodec.ComputeCrc32(data, offset, length);
    }
}
