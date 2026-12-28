using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.WorldStreaming.Data
{
    /// <summary>
    /// Binary wire codec, header validation, and CRC-32 helpers for the offline chunk store
    /// (<c>manifest.json</c>, <c>index.bin</c>, <c>elements.idx</c>, and <c>chunks.pack</c>).
    /// </summary>
    internal static class OfflineChunkBinaryCodec
    {
        internal static readonly byte[] IndexMagic = { (byte)'O', (byte)'C', (byte)'I', (byte)'X' };
        internal static readonly byte[] ElementsMagic = { (byte)'O', (byte)'C', (byte)'E', (byte)'L' };
        internal static readonly byte[] PackMagic = { (byte)'O', (byte)'C', (byte)'P', (byte)'K' };
        internal static readonly byte[] ChunkRecordMagic = { (byte)'C', (byte)'H', (byte)'N', (byte)'K' };

        internal const int ChunkRecordHeaderBytes = 16; // "CHNK" (4) + cx (4) + cz (4) + flags (4)
        internal const int ElementIndexHeaderBytes = 12; // "OCEL" (4) + ver (4) + count (4)
        internal const int ElementRecordBytes = 25; // kind (1) + osmId (8) + cx (4) + cz (4) + x (4) + z (4)

        private static readonly uint[] Crc32Table = BuildCrc32Table();

        internal static OfflineStoreManifest LoadAndValidateManifest(string manifestPath)
        {
            string json = File.ReadAllText(manifestPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException($"Offline store manifest is empty: {manifestPath}");
            }

            OfflineStoreManifest m;
            try
            {
                m = JsonUtility.FromJson<OfflineStoreManifest>(json);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"Malformed offline store manifest JSON: {manifestPath}", ex);
            }

            if (m == null || !string.Equals(m.format, OfflineChunkStore.ManifestFormat, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Unsupported offline store format '{m?.format}'; expected '{OfflineChunkStore.ManifestFormat}'.");
            }

            if (m.schema_version != (int)OfflineChunkStore.SupportedSchemaVersion)
            {
                throw new InvalidDataException(
                    $"Offline store schema_version mismatch: got {m.schema_version}, expected {OfflineChunkStore.SupportedSchemaVersion}.");
            }

            if (!string.Equals(m.snapshot_status, OfflineChunkStore.VerifiedStatus, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Offline store snapshot_status is '{m.snapshot_status}'; only '{OfflineChunkStore.VerifiedStatus}' stores may be opened.");
            }

            if (string.IsNullOrWhiteSpace(m.snapshot_id))
            {
                throw new InvalidDataException("Offline store manifest is missing snapshot_id.");
            }

            if (float.IsNaN(m.chunk_size_meters) || m.chunk_size_meters <= 1.0f)
            {
                throw new InvalidDataException($"Invalid chunk_size_meters {m.chunk_size_meters} in manifest.");
            }

            if (m.min_chunk_x > m.max_chunk_x || m.min_chunk_z > m.max_chunk_z)
            {
                throw new InvalidDataException("Invalid chunk bounds in offline store manifest.");
            }

            return m;
        }

        internal static long VerifyPackHeader(string packPath)
        {
            using (var fs = new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true))
            {
                if (fs.Length < 8)
                {
                    throw new InvalidDataException("Truncated chunks.pack header.");
                }

                VerifyMagic(reader, PackMagic, "OCPK");
                uint ver = reader.ReadUInt32();
                if (ver != OfflineChunkStore.SupportedSchemaVersion)
                {
                    throw new InvalidDataException($"chunks.pack schemaVersion mismatch: {ver} != {OfflineChunkStore.SupportedSchemaVersion}.");
                }
                return fs.Length;
            }
        }

        internal static Dictionary<ChunkCoord, OfflineChunkIndexEntry> LoadAndValidateIndex(
            string indexPath,
            int expectedCount,
            long packFileLength)
        {
            byte[] allBytes = File.ReadAllBytes(indexPath);
            if (allBytes.Length < 16)
            {
                throw new InvalidDataException("Truncated index.bin header.");
            }

            using (var ms = new MemoryStream(allBytes, writable: false))
            using (var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true))
            {
                VerifyMagic(reader, IndexMagic, "OCIX");
                uint ver = reader.ReadUInt32();
                if (ver != OfflineChunkStore.SupportedSchemaVersion)
                {
                    throw new InvalidDataException($"index.bin schemaVersion mismatch: {ver} != {OfflineChunkStore.SupportedSchemaVersion}.");
                }

                uint entryCount = reader.ReadUInt32();
                uint expectedCrc = reader.ReadUInt32();

                if (expectedCount >= 0 && entryCount != (uint)expectedCount)
                {
                    throw new InvalidDataException(
                        $"index.bin entryCount ({entryCount}) does not match manifest indexed_chunk_count ({expectedCount}).");
                }

                uint actualCrc = ComputeCrc32(allBytes, 16, allBytes.Length - 16);
                if (actualCrc != expectedCrc)
                {
                    throw new InvalidDataException(
                        $"index.bin CRC-32 mismatch: expected 0x{expectedCrc:X8}, got 0x{actualCrc:X8}.");
                }

                var dict = new Dictionary<ChunkCoord, OfflineChunkIndexEntry>((int)entryCount);
                try
                {
                    for (uint i = 0; i < entryCount; i++)
                    {
                        int cx = reader.ReadInt32();
                        int cz = reader.ReadInt32();
                        long packOffset = reader.ReadInt64();
                        int totalLen = reader.ReadInt32();
                        int trafficLen = reader.ReadInt32();
                        int geomLen = reader.ReadInt32();
                        uint payloadCrc = reader.ReadUInt32();
                        float minX = reader.ReadSingle();
                        float maxX = reader.ReadSingle();
                        float minZ = reader.ReadSingle();
                        float maxZ = reader.ReadSingle();
                        ushort depCount = reader.ReadUInt16();

                        ChunkCoord[] deps = depCount == 0 ? Array.Empty<ChunkCoord>() : new ChunkCoord[depCount];
                        for (int d = 0; d < depCount; d++)
                        {
                            int dx = reader.ReadInt32();
                            int dz = reader.ReadInt32();
                            deps[d] = new ChunkCoord(dx, dz);
                        }

                        var coord = new ChunkCoord(cx, cz);
                        if (packOffset < 8 || totalLen < ChunkRecordHeaderBytes || packOffset + totalLen > packFileLength)
                        {
                            throw new InvalidDataException(
                                $"Index entry for chunk {coord} points outside chunks.pack bounds (offset={packOffset}, len={totalLen}, pack={packFileLength}).");
                        }

                        if (dict.ContainsKey(coord))
                        {
                            throw new InvalidDataException($"Duplicate chunk entry {coord} in index.bin.");
                        }

                        dict[coord] = new OfflineChunkIndexEntry
                        {
                            Coord = coord,
                            PackOffset = packOffset,
                            TotalLength = totalLen,
                            TrafficLength = trafficLen,
                            GeometryLength = geomLen,
                            PayloadCrc32 = payloadCrc,
                            MinX = minX,
                            MaxX = maxX,
                            MinZ = minZ,
                            MaxZ = maxZ,
                            OwnerDependencies = deps
                        };
                    }
                }
                catch (EndOfStreamException eos)
                {
                    throw new InvalidDataException("Truncated entry table in index.bin.", eos);
                }

                if (ms.Position != allBytes.Length)
                {
                    throw new InvalidDataException("Trailing unexpected bytes in index.bin.");
                }

                return dict;
            }
        }

        internal static uint VerifyElementsHeader(string elementsPath, int expectedElementCount)
        {
            using (var fs = new FileStream(elementsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true))
            {
                if (fs.Length < ElementIndexHeaderBytes + 4)
                {
                    throw new InvalidDataException("Truncated elements.idx header.");
                }

                VerifyMagic(reader, ElementsMagic, "OCEL");
                uint ver = reader.ReadUInt32();
                if (ver != OfflineChunkStore.SupportedSchemaVersion)
                {
                    throw new InvalidDataException($"elements.idx schemaVersion mismatch: {ver} != {OfflineChunkStore.SupportedSchemaVersion}.");
                }

                uint count = reader.ReadUInt32();
                if (expectedElementCount >= 0 && count != (uint)expectedElementCount)
                {
                    throw new InvalidDataException(
                        $"elements.idx recordCount ({count}) does not match manifest element_count ({expectedElementCount}).");
                }

                long expectedLen = ElementIndexHeaderBytes + (long)count * ElementRecordBytes + 4L;
                if (fs.Length != expectedLen)
                {
                    throw new InvalidDataException(
                        $"elements.idx byte length ({fs.Length}) does not match expected size ({expectedLen}).");
                }

                return count;
            }
        }

        internal static void WriteIndexFile(string path, List<OfflineChunkIndexEntry> entries)
        {
            using (var tableMs = new MemoryStream(entries.Count * 56))
            using (var tw = new BinaryWriter(tableMs, Encoding.UTF8, leaveOpen: true))
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    OfflineChunkIndexEntry e = entries[i];
                    tw.Write(e.Coord.X);
                    tw.Write(e.Coord.Z);
                    tw.Write(e.PackOffset);
                    tw.Write(e.TotalLength);
                    tw.Write(e.TrafficLength);
                    tw.Write(e.GeometryLength);
                    tw.Write(e.PayloadCrc32);
                    tw.Write(e.MinX);
                    tw.Write(e.MaxX);
                    tw.Write(e.MinZ);
                    tw.Write(e.MaxZ);

                    ChunkCoord[] deps = e.OwnerDependencies ?? Array.Empty<ChunkCoord>();
                    if (deps.Length > ushort.MaxValue)
                        throw new InvalidDataException($"OwnerDependencies count {deps.Length} exceeds uint16 limit.");

                    tw.Write((ushort)deps.Length);
                    for (int d = 0; d < deps.Length; d++)
                    {
                        tw.Write(deps[d].X);
                        tw.Write(deps[d].Z);
                    }
                }
                tw.Flush();

                byte[] tableBuf = tableMs.GetBuffer();
                int tableLen = (int)tableMs.Length;
                uint crc = ComputeCrc32(tableBuf, 0, tableLen);

                using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 32768))
                using (var fw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true))
                {
                    fw.Write(IndexMagic);
                    fw.Write(OfflineChunkStore.SupportedSchemaVersion);
                    fw.Write((uint)entries.Count);
                    fw.Write(crc);
                    fw.Write(tableBuf, 0, tableLen);
                    fw.Flush();
                }
            }
        }

        internal static void WriteElementsFile(string path, List<ElementLocatorRow> rows)
        {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            using (var writer = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(ElementsMagic);
                writer.Write(OfflineChunkStore.SupportedSchemaVersion);
                writer.Write((uint)rows.Count);

                uint crc = 0xFFFFFFFFu;
                byte[] rec = new byte[ElementRecordBytes];

                for (int i = 0; i < rows.Count; i++)
                {
                    ElementLocatorRow r = rows[i];
                    rec[0] = r.Kind;
                    WriteUInt64LE(rec, 1, r.OsmId);
                    WriteInt32LE(rec, 9, r.OwnerCx);
                    WriteInt32LE(rec, 13, r.OwnerCz);
                    WriteSingleLE(rec, 17, r.WorldX);
                    WriteSingleLE(rec, 21, r.WorldZ);

                    crc = UpdateCrc32(crc, rec, 0, ElementRecordBytes);
                    writer.Write(rec, 0, ElementRecordBytes);
                }

                writer.Write(~crc);
                writer.Flush();
            }
        }

        // =========================================================================================
        // Stream A (Traffic Topology) & Stream B (Geometry + Lossless Features) Binary Serialization
        // =========================================================================================

        internal static void WriteStreamA(
            BinaryWriter w,
            RoadNetworkData owned,
            List<CanonicalRoadSegment> haloSegments,
            List<CanonicalJunction> haloJunctions)
        {
            WriteSegments(w, owned.Segments);
            WriteLanes(w, owned.Lanes);
            WriteJunctions(w, owned.Junctions);
            WriteRestrictions(w, owned.Restrictions);
            WriteSegments(w, haloSegments);
            WriteJunctions(w, haloJunctions);
        }

        internal static void ReadStreamA(
            BinaryReader r,
            RoadNetworkData owned,
            out List<CanonicalRoadSegment> haloSegments,
            out List<CanonicalJunction> haloJunctions)
        {
            owned.Segments = ReadSegments(r);
            owned.Lanes = ReadLanes(r);
            owned.Junctions = ReadJunctions(r);
            owned.Restrictions = ReadRestrictions(r);
            haloSegments = ReadSegments(r);
            haloJunctions = ReadJunctions(r);
        }

        internal static void WriteStreamB(
            BinaryWriter w,
            RoadNetworkData owned,
            List<LosslessOsmFeatureRecord> rawFeatures)
        {
            WriteBuildings(w, owned.Buildings);
            WriteWaterBodies(w, owned.WaterBodies);
            WriteLandAreas(w, owned.LandAreas);
            WriteTrees(w, owned.Trees);
            WriteLosslessFeatures(w, rawFeatures);
        }

        internal static void ReadStreamB(
            BinaryReader r,
            RoadNetworkData owned,
            out List<LosslessOsmFeatureRecord> rawFeatures)
        {
            owned.Buildings = ReadBuildings(r);
            owned.WaterBodies = ReadWaterBodies(r);
            owned.LandAreas = ReadLandAreas(r);
            owned.Trees = ReadTrees(r);
            rawFeatures = ReadLosslessFeatures(r);
        }

        private static void WriteSegments(BinaryWriter w, IReadOnlyList<CanonicalRoadSegment> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++)
            {
                CanonicalRoadSegment s = list[i];
                w.Write(s.SegmentId);
                w.Write(s.OsmWayId);
                w.Write(s.SubSegmentIndex);
                WriteString(w, s.RoadName);
                w.Write((byte)s.RoadClass);
                w.Write((byte)s.AlleyKind);
                w.Write((sbyte)s.Oneway);
                w.Write(s.ForwardLaneCount);
                w.Write(s.BackwardLaneCount);
                w.Write(s.TotalLaneCount);
                w.Write(s.TotalWidth);
                w.Write(s.ForwardWidth);
                w.Write(s.BackwardWidth);
                w.Write(s.SpeedLimitMps);
                w.Write(s.Layer);
                byte flags = (byte)((s.IsBridge ? 1 : 0) | (s.IsTunnel ? 2 : 0) | (s.IsRoundabout ? 4 : 0));
                w.Write(flags);
                w.Write((byte)s.LaneConfidence);
                w.Write((byte)s.WidthConfidence);
                w.Write((byte)s.SpeedConfidence);
                w.Write(s.Length);
                WriteVector3Array(w, s.Polyline);
                WriteUInt64Array(w, s.OsmNodeIds);
                WriteStringList(w, s.ForwardLaneIds);
                WriteStringList(w, s.BackwardLaneIds);
            }
        }

        private static List<CanonicalRoadSegment> ReadSegments(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "Segments");
            var list = new List<CanonicalRoadSegment>(count);
            for (int i = 0; i < count; i++)
            {
                var s = new CanonicalRoadSegment
                {
                    SegmentId = r.ReadInt64(),
                    OsmWayId = r.ReadUInt64(),
                    SubSegmentIndex = r.ReadInt32(),
                    RoadName = ReadString(r),
                    RoadClass = (RoadClass)r.ReadByte(),
                    AlleyKind = (ServiceAlleyKind)r.ReadByte(),
                    Oneway = (OnewayType)r.ReadSByte(),
                    ForwardLaneCount = r.ReadInt32(),
                    BackwardLaneCount = r.ReadInt32(),
                    TotalLaneCount = r.ReadInt32(),
                    TotalWidth = r.ReadSingle(),
                    ForwardWidth = r.ReadSingle(),
                    BackwardWidth = r.ReadSingle(),
                    SpeedLimitMps = r.ReadSingle(),
                    Layer = r.ReadSByte()
                };
                byte flags = r.ReadByte();
                s.IsBridge = (flags & 1) != 0;
                s.IsTunnel = (flags & 2) != 0;
                s.IsRoundabout = (flags & 4) != 0;
                s.LaneConfidence = (SourceConfidence)r.ReadByte();
                s.WidthConfidence = (SourceConfidence)r.ReadByte();
                s.SpeedConfidence = (SourceConfidence)r.ReadByte();
                s.Length = r.ReadSingle();
                s.Polyline = ReadVector3Array(r);
                s.OsmNodeIds = ReadUInt64Array(r);
                s.ForwardLaneIds = ReadStringList(r);
                s.BackwardLaneIds = ReadStringList(r);
                list.Add(s);
            }
            return list;
        }

        private static void WriteLanes(BinaryWriter w, IReadOnlyList<CanonicalLane> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++)
            {
                CanonicalLane l = list[i];
                WriteString(w, l.LaneId);
                w.Write(l.ParentSegmentId);
                w.Write(l.OsmWayId);
                w.Write(l.RelativeLaneIndex);
                w.Write(l.TravelDirection);
                w.Write(l.Width);
                w.Write(l.SpeedLimitMps);
                w.Write((ushort)l.TurnMask);
                w.Write(l.Length);
                w.Write((byte)l.Confidence);
                WriteVector3Array(w, l.Centerline);
                WriteStringList(w, l.SuccessorLaneIds);
                WriteStringList(w, l.PredecessorLaneIds);
            }
        }

        private static List<CanonicalLane> ReadLanes(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "Lanes");
            var list = new List<CanonicalLane>(count);
            for (int i = 0; i < count; i++)
            {
                list.Add(new CanonicalLane
                {
                    LaneId = ReadString(r),
                    ParentSegmentId = r.ReadInt64(),
                    OsmWayId = r.ReadUInt64(),
                    RelativeLaneIndex = r.ReadInt32(),
                    TravelDirection = r.ReadInt32(),
                    Width = r.ReadSingle(),
                    SpeedLimitMps = r.ReadSingle(),
                    TurnMask = (TurnDirection)r.ReadUInt16(),
                    Length = r.ReadSingle(),
                    Confidence = (SourceConfidence)r.ReadByte(),
                    Centerline = ReadVector3Array(r),
                    SuccessorLaneIds = ReadStringList(r),
                    PredecessorLaneIds = ReadStringList(r)
                });
            }
            return list;
        }

        private static void WriteJunctions(BinaryWriter w, IReadOnlyList<CanonicalJunction> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++)
            {
                CanonicalJunction j = list[i];
                w.Write(j.JunctionId);
                w.Write(j.OsmNodeId);
                WriteVector3(w, j.Position);
                w.Write(j.Layer);
                w.Write((byte)j.ControlType);
                w.Write(j.SignalCycleTime);
                w.Write((byte)j.Confidence);
                WriteInt64List(w, j.ConnectedSegmentIds);
                WriteStringList(w, j.IncomingLaneIds);
                WriteStringList(w, j.OutgoingLaneIds);

                int tcCount = j.TurnConnections != null ? j.TurnConnections.Count : 0;
                w.Write(tcCount);
                for (int c = 0; c < tcCount; c++)
                {
                    LaneTurnConnection tc = j.TurnConnections[c];
                    WriteString(w, tc.ConnectionId);
                    WriteString(w, tc.FromLaneId);
                    WriteString(w, tc.ToLaneId);
                    w.Write((ushort)tc.TurnType);
                    w.Write(tc.Length);
                    w.Write(tc.ConflictGroup);
                    WriteVector3Array(w, tc.CurveGeometry);
                }
            }
        }

        private static List<CanonicalJunction> ReadJunctions(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "Junctions");
            var list = new List<CanonicalJunction>(count);
            for (int i = 0; i < count; i++)
            {
                var j = new CanonicalJunction
                {
                    JunctionId = r.ReadUInt64(),
                    OsmNodeId = r.ReadUInt64(),
                    Position = ReadVector3(r),
                    Layer = r.ReadSByte(),
                    ControlType = (TrafficControlType)r.ReadByte(),
                    SignalCycleTime = r.ReadSingle(),
                    Confidence = (SourceConfidence)r.ReadByte(),
                    ConnectedSegmentIds = ReadInt64List(r),
                    IncomingLaneIds = ReadStringList(r),
                    OutgoingLaneIds = ReadStringList(r)
                };

                int tcCount = ReadNonNegativeCount(r, "TurnConnections");
                j.TurnConnections = new List<LaneTurnConnection>(tcCount);
                for (int c = 0; c < tcCount; c++)
                {
                    j.TurnConnections.Add(new LaneTurnConnection
                    {
                        ConnectionId = ReadString(r),
                        FromLaneId = ReadString(r),
                        ToLaneId = ReadString(r),
                        TurnType = (TurnDirection)r.ReadUInt16(),
                        Length = r.ReadSingle(),
                        ConflictGroup = r.ReadByte(),
                        CurveGeometry = ReadVector3Array(r)
                    });
                }

                list.Add(j);
            }
            return list;
        }

        private static void WriteRestrictions(BinaryWriter w, IReadOnlyList<TurnRestriction> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++)
            {
                TurnRestriction tr = list[i];
                w.Write(tr.RelationId);
                w.Write((byte)tr.RestrictionType);
                w.Write(tr.FromWayId);
                w.Write(tr.ViaNodeId);
                w.Write(tr.ToWayId);
                w.Write((byte)(tr.IsBanned ? 1 : 0));
            }
        }

        private static List<TurnRestriction> ReadRestrictions(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "Restrictions");
            var list = new List<TurnRestriction>(count);
            for (int i = 0; i < count; i++)
            {
                list.Add(new TurnRestriction
                {
                    RelationId = r.ReadUInt64(),
                    RestrictionType = (RestrictionType)r.ReadByte(),
                    FromWayId = r.ReadUInt64(),
                    ViaNodeId = r.ReadUInt64(),
                    ToWayId = r.ReadUInt64(),
                    IsBanned = r.ReadByte() != 0
                });
            }
            return list;
        }

        private static void WriteBuildings(BinaryWriter w, IReadOnlyList<CanonicalBuilding> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++)
            {
                CanonicalBuilding b = list[i];
                w.Write(b.OsmWayId);
                w.Write(b.Layer);
                WriteString(w, b.Name);
                WriteString(w, b.BuildingType);
                w.Write(b.Height);
                w.Write(b.BuildingLevels);
                WriteString(w, b.RoofShape);
                WriteVector3Array(w, b.FootprintLocal);
                WriteUInt64Array(w, b.OsmNodeIds);
            }
        }

        private static List<CanonicalBuilding> ReadBuildings(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "Buildings");
            var list = new List<CanonicalBuilding>(count);
            for (int i = 0; i < count; i++)
            {
                list.Add(new CanonicalBuilding
                {
                    OsmWayId = r.ReadUInt64(),
                    Layer = r.ReadSByte(),
                    Name = ReadString(r),
                    BuildingType = ReadString(r),
                    Height = r.ReadSingle(),
                    BuildingLevels = r.ReadSingle(),
                    RoofShape = ReadString(r),
                    FootprintLocal = ReadVector3Array(r),
                    OsmNodeIds = ReadUInt64Array(r)
                });
            }
            return list;
        }

        private static void WriteWaterBodies(BinaryWriter w, IReadOnlyList<CanonicalWaterBody> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++)
            {
                CanonicalWaterBody wb = list[i];
                w.Write(wb.OsmId);
                WriteString(w, wb.Name);
                w.Write((byte)wb.Kind);
                w.Write((byte)(wb.IsArea ? 1 : 0));
                w.Write(wb.Width);
                WriteVector3Array(w, wb.OuterPolygonLocal);
                int holes = wb.InnerHoles != null ? wb.InnerHoles.Count : 0;
                w.Write(holes);
                for (int h = 0; h < holes; h++)
                {
                    WriteVector3Array(w, wb.InnerHoles[h]?.Points);
                }
                WriteVector3Array(w, wb.CenterlineLocal);
            }
        }

        private static List<CanonicalWaterBody> ReadWaterBodies(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "WaterBodies");
            var list = new List<CanonicalWaterBody>(count);
            for (int i = 0; i < count; i++)
            {
                var wb = new CanonicalWaterBody
                {
                    OsmId = r.ReadUInt64(),
                    Name = ReadString(r),
                    Kind = (WaterBodyKind)r.ReadByte(),
                    IsArea = r.ReadByte() != 0,
                    Width = r.ReadSingle(),
                    OuterPolygonLocal = ReadVector3Array(r)
                };
                int holes = ReadNonNegativeCount(r, "WaterHoles");
                wb.InnerHoles = new List<PolygonRing>(holes);
                for (int h = 0; h < holes; h++)
                {
                    wb.InnerHoles.Add(new PolygonRing(ReadVector3Array(r)));
                }
                wb.CenterlineLocal = ReadVector3Array(r);
                list.Add(wb);
            }
            return list;
        }

        private static void WriteLandAreas(BinaryWriter w, IReadOnlyList<CanonicalLandArea> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++)
            {
                CanonicalLandArea la = list[i];
                w.Write(la.OsmId);
                WriteString(w, la.Name);
                w.Write((byte)la.Kind);
                WriteVector3Array(w, la.OuterPolygonLocal);
                int holes = la.InnerHoles != null ? la.InnerHoles.Count : 0;
                w.Write(holes);
                for (int h = 0; h < holes; h++)
                {
                    WriteVector3Array(w, la.InnerHoles[h]?.Points);
                }
            }
        }

        private static List<CanonicalLandArea> ReadLandAreas(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "LandAreas");
            var list = new List<CanonicalLandArea>(count);
            for (int i = 0; i < count; i++)
            {
                var la = new CanonicalLandArea
                {
                    OsmId = r.ReadUInt64(),
                    Name = ReadString(r),
                    Kind = (LandAreaKind)r.ReadByte(),
                    OuterPolygonLocal = ReadVector3Array(r)
                };
                int holes = ReadNonNegativeCount(r, "LandHoles");
                la.InnerHoles = new List<PolygonRing>(holes);
                for (int h = 0; h < holes; h++)
                {
                    la.InnerHoles.Add(new PolygonRing(ReadVector3Array(r)));
                }
                list.Add(la);
            }
            return list;
        }

        private static void WriteTrees(BinaryWriter w, IReadOnlyList<CanonicalTree> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++)
            {
                CanonicalTree t = list[i];
                w.Write(t.OsmNodeId);
                WriteVector3(w, t.Position);
                w.Write(t.HeightMeters);
                w.Write(t.CanopyRadius);
                w.Write((byte)t.LeafType);
                w.Write(t.Seed);
            }
        }

        private static List<CanonicalTree> ReadTrees(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "Trees");
            var list = new List<CanonicalTree>(count);
            for (int i = 0; i < count; i++)
            {
                list.Add(new CanonicalTree
                {
                    OsmNodeId = r.ReadUInt64(),
                    Position = ReadVector3(r),
                    HeightMeters = r.ReadSingle(),
                    CanopyRadius = r.ReadSingle(),
                    LeafType = (TreeLeafType)r.ReadByte(),
                    Seed = r.ReadInt32()
                });
            }
            return list;
        }

        private static void WriteLosslessFeatures(BinaryWriter w, IReadOnlyList<LosslessOsmFeatureRecord> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++)
            {
                LosslessOsmFeatureRecord rec = list[i];
                w.Write((byte)rec.Kind);
                w.Write(rec.OsmId);
                w.Write(rec.Version);
                w.Write((byte)(rec.IsInScope ? 1 : 0));
                w.Write((byte)rec.GeometryKind);
                w.Write(rec.Layer);
                w.Write(rec.PartIndex);
                w.Write((byte)rec.ParentKind);
                w.Write(rec.ParentOsmId);

                LosslessOsmTag[] tags = rec.Tags ?? Array.Empty<LosslessOsmTag>();
                w.Write((ushort)Math.Min(tags.Length, ushort.MaxValue));
                int tagLen = Math.Min(tags.Length, ushort.MaxValue);
                for (int t = 0; t < tagLen; t++)
                {
                    WriteString(w, tags[t].Key);
                    WriteString(w, tags[t].Value);
                }

                Vector3[][] rings = rec.Rings ?? Array.Empty<Vector3[]>();
                byte[] roles = rec.RingRoles ?? Array.Empty<byte>();
                w.Write(rings.Length);
                for (int k = 0; k < rings.Length; k++)
                {
                    w.Write(k < roles.Length ? roles[k] : (byte)0);
                    WriteVector3Array(w, rings[k]);
                }

                WriteUInt64Array(w, rec.NodeRefs);

                LosslessOsmMember[] members = rec.RelationMembers ?? Array.Empty<LosslessOsmMember>();
                w.Write(members.Length);
                for (int m = 0; m < members.Length; m++)
                {
                    w.Write((byte)members[m].Type);
                    w.Write(members[m].Ref);
                    WriteString(w, members[m].Role);
                }
            }
        }

        private static List<LosslessOsmFeatureRecord> ReadLosslessFeatures(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "LosslessFeatures");
            var list = new List<LosslessOsmFeatureRecord>(count);
            for (int i = 0; i < count; i++)
            {
                var rec = new LosslessOsmFeatureRecord
                {
                    Kind = (OsmElementKind)r.ReadByte(),
                    OsmId = r.ReadUInt64(),
                    Version = r.ReadUInt32(),
                    IsInScope = r.ReadByte() != 0,
                    GeometryKind = (LosslessGeometryKind)r.ReadByte(),
                    Layer = r.ReadSByte(),
                    PartIndex = r.ReadUInt16(),
                    ParentKind = (OsmElementKind)r.ReadByte(),
                    ParentOsmId = r.ReadUInt64()
                };

                ushort tagCount = r.ReadUInt16();
                if (tagCount > 0)
                {
                    var tags = new LosslessOsmTag[tagCount];
                    for (int t = 0; t < tagCount; t++)
                    {
                        string k = ReadString(r);
                        string v = ReadString(r);
                        tags[t] = new LosslessOsmTag(k, v);
                    }
                    rec.Tags = tags;
                }

                int ringCount = ReadNonNegativeCount(r, "FeatureRings");
                if (ringCount > 0)
                {
                    rec.Rings = new Vector3[ringCount][];
                    rec.RingRoles = new byte[ringCount];
                    for (int k = 0; k < ringCount; k++)
                    {
                        rec.RingRoles[k] = r.ReadByte();
                        rec.Rings[k] = ReadVector3Array(r);
                    }
                }

                rec.NodeRefs = ReadUInt64Array(r);

                int memberCount = ReadNonNegativeCount(r, "RelationMembers");
                if (memberCount > 0)
                {
                    var members = new LosslessOsmMember[memberCount];
                    for (int m = 0; m < memberCount; m++)
                    {
                        OsmElementKind mKind = (OsmElementKind)r.ReadByte();
                        ulong mRef = r.ReadUInt64();
                        string mRole = ReadString(r);
                        members[m] = new LosslessOsmMember(mKind, mRef, mRole);
                    }
                    rec.RelationMembers = members;
                }

                list.Add(rec);
            }
            return list;
        }

        // =========================================================================================
        // Spatial & Halo Helpers
        // =========================================================================================

        private static void WriteString(BinaryWriter w, string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                w.Write((ushort)0);
                return;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(s);
            int len = Math.Min(bytes.Length, ushort.MaxValue);
            w.Write((ushort)len);
            w.Write(bytes, 0, len);
        }

        private static string ReadString(BinaryReader r)
        {
            ushort len = r.ReadUInt16();
            if (len == 0) return string.Empty;
            byte[] bytes = r.ReadBytes(len);
            if (bytes.Length != len) throw new InvalidDataException("Truncated UTF-8 string in offline chunk payload.");
            return Encoding.UTF8.GetString(bytes, 0, len);
        }

        private static void WriteStringList(BinaryWriter w, IReadOnlyList<string> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++) WriteString(w, list[i]);
        }

        private static List<string> ReadStringList(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "StringList");
            var list = new List<string>(count);
            for (int i = 0; i < count; i++) list.Add(ReadString(r));
            return list;
        }

        private static void WriteVector3(BinaryWriter w, Vector3 v)
        {
            w.Write(v.x);
            w.Write(v.y);
            w.Write(v.z);
        }

        private static Vector3 ReadVector3(BinaryReader r)
        {
            float x = r.ReadSingle();
            float y = r.ReadSingle();
            float z = r.ReadSingle();
            return new Vector3(x, y, z);
        }

        private static void WriteVector3Array(BinaryWriter w, Vector3[] arr)
        {
            int count = arr != null ? arr.Length : 0;
            w.Write(count);
            for (int i = 0; i < count; i++) WriteVector3(w, arr[i]);
        }

        private static Vector3[] ReadVector3Array(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "Vector3Array");
            if (count == 0) return Array.Empty<Vector3>();
            var arr = new Vector3[count];
            for (int i = 0; i < count; i++) arr[i] = ReadVector3(r);
            return arr;
        }

        private static void WriteUInt64Array(BinaryWriter w, ulong[] arr)
        {
            int count = arr != null ? arr.Length : 0;
            w.Write(count);
            for (int i = 0; i < count; i++) w.Write(arr[i]);
        }

        private static ulong[] ReadUInt64Array(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "UInt64Array");
            if (count == 0) return Array.Empty<ulong>();
            var arr = new ulong[count];
            for (int i = 0; i < count; i++) arr[i] = r.ReadUInt64();
            return arr;
        }

        private static void WriteInt64List(BinaryWriter w, IReadOnlyList<long> list)
        {
            int count = list != null ? list.Count : 0;
            w.Write(count);
            for (int i = 0; i < count; i++) w.Write(list[i]);
        }

        private static List<long> ReadInt64List(BinaryReader r)
        {
            int count = ReadNonNegativeCount(r, "Int64List");
            var list = new List<long>(count);
            for (int i = 0; i < count; i++) list.Add(r.ReadInt64());
            return list;
        }

        private static int ReadNonNegativeCount(BinaryReader r, string label)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > 10_000_000)
            {
                throw new InvalidDataException($"Corrupt collection count {count} while reading {label}.");
            }
            return count;
        }

        private static void VerifyMagic(BinaryReader reader, byte[] expected, string label)
        {
            byte[] actual = reader.ReadBytes(expected.Length);
            if (actual.Length != expected.Length)
                throw new InvalidDataException($"Truncated {label} magic bytes.");

            for (int i = 0; i < expected.Length; i++)
            {
                if (actual[i] != expected[i])
                    throw new InvalidDataException($"Invalid {label} magic bytes.");
            }
        }

        internal static void ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, offset + total, count - total);
                if (read <= 0)
                {
                    throw new InvalidDataException($"Unexpected end of file (read {total} of {count} bytes).");
                }
                total += read;
            }
        }

        internal static void AtomicReplaceFile(string tempPath, string destinationPath)
        {
            if (File.Exists(destinationPath))
            {
                File.Delete(destinationPath);
            }
            File.Move(tempPath, destinationPath);
        }

        internal static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort cleanup on abort.
            }
        }

        private static void WriteUInt64LE(byte[] buf, int offset, ulong val)
        {
            buf[offset] = (byte)val;
            buf[offset + 1] = (byte)(val >> 8);
            buf[offset + 2] = (byte)(val >> 16);
            buf[offset + 3] = (byte)(val >> 24);
            buf[offset + 4] = (byte)(val >> 32);
            buf[offset + 5] = (byte)(val >> 40);
            buf[offset + 6] = (byte)(val >> 48);
            buf[offset + 7] = (byte)(val >> 56);
        }

        private static void WriteInt32LE(byte[] buf, int offset, int val)
        {
            uint u = (uint)val;
            buf[offset] = (byte)u;
            buf[offset + 1] = (byte)(u >> 8);
            buf[offset + 2] = (byte)(u >> 16);
            buf[offset + 3] = (byte)(u >> 24);
        }

        private static void WriteSingleLE(byte[] buf, int offset, float val)
        {
            byte[] b = BitConverter.GetBytes(val);
            Buffer.BlockCopy(b, 0, buf, offset, 4);
        }

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1u) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                }
                table[i] = c;
            }
            return table;
        }

        public static uint ComputeCrc32(byte[] data, int offset, int length)
        {
            return ~UpdateCrc32(0xFFFFFFFFu, data, offset, length);
        }

        private static uint UpdateCrc32(uint crc, byte[] data, int offset, int length)
        {
            int end = offset + length;
            for (int i = offset; i < end; i++)
            {
                crc = Crc32Table[(crc ^ data[i]) & 0xFFu] ^ (crc >> 8);
            }
            return crc;
        }
    }
}
