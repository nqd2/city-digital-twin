using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace Project.Map.Osm
{
    public enum OsmElementKind : byte
    {
        None = 0,
        Node = 1,
        Way = 2,
        Relation = 3
    }

    public enum LosslessGeometryKind : byte
    {
        Point = 0,
        Line = 1,
        Polygon = 2,
        MultiPolygon = 3,
        NonGeometric = 4
    }

    /// <summary>
    /// Exact case-sensitive OpenStreetMap key/value tag pair.
    /// </summary>
    public readonly struct LosslessOsmTag
    {
        public readonly string Key;
        public readonly string Value;

        public LosslessOsmTag(string key, string value)
        {
            Key = key ?? string.Empty;
            Value = value ?? string.Empty;
        }
    }

    /// <summary>
    /// Ordered OpenStreetMap relation member reference preserving exact role string.
    /// </summary>
    public readonly struct LosslessOsmMember
    {
        public readonly OsmElementKind Type;
        public readonly ulong Ref;
        public readonly string Role;

        public LosslessOsmMember(OsmElementKind type, ulong memberRef, string role)
        {
            Type = type;
            Ref = memberRef;
            Role = role ?? string.Empty;
        }
    }

    /// <summary>
    /// Lossless case-sensitive OpenStreetMap feature record carrying exact metadata, tags,
    /// member references, parent relation/building linkage, and local metric geometry rings.
    /// </summary>
    public sealed class LosslessOsmFeatureRecord
    {
        public OsmElementKind Kind;
        public ulong OsmId;
        public uint Version;
        public bool IsInScope;
        public LosslessGeometryKind GeometryKind;
        public sbyte Layer;

        /// <summary>
        /// 0 for the primary logical owner record; 1..K for derived per-chunk visual slices
        /// of multi-chunk linear features.
        /// </summary>
        public ushort PartIndex;

        public OsmElementKind ParentKind;
        public ulong ParentOsmId;

        public LosslessOsmTag[] Tags = Array.Empty<LosslessOsmTag>();
        public Vector3[][] Rings = Array.Empty<Vector3[]>();
        public byte[] RingRoles = Array.Empty<byte>();
        public ulong[] NodeRefs = Array.Empty<ulong>();
        public LosslessOsmMember[] RelationMembers = Array.Empty<LosslessOsmMember>();

        public bool TryGetTagCaseSensitive(string key, out string val)
        {
            if (key != null && Tags != null)
            {
                for (int i = 0; i < Tags.Length; i++)
                {
                    if (string.Equals(Tags[i].Key, key, StringComparison.Ordinal))
                    {
                        val = Tags[i].Value;
                        return true;
                    }
                }
            }

            val = null;
            return false;
        }

        public bool TryGetTagIgnoreCase(string key, out string val)
        {
            if (key != null && Tags != null)
            {
                for (int i = 0; i < Tags.Length; i++)
                {
                    if (string.Equals(Tags[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        val = Tags[i].Value;
                        return true;
                    }
                }
            }

            val = null;
            return false;
        }
    }

    public sealed class ProjectedOsmHeader
    {
        public string SnapshotId = string.Empty;
        public string SourcePbfSha256 = string.Empty;
        public string Attribution = "© OpenStreetMap contributors (ODbL)";
        public double OriginLatitude;
        public double OriginLongitude;
        public double ScaleCorrection = 1.0;
    }

    public struct ProjectedOsmNode
    {
        public ulong Id;
        public uint Version;
        public bool InScope;
        public double Latitude;
        public double Longitude;
        public float LocalX;
        public float LocalZ;
        public LosslessOsmTag[] Tags;
    }

    public struct ProjectedOsmWay
    {
        public ulong Id;
        public uint Version;
        public bool InScope;
        public ulong[] NodeRefs;
        public LosslessOsmTag[] Tags;
    }

    public struct ProjectedOsmRelation
    {
        public ulong Id;
        public uint Version;
        public bool InScope;
        public LosslessOsmMember[] Members;
        public LosslessOsmTag[] Tags;
    }

    public sealed class ProjectedOsmDocument
    {
        public ProjectedOsmHeader Header = new ProjectedOsmHeader();
        public ProjectedOsmNode[] Nodes = Array.Empty<ProjectedOsmNode>();
        public ProjectedOsmWay[] Ways = Array.Empty<ProjectedOsmWay>();
        public ProjectedOsmRelation[] Relations = Array.Empty<ProjectedOsmRelation>();
    }

    /// <summary>
    /// Exposes multipolygon ring stitching and 2D polygon tests from <see cref="OsmGeometryStitcher"/>
    /// to downstream OSM importers without exposing internal stitcher state.
    /// </summary>
    public static class OsmMultipolygonHelper
    {
        public static List<Vector3[]> StitchRoleLoops(
            RawOsmRelation relation,
            string role,
            Dictionary<ulong, RawOsmNode> rawNodes,
            Dictionary<ulong, RawOsmWay> rawWayMap,
            HashSet<ulong> consumedWayIds)
        {
            return OsmGeometryStitcher.StitchRoleLoops(relation, role, rawNodes, rawWayMap, consumedWayIds);
        }

        public static Vector3[] ExtractPolygonRing(List<ulong> nodeRefs, Dictionary<ulong, RawOsmNode> rawNodes)
        {
            return OsmGeometryStitcher.ExtractPolygonRing(nodeRefs, rawNodes);
        }

        public static Vector3[] ExtractPolyline(List<ulong> nodeRefs, Dictionary<ulong, RawOsmNode> rawNodes)
        {
            return OsmGeometryStitcher.ExtractPolyline(nodeRefs, rawNodes);
        }

        public static float SignedAreaXZ(Vector3[] ring)
        {
            return OsmGeometryStitcher.SignedAreaXZ(ring);
        }

        public static bool IsPointInPolygonXZ(Vector3 point, Vector3[] polygon)
        {
            return OsmGeometryStitcher.IsPointInPolygonXZ(point, polygon);
        }
    }

    /// <summary>
    /// Reader and writer for the little-endian <c>"OSMP"</c> v1 pre-projected binary OSM intermediate format.
    /// Strings use a <see cref="ushort"/> UTF-8 byte-length prefix.
    /// </summary>
    public static class ProjectedOsmBinarySource
    {
        public const uint SupportedVersion = 1u;
        private static readonly byte[] HeaderMagic = { (byte)'O', (byte)'S', (byte)'M', (byte)'P' };
        private static readonly byte[] FooterMagic = { (byte)'E', (byte)'N', (byte)'D', (byte)'P' };
        private const uint MaxSaneElementCount = 25_000_000u;
        private const uint MaxSaneWayNodeRefs = 2_000_000u;
        private const uint MaxSaneRelationMembers = 500_000u;

        public static ProjectedOsmDocument ReadProjectedBinary(Stream stream)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (!stream.CanRead) throw new ArgumentException("Stream must be readable.", nameof(stream));

            byte[] scratch = new byte[65536];
            using (var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true))
            {
                try
                {
                    ReadAndVerifyMagic(reader, HeaderMagic, "OSMP header");

                    uint version = reader.ReadUInt32();
                    if (version != SupportedVersion)
                    {
                        throw new InvalidDataException($"Unsupported OSMP binary version {version}; expected {SupportedVersion}.");
                    }

                    string snapshotId = ReadUtf8String(reader, scratch);
                    string sourcePbfSha256 = ReadUtf8String(reader, scratch);
                    string attribution = ReadUtf8String(reader, scratch);
                    double originLat = reader.ReadDouble();
                    double originLon = reader.ReadDouble();
                    double scaleCorrection = reader.ReadDouble();

                    if (string.IsNullOrWhiteSpace(snapshotId) ||
                        string.Equals(snapshotId.Trim(), "unverified", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"OSMP snapshotId is missing or unverified ('{snapshotId}').");
                    }

                    if (double.IsNaN(originLat) || double.IsInfinity(originLat) || originLat < -90.0 || originLat > 90.0 ||
                        double.IsNaN(originLon) || double.IsInfinity(originLon) || originLon < -180.0 || originLon > 180.0 ||
                        double.IsNaN(scaleCorrection) || double.IsInfinity(scaleCorrection) || scaleCorrection <= 0.0)
                    {
                        throw new InvalidDataException("OSMP projection header contains invalid geodetic origin or scale correction.");
                    }

                    uint nodeCount = reader.ReadUInt32();
                    uint wayCount = reader.ReadUInt32();
                    uint relationCount = reader.ReadUInt32();

                    if (nodeCount > MaxSaneElementCount || wayCount > MaxSaneElementCount || relationCount > MaxSaneElementCount)
                    {
                        throw new InvalidDataException(
                            $"OSMP element counts exceed safety ceiling (nodes={nodeCount}, ways={wayCount}, rels={relationCount}).");
                    }

                    if (stream.CanSeek)
                    {
                        long minRemaining = (long)nodeCount * 39L + (long)wayCount * 19L + (long)relationCount * 19L + 4L;
                        if (stream.Length - stream.Position < minRemaining)
                        {
                            throw new InvalidDataException("Truncated OSMP stream: file size is smaller than declared element counts.");
                        }
                    }

                    var nodes = new ProjectedOsmNode[nodeCount];
                    for (uint i = 0; i < nodeCount; i++)
                    {
                        ulong id = reader.ReadUInt64();
                        uint elemVer = reader.ReadUInt32();
                        byte inScope = reader.ReadByte();
                        double lat = reader.ReadDouble();
                        double lon = reader.ReadDouble();
                        float localX = reader.ReadSingle();
                        float localZ = reader.ReadSingle();
                        LosslessOsmTag[] tags = ReadTags(reader, scratch);

                        nodes[i] = new ProjectedOsmNode
                        {
                            Id = id,
                            Version = elemVer,
                            InScope = inScope != 0,
                            Latitude = lat,
                            Longitude = lon,
                            LocalX = localX,
                            LocalZ = localZ,
                            Tags = tags
                        };
                    }

                    var ways = new ProjectedOsmWay[wayCount];
                    for (uint i = 0; i < wayCount; i++)
                    {
                        ulong id = reader.ReadUInt64();
                        uint elemVer = reader.ReadUInt32();
                        byte inScope = reader.ReadByte();
                        uint ndCount = reader.ReadUInt32();
                        if (ndCount > MaxSaneWayNodeRefs)
                        {
                            throw new InvalidDataException($"Way {id} declares excessive node count {ndCount}.");
                        }

                        ulong[] nds = ndCount == 0 ? Array.Empty<ulong>() : new ulong[ndCount];
                        for (uint n = 0; n < ndCount; n++)
                        {
                            nds[n] = reader.ReadUInt64();
                        }

                        LosslessOsmTag[] tags = ReadTags(reader, scratch);
                        ways[i] = new ProjectedOsmWay
                        {
                            Id = id,
                            Version = elemVer,
                            InScope = inScope != 0,
                            NodeRefs = nds,
                            Tags = tags
                        };
                    }

                    var relations = new ProjectedOsmRelation[relationCount];
                    for (uint i = 0; i < relationCount; i++)
                    {
                        ulong id = reader.ReadUInt64();
                        uint elemVer = reader.ReadUInt32();
                        byte inScope = reader.ReadByte();
                        uint memberCount = reader.ReadUInt32();
                        if (memberCount > MaxSaneRelationMembers)
                        {
                            throw new InvalidDataException($"Relation {id} declares excessive member count {memberCount}.");
                        }

                        LosslessOsmMember[] members = memberCount == 0
                            ? Array.Empty<LosslessOsmMember>()
                            : new LosslessOsmMember[memberCount];
                        for (uint m = 0; m < memberCount; m++)
                        {
                            byte rawType = reader.ReadByte();
                            OsmElementKind kind = DecodeMemberKind(rawType);
                            ulong memberRef = reader.ReadUInt64();
                            string role = ReadUtf8String(reader, scratch);
                            members[m] = new LosslessOsmMember(kind, memberRef, role);
                        }

                        LosslessOsmTag[] tags = ReadTags(reader, scratch);
                        relations[i] = new ProjectedOsmRelation
                        {
                            Id = id,
                            Version = elemVer,
                            InScope = inScope != 0,
                            Members = members,
                            Tags = tags
                        };
                    }

                    ReadAndVerifyMagic(reader, FooterMagic, "ENDP footer");

                    return new ProjectedOsmDocument
                    {
                        Header = new ProjectedOsmHeader
                        {
                            SnapshotId = snapshotId,
                            SourcePbfSha256 = sourcePbfSha256,
                            Attribution = attribution,
                            OriginLatitude = originLat,
                            OriginLongitude = originLon,
                            ScaleCorrection = scaleCorrection
                        },
                        Nodes = nodes,
                        Ways = ways,
                        Relations = relations
                    };
                }
                catch (EndOfStreamException eos)
                {
                    throw new InvalidDataException("Unexpected end of stream while reading OSMP binary.", eos);
                }
            }
        }

        public static void WriteProjectedBinary(Stream stream, ProjectedOsmDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            WriteProjectedBinary(
                stream,
                document.Header ?? new ProjectedOsmHeader(),
                document.Nodes ?? Array.Empty<ProjectedOsmNode>(),
                document.Ways ?? Array.Empty<ProjectedOsmWay>(),
                document.Relations ?? Array.Empty<ProjectedOsmRelation>());
        }

        public static void WriteProjectedBinary(
            Stream stream,
            ProjectedOsmHeader header,
            IReadOnlyList<ProjectedOsmNode> nodes,
            IReadOnlyList<ProjectedOsmWay> ways,
            IReadOnlyList<ProjectedOsmRelation> relations)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (header == null) throw new ArgumentNullException(nameof(header));

            int nodeCount = nodes != null ? nodes.Count : 0;
            int wayCount = ways != null ? ways.Count : 0;
            int relationCount = relations != null ? relations.Count : 0;

            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(HeaderMagic);
                writer.Write(SupportedVersion);
                WriteUtf8String(writer, header.SnapshotId);
                WriteUtf8String(writer, header.SourcePbfSha256);
                WriteUtf8String(writer, header.Attribution);
                writer.Write(header.OriginLatitude);
                writer.Write(header.OriginLongitude);
                writer.Write(header.ScaleCorrection);
                writer.Write((uint)nodeCount);
                writer.Write((uint)wayCount);
                writer.Write((uint)relationCount);

                for (int i = 0; i < nodeCount; i++)
                {
                    ProjectedOsmNode n = nodes[i];
                    writer.Write(n.Id);
                    writer.Write(n.Version);
                    writer.Write((byte)(n.InScope ? 1 : 0));
                    writer.Write(n.Latitude);
                    writer.Write(n.Longitude);
                    writer.Write(n.LocalX);
                    writer.Write(n.LocalZ);
                    WriteTags(writer, n.Tags);
                }

                for (int i = 0; i < wayCount; i++)
                {
                    ProjectedOsmWay w = ways[i];
                    writer.Write(w.Id);
                    writer.Write(w.Version);
                    writer.Write((byte)(w.InScope ? 1 : 0));
                    ulong[] nds = w.NodeRefs ?? Array.Empty<ulong>();
                    writer.Write((uint)nds.Length);
                    for (int k = 0; k < nds.Length; k++)
                    {
                        writer.Write(nds[k]);
                    }
                    WriteTags(writer, w.Tags);
                }

                for (int i = 0; i < relationCount; i++)
                {
                    ProjectedOsmRelation r = relations[i];
                    writer.Write(r.Id);
                    writer.Write(r.Version);
                    writer.Write((byte)(r.InScope ? 1 : 0));
                    LosslessOsmMember[] members = r.Members ?? Array.Empty<LosslessOsmMember>();
                    writer.Write((uint)members.Length);
                    for (int m = 0; m < members.Length; m++)
                    {
                        writer.Write((byte)members[m].Type);
                        writer.Write(members[m].Ref);
                        WriteUtf8String(writer, members[m].Role);
                    }
                    WriteTags(writer, r.Tags);
                }

                writer.Write(FooterMagic);
                writer.Flush();
            }
        }

        private static OsmElementKind DecodeMemberKind(byte b)
        {
            switch (b)
            {
                case 1:
                case (byte)'n':
                case (byte)'N':
                    return OsmElementKind.Node;
                case 2:
                case (byte)'w':
                case (byte)'W':
                    return OsmElementKind.Way;
                case 3:
                case (byte)'r':
                case (byte)'R':
                    return OsmElementKind.Relation;
                default:
                    throw new InvalidDataException($"Invalid relation member type byte 0x{b:X2} in OSMP stream.");
            }
        }

        private static void ReadAndVerifyMagic(BinaryReader reader, byte[] expected, string label)
        {
            byte[] actual = reader.ReadBytes(expected.Length);
            if (actual.Length != expected.Length)
            {
                throw new InvalidDataException($"Truncated {label} in OSMP stream.");
            }

            for (int i = 0; i < expected.Length; i++)
            {
                if (actual[i] != expected[i])
                {
                    throw new InvalidDataException($"Invalid {label} magic bytes in OSMP stream.");
                }
            }
        }

        private static LosslessOsmTag[] ReadTags(BinaryReader reader, byte[] scratch)
        {
            ushort count = reader.ReadUInt16();
            if (count == 0) return Array.Empty<LosslessOsmTag>();

            var tags = new LosslessOsmTag[count];
            for (int i = 0; i < count; i++)
            {
                string k = ReadUtf8String(reader, scratch);
                string v = ReadUtf8String(reader, scratch);
                tags[i] = new LosslessOsmTag(k, v);
            }
            return tags;
        }

        private static void WriteTags(BinaryWriter writer, LosslessOsmTag[] tags)
        {
            if (tags == null || tags.Length == 0)
            {
                writer.Write((ushort)0);
                return;
            }

            if (tags.Length > ushort.MaxValue)
            {
                throw new InvalidDataException($"Element tag count {tags.Length} exceeds uint16 limit.");
            }

            writer.Write((ushort)tags.Length);
            for (int i = 0; i < tags.Length; i++)
            {
                WriteUtf8String(writer, tags[i].Key);
                WriteUtf8String(writer, tags[i].Value);
            }
        }

        private static string ReadUtf8String(BinaryReader reader, byte[] scratch)
        {
            ushort byteLen = reader.ReadUInt16();
            if (byteLen == 0) return string.Empty;

            int readTotal = 0;
            while (readTotal < byteLen)
            {
                int got = reader.Read(scratch, readTotal, byteLen - readTotal);
                if (got <= 0)
                {
                    throw new InvalidDataException("Truncated UTF-8 string in OSMP stream.");
                }
                readTotal += got;
            }

            return Encoding.UTF8.GetString(scratch, 0, byteLen);
        }

        private static void WriteUtf8String(BinaryWriter writer, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                writer.Write((ushort)0);
                return;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(value);
            if (bytes.Length > ushort.MaxValue)
            {
                throw new InvalidDataException($"UTF-8 string byte length {bytes.Length} exceeds uint16 limit.");
            }

            writer.Write((ushort)bytes.Length);
            writer.Write(bytes);
        }
    }
}
