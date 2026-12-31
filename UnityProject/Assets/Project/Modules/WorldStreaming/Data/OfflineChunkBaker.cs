using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Project.Foundation.Spatial;
using Project.Import.Osm;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.WorldStreaming.Data
{
    /// <summary>
    /// Offline baking pipeline converting a projected OSM stream (OSMP v1) into an atomic
    /// chunk store (<c>chunks.pack</c>, <c>index.bin</c>, <c>elements.idx</c>, <c>manifest.json</c>).
    /// </summary>
    internal static class OfflineChunkBaker
    {
        public static OfflineStoreBakeReport BakeFromProjectedStream(
            Stream osmpStream,
            string outputDirectory,
            float chunkSizeMeters = WorldChunkGrid.DefaultChunkSizeMeters,
            RoadWidthCalibrationMode widthMode = RoadWidthCalibrationMode.VietnamUrbanRealistic)
        {
            if (osmpStream == null) throw new ArgumentNullException(nameof(osmpStream));
            ProjectedOsmDocument projDoc = ProjectedOsmBinarySource.ReadProjectedBinary(osmpStream);
            return BakeFromProjectedDocument(projDoc, outputDirectory, chunkSizeMeters, widthMode);
        }

        public static OfflineStoreBakeReport BakeFromProjectedDocument(
            ProjectedOsmDocument projDoc,
            string outputDirectory,
            float chunkSizeMeters = WorldChunkGrid.DefaultChunkSizeMeters,
            RoadWidthCalibrationMode widthMode = RoadWidthCalibrationMode.VietnamUrbanRealistic)
        {
            if (projDoc == null) throw new ArgumentNullException(nameof(projDoc));
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("Output directory is required.", nameof(outputDirectory));
            if (float.IsNaN(chunkSizeMeters) || chunkSizeMeters <= 1.0f)
                throw new ArgumentOutOfRangeException(nameof(chunkSizeMeters));

            ProjectedOsmHeader hdr = projDoc.Header ?? new ProjectedOsmHeader();

            var importService = new OsmImportService();
            var topoOptions = new RoadTopologyBuildOptions
            {
                WidthCalibrationMode = widthMode,
                RoadWidthScale = 1.0f
            };

            RoadNetworkData network = importService.ImportProjectedDocument(
                projDoc,
                topoOptions,
                out List<LosslessOsmFeatureRecord> losslessFeatures,
                out _);

            network.BuildIndexes();

            var origin = new CoordinateTransform(hdr.OriginLatitude, hdr.OriginLongitude, 0.0);
            var grid = new WorldChunkGrid(chunkSizeMeters, origin);

            // Partition features to single-owner chunks, compute cross-chunk dependencies/slices, and complete 1-ring boundary halos.
            ChunkPartitionResult partition = ChunkFeaturePartitioner.Partition(projDoc, network, losslessFeatures, grid);
            ChunkHaloDependencyBuilder.BuildBoundaryHalos(partition, network);
            partition.FinalizeEmptyBounds();

            // Filter non-empty buckets & sort deterministically by ChunkCoord.
            var sortedBucketCoords = new List<ChunkCoord>();
            foreach (var kv in partition.Buckets)
            {
                if (kv.Value.HasAnyData)
                {
                    sortedBucketCoords.Add(kv.Key);
                }
            }
            sortedBucketCoords.Sort();

            // Sort element locators strictly by (Kind, OsmId) for O(log N) disk binary search.
            var sortedElements = new List<ElementLocatorRow>(partition.ElementLocators.Values);
            sortedElements.Sort();

            // Write store files atomically via temporary staging files in outputDirectory.
            string fullOutDir = Path.GetFullPath(outputDirectory);
            long packSizeBytes = WriteStoreFilesAtomic(
                fullOutDir,
                hdr,
                chunkSizeMeters,
                grid,
                partition,
                sortedBucketCoords,
                sortedElements,
                out int indexedChunkCount);

            return new OfflineStoreBakeReport
            {
                OutputDirectory = fullOutDir,
                SnapshotId = hdr.SnapshotId,
                ChunkSizeMeters = chunkSizeMeters,
                MinChunkX = partition.MinChunkX,
                MaxChunkX = partition.MaxChunkX,
                MinChunkZ = partition.MinChunkZ,
                MaxChunkZ = partition.MaxChunkZ,
                IndexedChunkCount = indexedChunkCount,
                ElementCount = sortedElements.Count,
                TotalRoadSegments = network.Segments.Count,
                TotalLanes = network.Lanes.Count,
                TotalJunctions = network.Junctions.Count,
                TotalBuildings = network.Buildings.Count,
                TotalLosslessFeatures = losslessFeatures.Count,
                PackSizeBytes = packSizeBytes
            };
        }

        private static long WriteStoreFilesAtomic(
            string fullOutDir,
            ProjectedOsmHeader hdr,
            float chunkSizeMeters,
            WorldChunkGrid grid,
            ChunkPartitionResult partition,
            List<ChunkCoord> sortedBucketCoords,
            List<ElementLocatorRow> sortedElements,
            out int indexedChunkCount)
        {
            Directory.CreateDirectory(fullOutDir);
            string tmpSuffix = $".tmp.{Guid.NewGuid():N}";

            string tmpPack = Path.Combine(fullOutDir, OfflineChunkStore.PackFileName + tmpSuffix);
            string tmpIndex = Path.Combine(fullOutDir, OfflineChunkStore.IndexFileName + tmpSuffix);
            string tmpElements = Path.Combine(fullOutDir, OfflineChunkStore.ElementsFileName + tmpSuffix);
            string tmpManifest = Path.Combine(fullOutDir, OfflineChunkStore.ManifestFileName + tmpSuffix);

            var indexEntries = new List<OfflineChunkIndexEntry>(sortedBucketCoords.Count);
            long packSizeBytes;

            try
            {
                // Write chunks.pack
                using (var packFs = new FileStream(tmpPack, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                using (var packWriter = new BinaryWriter(packFs, Encoding.UTF8, leaveOpen: true))
                {
                    packWriter.Write(OfflineChunkBinaryCodec.PackMagic);
                    packWriter.Write(OfflineChunkStore.SupportedSchemaVersion);

                    using (var streamAMs = new MemoryStream(32768))
                    using (var streamBMs = new MemoryStream(65536))
                    using (var recordMs = new MemoryStream(98304))
                    {
                        for (int i = 0; i < sortedBucketCoords.Count; i++)
                        {
                            ChunkCoord coord = sortedBucketCoords[i];
                            MutableChunkBucket bucket = partition.Buckets[coord];
                            ChunkBounds2D bounds = grid.GetChunkBounds(coord);

                            streamAMs.SetLength(0);
                            using (var aw = new BinaryWriter(streamAMs, Encoding.UTF8, leaveOpen: true))
                            {
                                OfflineChunkBinaryCodec.WriteStreamA(aw, bucket.Owned, bucket.HaloSegments, bucket.HaloJunctions);
                                aw.Flush();
                            }

                            streamBMs.SetLength(0);
                            using (var bw = new BinaryWriter(streamBMs, Encoding.UTF8, leaveOpen: true))
                            {
                                OfflineChunkBinaryCodec.WriteStreamB(bw, bucket.Owned, bucket.RawFeatures);
                                bw.Flush();
                            }

                            int trafficLen = (int)streamAMs.Length;
                            int geomLen = (int)streamBMs.Length;
                            uint flags = (trafficLen > 0 ? 1u : 0u) | (geomLen > 0 ? 2u : 0u);

                            recordMs.SetLength(0);
                            using (var rw = new BinaryWriter(recordMs, Encoding.UTF8, leaveOpen: true))
                            {
                                rw.Write(OfflineChunkBinaryCodec.ChunkRecordMagic);
                                rw.Write(coord.X);
                                rw.Write(coord.Z);
                                rw.Write(flags);
                                streamAMs.Position = 0;
                                streamAMs.CopyTo(recordMs);
                                streamBMs.Position = 0;
                                streamBMs.CopyTo(recordMs);
                                rw.Flush();
                            }

                            byte[] recBuf = recordMs.GetBuffer();
                            int recLen = (int)recordMs.Length;
                            uint crc = OfflineChunkBinaryCodec.ComputeCrc32(recBuf, 0, recLen);

                            long offset = packFs.Position;
                            packFs.Write(recBuf, 0, recLen);

                            var deps = new ChunkCoord[bucket.OwnerDependencies.Count];
                            int dIdx = 0;
                            foreach (ChunkCoord dep in bucket.OwnerDependencies)
                            {
                                deps[dIdx++] = dep;
                            }
                            Array.Sort(deps);

                            indexEntries.Add(new OfflineChunkIndexEntry
                            {
                                Coord = coord,
                                PackOffset = offset,
                                TotalLength = recLen,
                                TrafficLength = trafficLen,
                                GeometryLength = geomLen,
                                PayloadCrc32 = crc,
                                MinX = bounds.MinX,
                                MaxX = bounds.MaxX,
                                MinZ = bounds.MinZ,
                                MaxZ = bounds.MaxZ,
                                OwnerDependencies = deps
                            });
                        }
                    }

                    packWriter.Flush();
                    packSizeBytes = packFs.Length;
                }

                // Write index.bin ("OCIX")
                OfflineChunkBinaryCodec.WriteIndexFile(tmpIndex, indexEntries);

                // Write elements.idx ("OCEL")
                OfflineChunkBinaryCodec.WriteElementsFile(tmpElements, sortedElements);

                // Write manifest.json
                var manifest = new OfflineStoreManifest
                {
                    format = OfflineChunkStore.ManifestFormat,
                    schema_version = (int)OfflineChunkStore.SupportedSchemaVersion,
                    snapshot_id = hdr.SnapshotId,
                    snapshot_status = OfflineChunkStore.VerifiedStatus,
                    source_pbf_sha256 = hdr.SourcePbfSha256 ?? string.Empty,
                    attribution = !string.IsNullOrEmpty(hdr.Attribution)
                        ? hdr.Attribution
                        : "© OpenStreetMap contributors (ODbL)",
                    origin_lat = hdr.OriginLatitude,
                    origin_lon = hdr.OriginLongitude,
                    scale_correction = hdr.ScaleCorrection,
                    chunk_size_meters = chunkSizeMeters,
                    min_chunk_x = partition.MinChunkX,
                    max_chunk_x = partition.MaxChunkX,
                    min_chunk_z = partition.MinChunkZ,
                    max_chunk_z = partition.MaxChunkZ,
                    indexed_chunk_count = indexEntries.Count,
                    element_count = sortedElements.Count
                };

                string manifestJson = JsonUtility.ToJson(manifest, prettyPrint: true);
                File.WriteAllText(tmpManifest, manifestJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                // Atomic commit order: pack -> index -> elements -> manifest last
                OfflineChunkBinaryCodec.AtomicReplaceFile(tmpPack, Path.Combine(fullOutDir, OfflineChunkStore.PackFileName));
                OfflineChunkBinaryCodec.AtomicReplaceFile(tmpIndex, Path.Combine(fullOutDir, OfflineChunkStore.IndexFileName));
                OfflineChunkBinaryCodec.AtomicReplaceFile(tmpElements, Path.Combine(fullOutDir, OfflineChunkStore.ElementsFileName));
                OfflineChunkBinaryCodec.AtomicReplaceFile(tmpManifest, Path.Combine(fullOutDir, OfflineChunkStore.ManifestFileName));
            }
            catch
            {
                OfflineChunkBinaryCodec.TryDeleteFile(tmpPack);
                OfflineChunkBinaryCodec.TryDeleteFile(tmpIndex);
                OfflineChunkBinaryCodec.TryDeleteFile(tmpElements);
                OfflineChunkBinaryCodec.TryDeleteFile(tmpManifest);
                throw;
            }

            indexedChunkCount = indexEntries.Count;
            return packSizeBytes;
        }
    }
}
