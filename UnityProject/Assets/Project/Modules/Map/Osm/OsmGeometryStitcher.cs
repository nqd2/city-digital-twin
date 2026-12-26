using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Map.Osm
{
    /// <summary>
    /// Stitches OSM multipolygon way chains into closed polygon rings and provides 2D XZ polygon helpers.
    /// </summary>
    internal static class OsmGeometryStitcher
    {
        public static List<Vector3[]> StitchRoleLoops(
            RawOsmRelation rel,
            string role,
            Dictionary<ulong, RawOsmNode> rawNodes,
            Dictionary<ulong, RawOsmWay> rawWayMap,
            HashSet<ulong> consumedWayIds)
        {
            var loops = new List<Vector3[]>();
            var openChains = new List<List<ulong>>();

            foreach (var m in rel.Members)
            {
                if (m.Type != "way") continue;
                bool match = string.Equals(m.Role, role, StringComparison.OrdinalIgnoreCase)
                    || (role == "outer" && string.IsNullOrEmpty(m.Role));
                if (!match) continue;

                if (!rawWayMap.TryGetValue(m.Ref, out var way) || way.NodeRefs == null || way.NodeRefs.Count < 2)
                    continue;

                consumedWayIds?.Add(way.Id);

                if (way.NodeRefs.Count >= 4 && way.NodeRefs[0] == way.NodeRefs[way.NodeRefs.Count - 1])
                {
                    var ring = ExtractPolygonRing(way.NodeRefs, rawNodes);
                    if (ring != null && Mathf.Abs(SignedAreaXZ(ring)) >= 2.0f)
                        loops.Add(ring);
                }
                else
                {
                    openChains.Add(new List<ulong>(way.NodeRefs));
                }
            }

            // Stitch open node-id chains end-to-end into closed polygon loops
            while (openChains.Count > 0)
            {
                var cur = openChains[0];
                openChains.RemoveAt(0);

                bool extended = true;
                while (extended && cur.Count >= 2 && cur[0] != cur[cur.Count - 1])
                {
                    extended = false;
                    ulong head = cur[0];
                    ulong tail = cur[cur.Count - 1];

                    for (int i = 0; i < openChains.Count; i++)
                    {
                        var cand = openChains[i];
                        ulong cHead = cand[0];
                        ulong cTail = cand[cand.Count - 1];

                        if (cHead == tail)
                        {
                            for (int k = 1; k < cand.Count; k++) cur.Add(cand[k]);
                            openChains.RemoveAt(i);
                            extended = true;
                            break;
                        }
                        if (cTail == tail)
                        {
                            for (int k = cand.Count - 2; k >= 0; k--) cur.Add(cand[k]);
                            openChains.RemoveAt(i);
                            extended = true;
                            break;
                        }
                        if (cTail == head)
                        {
                            var prefix = new List<ulong>(cand.Count - 1 + cur.Count);
                            for (int k = 0; k < cand.Count - 1; k++) prefix.Add(cand[k]);
                            prefix.AddRange(cur);
                            cur = prefix;
                            openChains.RemoveAt(i);
                            extended = true;
                            break;
                        }
                        if (cHead == head)
                        {
                            var prefix = new List<ulong>(cand.Count - 1 + cur.Count);
                            for (int k = cand.Count - 1; k >= 1; k--) prefix.Add(cand[k]);
                            prefix.AddRange(cur);
                            cur = prefix;
                            openChains.RemoveAt(i);
                            extended = true;
                            break;
                        }
                    }
                }

                if (cur.Count >= 3)
                {
                    var ring = ExtractPolygonRing(cur, rawNodes);
                    if (ring != null && Mathf.Abs(SignedAreaXZ(ring)) >= 2.0f)
                        loops.Add(ring);
                }
            }

            return loops;
        }

        public static Vector3[] ExtractPolygonRing(List<ulong> nodeRefs, Dictionary<ulong, RawOsmNode> rawNodes)
        {
            var pts = new List<Vector3>(nodeRefs.Count);
            foreach (var refId in nodeRefs)
            {
                if (rawNodes.TryGetValue(refId, out var node))
                {
                    Vector3 p = node.LocalPosition;
                    if (pts.Count == 0 || Vector3.Distance(pts[pts.Count - 1], p) > 0.08f)
                    {
                        pts.Add(p);
                    }
                }
            }
            if (pts.Count > 3 && Vector3.Distance(pts[0], pts[pts.Count - 1]) < 0.12f)
            {
                pts.RemoveAt(pts.Count - 1);
            }
            return pts.Count >= 3 ? pts.ToArray() : null;
        }

        public static Vector3[] ExtractPolyline(List<ulong> nodeRefs, Dictionary<ulong, RawOsmNode> rawNodes)
        {
            var pts = new List<Vector3>(nodeRefs.Count);
            foreach (var refId in nodeRefs)
            {
                if (rawNodes.TryGetValue(refId, out var node))
                {
                    Vector3 p = node.LocalPosition;
                    if (pts.Count == 0 || Vector3.Distance(pts[pts.Count - 1], p) > 0.08f)
                    {
                        pts.Add(p);
                    }
                }
            }
            return pts.Count >= 2 ? pts.ToArray() : null;
        }

        public static float SignedAreaXZ(Vector3[] ring)
        {
            if (ring == null || ring.Length < 3) return 0f;
            double sum = 0.0;
            for (int i = 0; i < ring.Length; i++)
            {
                Vector3 a = ring[i];
                Vector3 b = ring[(i + 1) % ring.Length];
                sum += (double)a.x * b.z - (double)b.x * a.z;
            }
            return (float)(0.5 * sum);
        }

        public static bool IsPointInPolygonXZ(Vector3 p, Vector3[] poly)
        {
            if (poly == null || poly.Length < 3) return false;
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                if (((poly[i].z > p.z) != (poly[j].z > p.z)) &&
                    (p.x < (poly[j].x - poly[i].x) * (p.z - poly[i].z) / ((poly[j].z - poly[i].z) + 1e-6f) + poly[i].x))
                {
                    inside = !inside;
                }
            }
            return inside;
        }
    }
}
