using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Project.Foundation.Spatial;
using UnityEngine;

namespace Project.Map.Osm
{
    /// <summary>
    /// Pure-C# OpenStreetMap PBF (.osm.pbf) decoder projecting nodes, ways, and relations
    /// directly into a <see cref="ProjectedOsmDocument"/> with zero external tools or Python dependencies.
    /// </summary>
    public static class OsmPbfReader
    {
        public const double DefaultHanoiOriginLat = 21.028511;
        public const double DefaultHanoiOriginLon = 105.854444;

        public static ProjectedOsmDocument ReadProjectedFile(
            string pbfPath,
            double originLatitude = DefaultHanoiOriginLat,
            double originLongitude = DefaultHanoiOriginLon,
            string snapshotId = null)
        {
            if (string.IsNullOrWhiteSpace(pbfPath) || !File.Exists(pbfPath))
                throw new FileNotFoundException($"OSM PBF file not found: {pbfPath}", pbfPath);

            string sha256Hex;
            using (var sha = SHA256.Create())
            using (var hashStream = File.OpenRead(pbfPath))
            {
                sha256Hex = BitConverter.ToString(sha.ComputeHash(hashStream)).Replace("-", "").ToLowerInvariant();
            }

            var origin = new CoordinateTransform(originLatitude, originLongitude, 0.0);
            var nodes = new List<ProjectedOsmNode>(65536);
            var ways = new List<ProjectedOsmWay>(16384);
            var relations = new List<ProjectedOsmRelation>(2048);

            using (var fs = new FileStream(pbfPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            {
                byte[] lenBuf = new byte[4];
                while (ReadExact(fs, lenBuf, 0, 4))
                {
                    int headerLen = (lenBuf[0] << 24) | (lenBuf[1] << 16) | (lenBuf[2] << 8) | lenBuf[3];
                    if (headerLen <= 0 || headerLen > 64 * 1024)
                        throw new InvalidDataException($"Invalid OSM PBF BlobHeader length: {headerLen}");

                    byte[] headerBytes = new byte[headerLen];
                    if (!ReadExact(fs, headerBytes, 0, headerLen))
                        throw new EndOfStreamException("Truncated OSM PBF BlobHeader.");

                    ParseBlobHeader(headerBytes, out string blobType, out int dataSize);
                    if (dataSize <= 0 || dataSize > 64 * 1024 * 1024)
                        throw new InvalidDataException($"Invalid OSM PBF Blob datasize: {dataSize}");

                    byte[] blobBytes = new byte[dataSize];
                    if (!ReadExact(fs, blobBytes, 0, dataSize))
                        throw new EndOfStreamException("Truncated OSM PBF Blob payload.");

                    if (string.Equals(blobType, "OSMData", StringComparison.Ordinal))
                    {
                        byte[] raw = DecodeBlobPayload(blobBytes);
                        ParsePrimitiveBlock(raw, origin, nodes, ways, relations);
                    }
                }
            }

            return new ProjectedOsmDocument
            {
                Header = new ProjectedOsmHeader
                {
                    SnapshotId = string.IsNullOrWhiteSpace(snapshotId) ? Path.GetFileNameWithoutExtension(pbfPath) : snapshotId,
                    SourcePbfSha256 = sha256Hex,
                    OriginLatitude = originLatitude,
                    OriginLongitude = originLongitude,
                    ScaleCorrection = origin.ScaleCorrectionFactor
                },
                Nodes = nodes.ToArray(),
                Ways = ways.ToArray(),
                Relations = relations.ToArray()
            };
        }

        private static void ParseBlobHeader(byte[] data, out string type, out int dataSize)
        {
            type = string.Empty;
            dataSize = 0;
            var r = new ProtoReader(data, 0, data.Length);
            while (r.HasMore)
            {
                r.ReadTag(out int field, out int wire);
                if (field == 1 && wire == 2) type = r.ReadString();
                else if (field == 3 && wire == 0) dataSize = (int)r.ReadVarint();
                else r.Skip(wire);
            }
        }

        private static byte[] DecodeBlobPayload(byte[] data)
        {
            byte[] raw = null;
            byte[] zlibData = null;
            int rawSize = 0;

            var r = new ProtoReader(data, 0, data.Length);
            while (r.HasMore)
            {
                r.ReadTag(out int field, out int wire);
                if (field == 1 && wire == 2) raw = r.ReadBytes();
                else if (field == 2 && wire == 0) rawSize = (int)r.ReadVarint();
                else if (field == 3 && wire == 2) zlibData = r.ReadBytes();
                else r.Skip(wire);
            }

            if (raw != null) return raw;
            if (zlibData == null || zlibData.Length < 6)
                throw new InvalidDataException("Unsupported or empty OSM PBF Blob compression (expected raw or zlib).");

            // Strip 2-byte zlib header (CMF, FLG) and 4-byte trailing Adler-32 checksum.
            using var ms = new MemoryStream(zlibData, 2, zlibData.Length - 6, writable: false);
            using var ds = new DeflateStream(ms, CompressionMode.Decompress);
            using var outMs = rawSize > 0 ? new MemoryStream(rawSize) : new MemoryStream();
            ds.CopyTo(outMs);
            return outMs.ToArray();
        }

        private static void ParsePrimitiveBlock(
            byte[] data,
            CoordinateTransform origin,
            List<ProjectedOsmNode> nodes,
            List<ProjectedOsmWay> ways,
            List<ProjectedOsmRelation> relations)
        {
            var stringTable = new List<string>(256);
            var groupSlices = new List<(int offset, int length)>(8);
            int granularity = 100;
            long latOffset = 0;
            long lonOffset = 0;

            var r = new ProtoReader(data, 0, data.Length);
            while (r.HasMore)
            {
                r.ReadTag(out int field, out int wire);
                if (field == 1 && wire == 2)
                {
                    r.ReadSubSlice(out int off, out int len);
                    ParseStringTable(data, off, len, stringTable);
                }
                else if (field == 2 && wire == 2)
                {
                    r.ReadSubSlice(out int off, out int len);
                    groupSlices.Add((off, len));
                }
                else if (field == 17 && wire == 0) granularity = (int)r.ReadVarint();
                else if (field == 19 && wire == 0) latOffset = (long)r.ReadVarint();
                else if (field == 20 && wire == 0) lonOffset = (long)r.ReadVarint();
                else r.Skip(wire);
            }

            for (int g = 0; g < groupSlices.Count; g++)
            {
                var (off, len) = groupSlices[g];
                ParsePrimitiveGroup(data, off, len, stringTable, granularity, latOffset, lonOffset, origin, nodes, ways, relations);
            }
        }

        private static void ParseStringTable(byte[] data, int offset, int length, List<string> table)
        {
            var r = new ProtoReader(data, offset, length);
            while (r.HasMore)
            {
                r.ReadTag(out int field, out int wire);
                if (field == 1 && wire == 2) table.Add(r.ReadString());
                else r.Skip(wire);
            }
        }

        private static void ParsePrimitiveGroup(
            byte[] data,
            int offset,
            int length,
            List<string> stringTable,
            int granularity,
            long latOffset,
            long lonOffset,
            CoordinateTransform origin,
            List<ProjectedOsmNode> nodes,
            List<ProjectedOsmWay> ways,
            List<ProjectedOsmRelation> relations)
        {
            var r = new ProtoReader(data, offset, length);
            while (r.HasMore)
            {
                r.ReadTag(out int field, out int wire);
                if (field == 1 && wire == 2)
                {
                    r.ReadSubSlice(out int off, out int len);
                    nodes.Add(ParseNode(data, off, len, stringTable, granularity, latOffset, lonOffset, origin));
                }
                else if (field == 2 && wire == 2)
                {
                    r.ReadSubSlice(out int off, out int len);
                    ParseDenseNodes(data, off, len, stringTable, granularity, latOffset, lonOffset, origin, nodes);
                }
                else if (field == 3 && wire == 2)
                {
                    r.ReadSubSlice(out int off, out int len);
                    ways.Add(ParseWay(data, off, len, stringTable));
                }
                else if (field == 4 && wire == 2)
                {
                    r.ReadSubSlice(out int off, out int len);
                    relations.Add(ParseRelation(data, off, len, stringTable));
                }
                else
                {
                    r.Skip(wire);
                }
            }
        }

        private static ProjectedOsmNode ParseNode(
            byte[] data, int offset, int length, List<string> st,
            int granularity, long latOffset, long lonOffset, CoordinateTransform origin)
        {
            ulong id = 0;
            long rawLat = 0, rawLon = 0;
            var keys = new List<int>();
            var vals = new List<int>();
            var r = new ProtoReader(data, offset, length);
            while (r.HasMore)
            {
                r.ReadTag(out int field, out int wire);
                if (field == 1 && wire == 0) id = (ulong)r.ReadZigZag();
                else if (field == 2 && wire == 2) r.ReadPackedUint32(keys);
                else if (field == 3 && wire == 2) r.ReadPackedUint32(vals);
                else if (field == 8 && wire == 0) rawLat = r.ReadZigZag();
                else if (field == 9 && wire == 0) rawLon = r.ReadZigZag();
                else r.Skip(wire);
            }

            double lat = 1e-9 * (latOffset + (long)granularity * rawLat);
            double lon = 1e-9 * (lonOffset + (long)granularity * rawLon);
            Vector3 local = origin.Forward(lat, lon, 0.0);
            return new ProjectedOsmNode
            {
                Id = id,
                Version = 1,
                InScope = true,
                Latitude = lat,
                Longitude = lon,
                LocalX = local.x,
                LocalZ = local.z,
                Tags = BuildTags(st, keys, vals)
            };
        }

        private static void ParseDenseNodes(
            byte[] data, int offset, int length, List<string> st,
            int granularity, long latOffset, long lonOffset, CoordinateTransform origin,
            List<ProjectedOsmNode> output)
        {
            var ids = new List<long>(1024);
            var lats = new List<long>(1024);
            var lons = new List<long>(1024);
            var keysVals = new List<int>(1024);

            var r = new ProtoReader(data, offset, length);
            while (r.HasMore)
            {
                r.ReadTag(out int field, out int wire);
                if (field == 1 && wire == 2) r.ReadPackedZigZag(ids);
                else if (field == 8 && wire == 2) r.ReadPackedZigZag(lats);
                else if (field == 9 && wire == 2) r.ReadPackedZigZag(lons);
                else if (field == 10 && wire == 2) r.ReadPackedInt32(keysVals);
                else r.Skip(wire);
            }

            long curId = 0, curLat = 0, curLon = 0;
            int kvIdx = 0;
            var tagScratch = new List<LosslessOsmTag>(8);
            int count = Math.Min(ids.Count, Math.Min(lats.Count, lons.Count));

            for (int i = 0; i < count; i++)
            {
                curId += ids[i];
                curLat += lats[i];
                curLon += lons[i];

                LosslessOsmTag[] tags = Array.Empty<LosslessOsmTag>();
                if (kvIdx < keysVals.Count)
                {
                    tagScratch.Clear();
                    while (kvIdx < keysVals.Count)
                    {
                        int k = keysVals[kvIdx++];
                        if (k == 0) break;
                        if (kvIdx >= keysVals.Count) break;
                        int v = keysVals[kvIdx++];
                        if (k > 0 && k < st.Count && v >= 0 && v < st.Count)
                            tagScratch.Add(new LosslessOsmTag(st[k], st[v]));
                    }
                    if (tagScratch.Count > 0) tags = tagScratch.ToArray();
                }

                double lat = 1e-9 * (latOffset + (long)granularity * curLat);
                double lon = 1e-9 * (lonOffset + (long)granularity * curLon);
                Vector3 local = origin.Forward(lat, lon, 0.0);
                output.Add(new ProjectedOsmNode
                {
                    Id = (ulong)curId,
                    Version = 1,
                    InScope = true,
                    Latitude = lat,
                    Longitude = lon,
                    LocalX = local.x,
                    LocalZ = local.z,
                    Tags = tags
                });
            }
        }

        private static ProjectedOsmWay ParseWay(byte[] data, int offset, int length, List<string> st)
        {
            ulong id = 0;
            var keys = new List<int>(8);
            var vals = new List<int>(8);
            var refDeltas = new List<long>(16);

            var r = new ProtoReader(data, offset, length);
            while (r.HasMore)
            {
                r.ReadTag(out int field, out int wire);
                if (field == 1 && wire == 0) id = r.ReadVarint();
                else if (field == 2 && wire == 2) r.ReadPackedUint32(keys);
                else if (field == 3 && wire == 2) r.ReadPackedUint32(vals);
                else if (field == 8 && wire == 2) r.ReadPackedZigZag(refDeltas);
                else r.Skip(wire);
            }

            ulong[] refs = new ulong[refDeltas.Count];
            long cur = 0;
            for (int i = 0; i < refDeltas.Count; i++)
            {
                cur += refDeltas[i];
                refs[i] = (ulong)cur;
            }

            return new ProjectedOsmWay
            {
                Id = id,
                Version = 1,
                InScope = true,
                NodeRefs = refs,
                Tags = BuildTags(st, keys, vals)
            };
        }

        private static ProjectedOsmRelation ParseRelation(byte[] data, int offset, int length, List<string> st)
        {
            ulong id = 0;
            var keys = new List<int>(8);
            var vals = new List<int>(8);
            var roles = new List<int>(16);
            var memIdDeltas = new List<long>(16);
            var types = new List<int>(16);

            var r = new ProtoReader(data, offset, length);
            while (r.HasMore)
            {
                r.ReadTag(out int field, out int wire);
                if (field == 1 && wire == 0) id = r.ReadVarint();
                else if (field == 2 && wire == 2) r.ReadPackedUint32(keys);
                else if (field == 3 && wire == 2) r.ReadPackedUint32(vals);
                else if (field == 8 && wire == 2) r.ReadPackedInt32(roles);
                else if (field == 9 && wire == 2) r.ReadPackedZigZag(memIdDeltas);
                else if (field == 10 && wire == 2) r.ReadPackedInt32(types);
                else r.Skip(wire);
            }

            int mCount = Math.Min(memIdDeltas.Count, Math.Min(roles.Count, types.Count));
            var members = new LosslessOsmMember[mCount];
            long curMem = 0;
            for (int i = 0; i < mCount; i++)
            {
                curMem += memIdDeltas[i];
                OsmElementKind kind = types[i] switch
                {
                    0 => OsmElementKind.Node,
                    1 => OsmElementKind.Way,
                    _ => OsmElementKind.Relation
                };
                string role = roles[i] >= 0 && roles[i] < st.Count ? st[roles[i]] : string.Empty;
                members[i] = new LosslessOsmMember(kind, (ulong)curMem, role);
            }

            return new ProjectedOsmRelation
            {
                Id = id,
                Version = 1,
                InScope = true,
                Members = members,
                Tags = BuildTags(st, keys, vals)
            };
        }

        private static LosslessOsmTag[] BuildTags(List<string> st, List<int> keys, List<int> vals)
        {
            int count = Math.Min(keys.Count, vals.Count);
            if (count == 0) return Array.Empty<LosslessOsmTag>();
            var tags = new LosslessOsmTag[count];
            for (int i = 0; i < count; i++)
            {
                string k = keys[i] >= 0 && keys[i] < st.Count ? st[keys[i]] : string.Empty;
                string v = vals[i] >= 0 && vals[i] < st.Count ? st[vals[i]] : string.Empty;
                tags[i] = new LosslessOsmTag(k, v);
            }
            return tags;
        }

        private static bool ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int readTotal = 0;
            while (readTotal < count)
            {
                int n = s.Read(buf, offset + readTotal, count - readTotal);
                if (n <= 0) return readTotal == 0 ? false : throw new EndOfStreamException();
                readTotal += n;
            }
            return true;
        }

        private struct ProtoReader
        {
            private readonly byte[] _buf;
            private int _pos;
            private readonly int _end;

            public ProtoReader(byte[] buf, int offset, int length)
            {
                _buf = buf;
                _pos = offset;
                _end = offset + length;
            }

            public bool HasMore => _pos < _end;

            public void ReadTag(out int fieldNumber, out int wireType)
            {
                ulong key = ReadVarint();
                fieldNumber = (int)(key >> 3);
                wireType = (int)(key & 7);
            }

            public ulong ReadVarint()
            {
                ulong result = 0;
                int shift = 0;
                while (_pos < _end)
                {
                    byte b = _buf[_pos++];
                    result |= (ulong)(b & 0x7F) << shift;
                    if ((b & 0x80) == 0) return result;
                    shift += 7;
                }
                throw new EndOfStreamException("Truncated varint in OSM PBF.");
            }

            public long ReadZigZag()
            {
                ulong u = ReadVarint();
                return (long)(u >> 1) ^ -((long)(u & 1));
            }

            public void ReadSubSlice(out int offset, out int length)
            {
                length = (int)ReadVarint();
                offset = _pos;
                _pos += length;
            }

            public byte[] ReadBytes()
            {
                ReadSubSlice(out int off, out int len);
                byte[] copy = new byte[len];
                Buffer.BlockCopy(_buf, off, copy, 0, len);
                return copy;
            }

            public string ReadString()
            {
                ReadSubSlice(out int off, out int len);
                return Encoding.UTF8.GetString(_buf, off, len);
            }

            public void ReadPackedUint32(List<int> dest)
            {
                ReadSubSlice(out int off, out int len);
                var sub = new ProtoReader(_buf, off, len);
                while (sub.HasMore) dest.Add((int)sub.ReadVarint());
            }

            public void ReadPackedInt32(List<int> dest)
            {
                ReadSubSlice(out int off, out int len);
                var sub = new ProtoReader(_buf, off, len);
                while (sub.HasMore) dest.Add((int)sub.ReadVarint());
            }

            public void ReadPackedZigZag(List<long> dest)
            {
                ReadSubSlice(out int off, out int len);
                var sub = new ProtoReader(_buf, off, len);
                while (sub.HasMore) dest.Add(sub.ReadZigZag());
            }

            public void Skip(int wireType)
            {
                switch (wireType)
                {
                    case 0: ReadVarint(); break;
                    case 1: _pos += 8; break;
                    case 2:
                    {
                        int skipLen = (int)ReadVarint();
                        _pos += skipLen;
                        break;
                    }
                    case 5: _pos += 4; break;
                    default: throw new InvalidDataException($"Unsupported protobuf wire type: {wireType}");
                }
            }
        }
    }
}
