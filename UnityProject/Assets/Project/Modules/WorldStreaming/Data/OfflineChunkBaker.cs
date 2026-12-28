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
        private sealed class MutableChunkBucket
        {
            public readonly ChunkCoord Coord;
            public readonly RoadNetworkData Owned;
            public readonly List<CanonicalRoadSegment> HaloSegments = new List<CanonicalRoadSegment>();
            public readonly HashSet<long> HaloSegmentIds = new HashSet<long>();
            public readonly List<CanonicalJunction> HaloJunctions = new List<CanonicalJunction>();
            public readonly HashSet<ulong> HaloJunctionIds = new HashSet<ulong>();
            public readonly List<LosslessOsmFeatureRecord> RawFeatures = new List<LosslessOsmFeatureRecord>();
            public readonly HashSet<ChunkCoord> OwnerDependencies = new HashSet<ChunkCoord>();

            public MutableChunkBucket(ChunkCoord coord, MapMetadata templateMeta)
            {
                Coord = coord;
                Owned = new RoadNetworkData
                {
                    Metadata = new MapMetadata
                    {
                        SourceHash = templateMeta.SourceHash,
                        SourceContentHash = templateMeta.SourceContentHash,
                        DatasetVersion = templateMeta.DatasetVersion,
                        OriginLatitude = templateMeta.OriginLatitude,
                        OriginLongitude = templateMeta.OriginLongitude,
                        ScaleCorrection = templateMeta.ScaleCorrection,
                        AttributionNotice = templateMeta.AttributionNotice
                    }
                };
            }

            public bool HasAnyData =>
                Owned.Segments.Count > 0 ||
                Owned.Lanes.Count > 0 ||
                Owned.Junctions.Count > 0 ||
                Owned.Restrictions.Count > 0 ||
                Owned.Buildings.Count > 0 ||
                Owned.WaterBodies.Count > 0 ||
                Owned.LandAreas.Count > 0 ||
                Owned.Trees.Count > 0 ||
                HaloSegments.Count > 0 ||
                HaloJunctions.Count > 0 ||
                RawFeatures.Count > 0 ||
                OwnerDependencies.Count > 0;
        }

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

            var buckets = new Dictionary<ChunkCoord, MutableChunkBucket>();
            MutableChunkBucket GetBucket(ChunkCoord c)
            {
                if (!buckets.TryGetValue(c, out MutableChunkBucket b))
                {
                    b = new MutableChunkBucket(c, network.Metadata);
                    buckets[c] = b;
                }
                return b;
            }

            bool hasChunkBounds = false;
            int minCx = 0, maxCx = 0, minCz = 0, maxCz = 0;
            void ExpandBounds(ChunkCoord c)
            {
                if (!hasChunkBounds)
                {
                    minCx = maxCx = c.X;
                    minCz = maxCz = c.Z;
                    hasChunkBounds = true;
                }
                else
                {
                    if (c.X < minCx) minCx = c.X;
                    if (c.X > maxCx) maxCx = c.X;
                    if (c.Z < minCz) minCz = c.Z;
                    if (c.Z > maxCz) maxCz = c.Z;
                }
            }

            // Expand dataset grid bounds over all in-scope nodes so roadless chunks inside municipal limits are covered.
            for (int i = 0; i < projDoc.Nodes.Length; i++)
            {
                ProjectedOsmNode n = projDoc.Nodes[i];
                if (!n.InScope) continue;
                ExpandBounds(grid.WorldToChunkXZ(n.LocalX, n.LocalZ));
            }

            var elementLocators = new Dictionary<(byte kind, ulong id), ElementLocatorRow>(
                projDoc.Nodes.Length / 4 + projDoc.Ways.Length + projDoc.Relations.Length + 16);

            void RecordLocator(OsmElementKind kind, ulong id, ChunkCoord owner, Vector3 pos, bool overwrite)
            {
                if (kind == OsmElementKind.None || id == 0UL) return;
                var key = ((byte)kind, id);
                if (!overwrite && elementLocators.ContainsKey(key)) return;
                elementLocators[key] = new ElementLocatorRow
                {
                    Kind = (byte)kind,
                    OsmId = id,
                    OwnerCx = owner.X,
                    OwnerCz = owner.Z,
                    WorldX = pos.x,
                    WorldZ = pos.z
                };
            }

            // Seed locators for all in-scope nodes
            for (int i = 0; i < projDoc.Nodes.Length; i++)
            {
                ProjectedOsmNode n = projDoc.Nodes[i];
                if (!n.InScope) continue;
                var pos = new Vector3(n.LocalX, 0f, n.LocalZ);
                RecordLocator(OsmElementKind.Node, n.Id, grid.WorldToChunk(pos), pos, overwrite: false);
            }

            var segmentOwner = new Dictionary<long, ChunkCoord>(network.Segments.Count);
            var junctionOwner = new Dictionary<ulong, ChunkCoord>(network.Junctions.Count);
            var intersectedScratch = new HashSet<ChunkCoord>();

            // 1. Partition road segments (strictly single owner per SegmentId) & compute multi-chunk OwnerDependencies + intersecting halos.
            var seenSegIds = new HashSet<long>();
            for (int i = 0; i < network.Segments.Count; i++)
            {
                CanonicalRoadSegment seg = network.Segments[i];
                if (seg == null || !seenSegIds.Add(seg.SegmentId)) continue;

                Vector3 anchor = ChunkFeatureOwnerRule.GetAnchorPoint(seg);
                ChunkCoord owner = grid.WorldToChunk(anchor);
                ExpandBounds(owner);
                segmentOwner[seg.SegmentId] = owner;
                GetBucket(owner).Owned.Segments.Add(seg);

                if (seg.SubSegmentIndex == 0 && seg.OsmWayId != 0UL)
                {
                    RecordLocator(OsmElementKind.Way, seg.OsmWayId, owner, anchor, overwrite: true);
                }

                CollectIntersectedChunksForPolyline(seg.Polyline, grid, intersectedScratch);
                foreach (ChunkCoord crossed in intersectedScratch)
                {
                    ExpandBounds(crossed);
                    if (crossed == owner) continue;

                    MutableChunkBucket crossedBucket = GetBucket(crossed);
                    crossedBucket.OwnerDependencies.Add(owner);
                    if (crossedBucket.HaloSegmentIds.Add(seg.SegmentId))
                    {
                        crossedBucket.HaloSegments.Add(seg);
                    }
                }
            }

            // 2. Lanes follow parent segment owner atomically.
            var seenLaneIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < network.Lanes.Count; i++)
            {
                CanonicalLane lane = network.Lanes[i];
                if (lane == null || string.IsNullOrEmpty(lane.LaneId) || !seenLaneIds.Add(lane.LaneId)) continue;

                ChunkCoord owner = segmentOwner.TryGetValue(lane.ParentSegmentId, out ChunkCoord sc)
                    ? sc
                    : (lane.Centerline != null && lane.Centerline.Length > 0
                        ? grid.WorldToChunk(lane.Centerline[lane.Centerline.Length / 2])
                        : new ChunkCoord(0, 0));
                ExpandBounds(owner);
                GetBucket(owner).Owned.Lanes.Add(lane);
            }

            // 3. Junctions (single owner by position).
            var seenJuncIds = new HashSet<ulong>();
            for (int i = 0; i < network.Junctions.Count; i++)
            {
                CanonicalJunction junc = network.Junctions[i];
                if (junc == null || !seenJuncIds.Add(junc.JunctionId)) continue;

                ChunkCoord owner = ChunkFeatureOwnerRule.GetOwnerChunk(grid, junc);
                ExpandBounds(owner);
                junctionOwner[junc.JunctionId] = owner;
                GetBucket(owner).Owned.Junctions.Add(junc);

                if (junc.OsmNodeId != 0UL)
                {
                    RecordLocator(OsmElementKind.Node, junc.OsmNodeId, owner, junc.Position, overwrite: true);
                }
            }

            // 4. Turn restrictions follow their via-junction owner.
            for (int i = 0; i < network.Restrictions.Count; i++)
            {
                TurnRestriction r = network.Restrictions[i];
                if (r == null) continue;

                ChunkCoord owner = junctionOwner.TryGetValue(r.ViaNodeId, out ChunkCoord jc)
                    ? jc
                    : new ChunkCoord(0, 0);
                ExpandBounds(owner);
                GetBucket(owner).Owned.Restrictions.Add(r);

                if (r.RelationId != 0UL)
                {
                    Vector3 pos = network.TryGetJunction(r.ViaNodeId, out CanonicalJunction vj) && vj != null
                        ? vj.Position
                        : grid.GetChunkCenter(owner);
                    RecordLocator(OsmElementKind.Relation, r.RelationId, owner, pos, overwrite: true);
                }
            }

            // 5. Buildings, WaterBodies, LandAreas, Trees (strictly single owner).
            var seenBuildings = new HashSet<ulong>();
            for (int i = 0; i < network.Buildings.Count; i++)
            {
                CanonicalBuilding b = network.Buildings[i];
                if (b == null) continue;
                if (b.OsmWayId != 0UL && !seenBuildings.Add(b.OsmWayId)) continue;

                Vector3 anchor = ChunkFeatureOwnerRule.GetAnchorPoint(b);
                ChunkCoord owner = grid.WorldToChunk(anchor);
                ExpandBounds(owner);
                GetBucket(owner).Owned.Buildings.Add(b);

                if (b.OsmWayId != 0UL && (b.OsmWayId & (1UL << 62)) == 0UL)
                {
                    RecordLocator(OsmElementKind.Way, b.OsmWayId, owner, anchor, overwrite: false);
                }
            }

            var seenWater = new HashSet<ulong>();
            for (int i = 0; i < network.WaterBodies.Count; i++)
            {
                CanonicalWaterBody w = network.WaterBodies[i];
                if (w == null) continue;
                if (w.OsmId != 0UL && !seenWater.Add(w.OsmId)) continue;

                Vector3 anchor = ChunkFeatureOwnerRule.GetAnchorPoint(w);
                ChunkCoord owner = grid.WorldToChunk(anchor);
                ExpandBounds(owner);
                GetBucket(owner).Owned.WaterBodies.Add(w);
            }

            var seenLand = new HashSet<ulong>();
            for (int i = 0; i < network.LandAreas.Count; i++)
            {
                CanonicalLandArea l = network.LandAreas[i];
                if (l == null) continue;
                if (l.OsmId != 0UL && !seenLand.Add(l.OsmId)) continue;

                Vector3 anchor = ChunkFeatureOwnerRule.GetAnchorPoint(l);
                ChunkCoord owner = grid.WorldToChunk(anchor);
                ExpandBounds(owner);
                GetBucket(owner).Owned.LandAreas.Add(l);
            }

            var seenTrees = new HashSet<ulong>();
            for (int i = 0; i < network.Trees.Count; i++)
            {
                CanonicalTree t = network.Trees[i];
                if (t == null) continue;
                if (t.OsmNodeId != 0UL && !seenTrees.Add(t.OsmNodeId)) continue;

                ChunkCoord owner = ChunkFeatureOwnerRule.GetOwnerChunk(grid, t);
                ExpandBounds(owner);
                GetBucket(owner).Owned.Trees.Add(t);
            }

            // 6. Lossless feature records: primary single-owner record (PartIndex = 0) + clipped PartIndex >= 1 slices for multi-chunk non-road lines.
            var roadWayIds = new HashSet<ulong>();
            for (int i = 0; i < network.Segments.Count; i++)
            {
                if (network.Segments[i] != null && network.Segments[i].OsmWayId != 0UL)
                {
                    roadWayIds.Add(network.Segments[i].OsmWayId);
                }
            }

            for (int i = 0; i < losslessFeatures.Count; i++)
            {
                LosslessOsmFeatureRecord rec = losslessFeatures[i];
                if (rec == null) continue;

                Vector3 anchor = ComputeLosslessAnchor(rec);
                ChunkCoord owner = grid.WorldToChunk(anchor);
                ExpandBounds(owner);

                rec.PartIndex = 0;
                GetBucket(owner).RawFeatures.Add(rec);
                RecordLocator(rec.Kind, rec.OsmId, owner, anchor, overwrite: rec.Kind != OsmElementKind.Way || !roadWayIds.Contains(rec.OsmId));

                // For non-road multi-chunk linear features (railways, power lines, waterways, barriers), emit clipped visual slices (PartIndex >= 1)
                // and record OwnerDependencies so every crossed chunk knows the canonical owner.
                if (rec.GeometryKind == LosslessGeometryKind.Line &&
                    rec.Rings != null && rec.Rings.Length > 0 && rec.Rings[0] != null && rec.Rings[0].Length >= 2)
                {
                    CollectIntersectedChunksForPolyline(rec.Rings[0], grid, intersectedScratch);
                    if (intersectedScratch.Count > 1)
                    {
                        var sortedCrossed = new List<ChunkCoord>(intersectedScratch);
                        sortedCrossed.Sort();

                        ushort nextPart = 1;
                        bool isRoadWay = rec.Kind == OsmElementKind.Way && roadWayIds.Contains(rec.OsmId);

                        for (int c = 0; c < sortedCrossed.Count; c++)
                        {
                            ChunkCoord crossed = sortedCrossed[c];
                            ExpandBounds(crossed);
                            if (crossed == owner) continue;

                            MutableChunkBucket crossedBucket = GetBucket(crossed);
                            crossedBucket.OwnerDependencies.Add(owner);

                            if (!isRoadWay && nextPart < ushort.MaxValue)
                            {
                                List<Vector3[]> clippedRuns = ClipPolylineToChunkBounds(rec.Rings[0], grid.GetChunkBounds(crossed));
                                for (int r = 0; r < clippedRuns.Count && nextPart < ushort.MaxValue; r++)
                                {
                                    crossedBucket.RawFeatures.Add(new LosslessOsmFeatureRecord
                                    {
                                        Kind = rec.Kind,
                                        OsmId = rec.OsmId,
                                        Version = rec.Version,
                                        IsInScope = rec.IsInScope,
                                        GeometryKind = LosslessGeometryKind.Line,
                                        Layer = rec.Layer,
                                        PartIndex = nextPart++,
                                        ParentKind = rec.ParentKind,
                                        ParentOsmId = rec.ParentOsmId,
                                        Tags = rec.Tags,
                                        Rings = new[] { clippedRuns[r] },
                                        RingRoles = new byte[] { 0 },
                                        NodeRefs = Array.Empty<ulong>(),
                                        RelationMembers = Array.Empty<LosslessOsmMember>()
                                    });
                                }
                            }
                        }
                    }
                }
            }

            // 7. Complete 1-ring boundary halos (endpoint junctions of owned + intersecting halo segments, plus neighbor segments).
            foreach (var kv in buckets)
            {
                MutableChunkBucket bucket = kv.Value;
                bucket.Owned.BuildIndexes();

                for (int i = 0; i < bucket.Owned.Segments.Count; i++)
                {
                    CanonicalRoadSegment seg = bucket.Owned.Segments[i];
                    CollectBoundaryHaloForNode(seg.StartNodeId, bucket, network);
                    CollectBoundaryHaloForNode(seg.EndNodeId, bucket, network);
                }

                // Also ensure endpoint junctions of intersecting multi-chunk halo segments are included so stitching/tapers stay closed.
                int initialHaloSegCount = bucket.HaloSegments.Count;
                for (int i = 0; i < initialHaloSegCount; i++)
                {
                    CanonicalRoadSegment hSeg = bucket.HaloSegments[i];
                    AddHaloJunctionOnly(hSeg.StartNodeId, bucket, network);
                    AddHaloJunctionOnly(hSeg.EndNodeId, bucket, network);
                }

                for (int i = 0; i < bucket.Owned.Junctions.Count; i++)
                {
                    CanonicalJunction junc = bucket.Owned.Junctions[i];
                    if (junc.ConnectedSegmentIds == null) continue;
                    for (int k = 0; k < junc.ConnectedSegmentIds.Count; k++)
                    {
                        long segId = junc.ConnectedSegmentIds[k];
                        if (bucket.Owned.SegmentMap.ContainsKey(segId) || !bucket.HaloSegmentIds.Add(segId)) continue;
                        if (network.TryGetSegment(segId, out CanonicalRoadSegment neighbor) && neighbor != null)
                        {
                            bucket.HaloSegments.Add(neighbor);
                        }
                    }
                }
            }

            if (!hasChunkBounds)
            {
                minCx = maxCx = 0;
                minCz = maxCz = 0;
            }

            // 8. Filter non-empty buckets & sort deterministically by ChunkCoord.
            var sortedBucketCoords = new List<ChunkCoord>();
            foreach (var kv in buckets)
            {
                if (kv.Value.HasAnyData)
                {
                    sortedBucketCoords.Add(kv.Key);
                }
            }
            sortedBucketCoords.Sort();

            // 9. Sort element locators strictly by (Kind, OsmId) for O(log N) disk binary search.
            var sortedElements = new List<ElementLocatorRow>(elementLocators.Values);
            sortedElements.Sort();

            // 10. Write store files atomically via temporary staging files in outputDirectory.
            string fullOutDir = Path.GetFullPath(outputDirectory);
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
                            MutableChunkBucket bucket = buckets[coord];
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
                    min_chunk_x = minCx,
                    max_chunk_x = maxCx,
                    min_chunk_z = minCz,
                    max_chunk_z = maxCz,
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

            return new OfflineStoreBakeReport
            {
                OutputDirectory = fullOutDir,
                SnapshotId = hdr.SnapshotId,
                ChunkSizeMeters = chunkSizeMeters,
                MinChunkX = minCx,
                MaxChunkX = maxCx,
                MinChunkZ = minCz,
                MaxChunkZ = maxCz,
                IndexedChunkCount = indexEntries.Count,
                ElementCount = sortedElements.Count,
                TotalRoadSegments = network.Segments.Count,
                TotalLanes = network.Lanes.Count,
                TotalJunctions = network.Junctions.Count,
                TotalBuildings = network.Buildings.Count,
                TotalLosslessFeatures = losslessFeatures.Count,
                PackSizeBytes = packSizeBytes
            };
        }

        private static void CollectBoundaryHaloForNode(
            ulong nodeId,
            MutableChunkBucket bucket,
            RoadNetworkData source)
        {
            if (nodeId == 0UL || !source.TryGetJunction(nodeId, out CanonicalJunction junc) || junc == null)
                return;

            if (!bucket.Owned.JunctionMap.ContainsKey(junc.JunctionId) && bucket.HaloJunctionIds.Add(junc.JunctionId))
            {
                bucket.HaloJunctions.Add(junc);
            }

            if (junc.ConnectedSegmentIds == null) return;
            for (int k = 0; k < junc.ConnectedSegmentIds.Count; k++)
            {
                long segId = junc.ConnectedSegmentIds[k];
                if (bucket.Owned.SegmentMap.ContainsKey(segId) || !bucket.HaloSegmentIds.Add(segId)) continue;
                if (source.TryGetSegment(segId, out CanonicalRoadSegment neighbor) && neighbor != null)
                {
                    bucket.HaloSegments.Add(neighbor);
                }
            }
        }

        private static void AddHaloJunctionOnly(
            ulong nodeId,
            MutableChunkBucket bucket,
            RoadNetworkData source)
        {
            if (nodeId == 0UL || !source.TryGetJunction(nodeId, out CanonicalJunction junc) || junc == null)
                return;

            if (!bucket.Owned.JunctionMap.ContainsKey(junc.JunctionId) && bucket.HaloJunctionIds.Add(junc.JunctionId))
            {
                bucket.HaloJunctions.Add(junc);
            }
        }

        private static Vector3 ComputeLosslessAnchor(LosslessOsmFeatureRecord rec)
        {
            if (rec.Rings == null || rec.Rings.Length == 0 || rec.Rings[0] == null || rec.Rings[0].Length == 0)
            {
                return Vector3.zero;
            }

            Vector3[] primary = rec.Rings[0];
            if (primary.Length == 1 || rec.GeometryKind == LosslessGeometryKind.Point)
            {
                return primary[0];
            }

            if (rec.GeometryKind == LosslessGeometryKind.Line)
            {
                float total = 0f;
                for (int i = 1; i < primary.Length; i++)
                {
                    total += Vector3.Distance(primary[i - 1], primary[i]);
                }

                if (total <= 1e-4f) return (primary[0] + primary[primary.Length - 1]) * 0.5f;

                float half = total * 0.5f;
                float accum = 0f;
                for (int i = 1; i < primary.Length; i++)
                {
                    float segLen = Vector3.Distance(primary[i - 1], primary[i]);
                    if (accum + segLen >= half && segLen > 1e-6f)
                    {
                        return Vector3.Lerp(primary[i - 1], primary[i], (half - accum) / segLen);
                    }
                    accum += segLen;
                }
                return primary[primary.Length / 2];
            }

            Vector3 sum = Vector3.zero;
            for (int i = 0; i < primary.Length; i++) sum += primary[i];
            return sum / primary.Length;
        }

        private static void CollectIntersectedChunksForPolyline(
            Vector3[] polyline,
            WorldChunkGrid grid,
            HashSet<ChunkCoord> outChunks)
        {
            outChunks.Clear();
            if (polyline == null || polyline.Length == 0) return;

            float cs = grid.ChunkSizeMeters;
            outChunks.Add(grid.WorldToChunk(polyline[0]));

            for (int i = 1; i < polyline.Length; i++)
            {
                Vector3 a = polyline[i - 1];
                Vector3 b = polyline[i];
                outChunks.Add(grid.WorldToChunk(b));

                ChunkCoord ca = grid.WorldToChunk(a);
                ChunkCoord cb = grid.WorldToChunk(b);
                if (ca == cb) continue;

                int minX = Math.Min(ca.X, cb.X);
                int maxX = Math.Max(ca.X, cb.X);
                int minZ = Math.Min(ca.Z, cb.Z);
                int maxZ = Math.Max(ca.Z, cb.Z);

                if ((long)(maxX - minX + 1) * (maxZ - minZ + 1) <= 256L)
                {
                    for (int cx = minX; cx <= maxX; cx++)
                    {
                        float x0 = cx * cs;
                        float x1 = x0 + cs;
                        for (int cz = minZ; cz <= maxZ; cz++)
                        {
                            float z0 = cz * cs;
                            float z1 = z0 + cs;
                            if (SegmentIntersectsAabb2D(a.x, a.z, b.x, b.z, x0, x1, z0, z1, out _, out _))
                            {
                                outChunks.Add(new ChunkCoord(cx, cz));
                            }
                        }
                    }
                }
                else
                {
                    float dist = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
                    int steps = Mathf.CeilToInt(dist / (cs * 0.25f));
                    for (int s = 1; s < steps; s++)
                    {
                        Vector3 p = Vector3.Lerp(a, b, (float)s / steps);
                        outChunks.Add(grid.WorldToChunk(p));
                    }
                }
            }
        }

        private static List<Vector3[]> ClipPolylineToChunkBounds(Vector3[] polyline, ChunkBounds2D bounds)
        {
            var runs = new List<Vector3[]>();
            if (polyline == null || polyline.Length < 2) return runs;

            var cur = new List<Vector3>();
            for (int i = 1; i < polyline.Length; i++)
            {
                Vector3 a = polyline[i - 1];
                Vector3 b = polyline[i];

                if (SegmentIntersectsAabb2D(a.x, a.z, b.x, b.z, bounds.MinX, bounds.MaxX, bounds.MinZ, bounds.MaxZ, out float t0, out float t1))
                {
                    Vector3 p0 = Vector3.Lerp(a, b, t0);
                    Vector3 p1 = Vector3.Lerp(a, b, t1);

                    if (cur.Count == 0)
                    {
                        cur.Add(p0);
                    }
                    else if ((cur[cur.Count - 1] - p0).sqrMagnitude > 1e-4f)
                    {
                        if (cur.Count >= 2) runs.Add(cur.ToArray());
                        cur.Clear();
                        cur.Add(p0);
                    }

                    if ((cur[cur.Count - 1] - p1).sqrMagnitude > 1e-6f)
                    {
                        cur.Add(p1);
                    }

                    if (t1 < 0.9999f)
                    {
                        if (cur.Count >= 2) runs.Add(cur.ToArray());
                        cur.Clear();
                    }
                }
                else if (cur.Count > 0)
                {
                    if (cur.Count >= 2) runs.Add(cur.ToArray());
                    cur.Clear();
                }
            }

            if (cur.Count >= 2) runs.Add(cur.ToArray());
            return runs;
        }

        private static bool SegmentIntersectsAabb2D(
            float x0, float z0, float x1, float z1,
            float minX, float maxX, float minZ, float maxZ,
            out float tEnter, out float tExit)
        {
            tEnter = 0f;
            tExit = 1f;
            float dx = x1 - x0;
            float dz = z1 - z0;

            if (!ClipAxis(dx, minX - x0, maxX - x0, ref tEnter, ref tExit)) return false;
            if (!ClipAxis(dz, minZ - z0, maxZ - z0, ref tEnter, ref tExit)) return false;
            return tExit >= tEnter;
        }

        private static bool ClipAxis(float delta, float minDiff, float maxDiff, ref float tEnter, ref float tExit)
        {
            if (Mathf.Abs(delta) < 1e-7f)
            {
                return minDiff <= 0f && maxDiff >= 0f;
            }

            float inv = 1f / delta;
            float t1 = minDiff * inv;
            float t2 = maxDiff * inv;
            if (t1 > t2)
            {
                float tmp = t1;
                t1 = t2;
                t2 = tmp;
            }

            if (t1 > tEnter) tEnter = t1;
            if (t2 < tExit) tExit = t2;
            return tEnter <= tExit;
        }

        // =========================================================================================
        // Low-Level Binary Primitives & CRC-32 (IEEE 802.3)
        // =========================================================================================
    }
}
