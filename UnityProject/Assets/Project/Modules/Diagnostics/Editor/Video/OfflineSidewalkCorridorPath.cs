using System;
using System.Collections.Generic;
using Project.RoadNetwork;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Diagnostics.Editor.Video
{
    /// <summary>
    /// Traces a continuous NE-bound surface (<c>Layer == 0</c>) carriageway centerline along
    /// Tran Phu -> Nguyen Trai directly from <see cref="OfflineChunkStore"/> Stream A, resamples
    /// it to uniform arc-length steps, and builds a safe wide-side <c>halfWidth(s)</c> envelope
    /// so a sidewalk-level camera glides smoothly down the right-hand sidewalk without clipping
    /// building walls on width transitions.
    /// </summary>
    internal sealed class OfflineSidewalkCorridorPath
    {
        private const float SampleStepMeters = 2.0f;
        private const float MaxLateralSlopePerMeter = 0.20f;
        private const float TangentWindowMeters = 14.0f;
        private const float SidewalkCameraOffsetBeyondAsphalt = 1.15f;
        private const float SidewalkCameraHeightMeters = 2.05f;
        private const float LookAheadMeters = 58.0f;
        private const float AnchorAheadMeters = 28.0f;

        private static readonly Vector2 NeAxis = new Vector2(0.78f, 0.62f).normalized;

        private readonly Vector3[] _positions;
        private readonly float[] _safeHalfWidths;
        private readonly float[] _rawHalfWidths;

        public float TotalLengthMeters { get; }
        public Vector3 StartCenter => _positions[0];
        public Vector3 EndCenter => _positions[_positions.Length - 1];
        public int TracedSegmentCount { get; }
        public int GapBridgeCount { get; }
        public float MinWidthMeters { get; }
        public float MaxWidthMeters { get; }

        private OfflineSidewalkCorridorPath(
            Vector3[] positions,
            float[] rawHalfWidths,
            float[] safeHalfWidths,
            float totalLengthMeters,
            int tracedSegmentCount,
            int gapBridgeCount,
            float minWidthMeters,
            float maxWidthMeters)
        {
            _positions = positions;
            _rawHalfWidths = rawHalfWidths;
            _safeHalfWidths = safeHalfWidths;
            TotalLengthMeters = totalLengthMeters;
            TracedSegmentCount = tracedSegmentCount;
            GapBridgeCount = gapBridgeCount;
            MinWidthMeters = minWidthMeters;
            MaxWidthMeters = maxWidthMeters;
        }

        public static OfflineSidewalkCorridorPath BuildNguyenTrai5km(
            OfflineChunkStore store,
            float targetLengthMeters = 5000f)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));

            // Corridor bounding box covering Tran Phu (Ha Dong) -> Nguyen Trai -> Nga Tu So -> Tay Son
            var startSeed = new Vector3(-7670.2f, 0f, -6029.1f);
            var endSeed = new Vector3(-3416.0f, 0f, -2732.7f);
            var segsById = new Dictionary<long, CanonicalRoadSegment>(1024);

            for (int cx = -32; cx <= -13; cx++)
            {
                for (int cz = -25; cz <= -10; cz++)
                {
                    var coord = new ChunkCoord(cx, cz);
                    if (!store.HasIndexedPayload(coord)) continue;

                    Vector3 chunkCenter = store.Grid.GetChunkCenter(coord);
                    if (DistancePointToSegmentXz(chunkCenter, startSeed, endSeed) > 520f) continue;

                    ChunkPayload payload = store.LoadTrafficSliceAsync(coord).GetAwaiter().GetResult();
                    if (payload?.OwnedNetwork?.Segments == null) continue;

                    var list = payload.OwnedNetwork.Segments;
                    for (int i = 0; i < list.Count; i++)
                    {
                        CanonicalRoadSegment s = list[i];
                        if (s == null || segsById.ContainsKey(s.SegmentId)) continue;
                        if (!IsCorridorCandidate(s)) continue;
                        segsById[s.SegmentId] = s;
                    }
                }
            }

            if (segsById.Count == 0)
                throw new InvalidOperationException("No NE-bound Tran Phu / Nguyen Trai Layer-0 segments found in OfflineChunkStore.");

            var candidates = new List<CanonicalRoadSegment>(segsById.Values);
            var byStartNode = new Dictionary<ulong, List<CanonicalRoadSegment>>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                CanonicalRoadSegment s = candidates[i];
                if (s.StartNodeId == 0) continue;
                if (!byStartNode.TryGetValue(s.StartNodeId, out var bucket))
                {
                    bucket = new List<CanonicalRoadSegment>(2);
                    byStartNode[s.StartNodeId] = bucket;
                }
                bucket.Add(s);
            }

            // Pick starting segment closest to Tran Phu (-7670.2, -6029.1)
            CanonicalRoadSegment startSeg = null;
            float bestStartDist = float.MaxValue;
            for (int i = 0; i < candidates.Count; i++)
            {
                CanonicalRoadSegment s = candidates[i];
                float d = DistanceXz(s.StartPosition, startSeed);
                if (d < bestStartDist)
                {
                    bestStartDist = d;
                    startSeg = s;
                }
            }

            var chain = new List<CanonicalRoadSegment>(128) { startSeg };
            var used = new HashSet<long> { startSeg.SegmentId };
            float tracedLen = ComputePolylineLengthXz(startSeg.Polyline);
            int gapBridgeCount = 0;

            while (tracedLen < targetLengthMeters + 80f)
            {
                CanonicalRoadSegment cur = chain[chain.Count - 1];
                Vector3 endPt = cur.EndPosition;
                ulong endNode = cur.EndNodeId;

                CanonicalRoadSegment next = null;
                if (endNode != 0 && byStartNode.TryGetValue(endNode, out var exactNexts))
                {
                    float bestScore = float.MinValue;
                    for (int i = 0; i < exactNexts.Count; i++)
                    {
                        CanonicalRoadSegment c = exactNexts[i];
                        if (used.Contains(c.SegmentId)) continue;
                        float align = ProjectNe(c.EndPosition) - ProjectNe(c.StartPosition);
                        float score = c.TotalWidth * 10f + align;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            next = c;
                        }
                    }
                }

                if (next == null)
                {
                    float bestScore = float.MaxValue;
                    float endProj = ProjectNe(endPt);
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        CanonicalRoadSegment c = candidates[i];
                        if (used.Contains(c.SegmentId)) continue;
                        Vector3 p0 = c.StartPosition;
                        float d = DistanceXz(p0, endPt);
                        float dp = ProjectNe(p0) - endProj;
                        if (dp >= -5f && dp <= 120f && d <= 120f)
                        {
                            float score = d - 0.15f * c.TotalWidth;
                            if (score < bestScore)
                            {
                                bestScore = score;
                                next = c;
                            }
                        }
                    }
                    if (next != null && DistanceXz(next.StartPosition, endPt) > 1.0f)
                    {
                        gapBridgeCount++;
                    }
                }

                if (next == null) break;
                float gap = DistanceXz(next.StartPosition, endPt);
                chain.Add(next);
                used.Add(next.SegmentId);
                tracedLen += gap + ComputePolylineLengthXz(next.Polyline);
            }

            // Build cumulative vertex + width polyline
            var rawPts = new List<Vector3>(512);
            var rawHalfW = new List<float>(512);
            var rawDist = new List<float>(512);
            float minW = float.MaxValue;
            float maxW = 0f;

            for (int si = 0; si < chain.Count; si++)
            {
                CanonicalRoadSegment seg = chain[si];
                float hw = Mathf.Max(3.0f, seg.TotalWidth * 0.5f);
                if (seg.TotalWidth < minW) minW = seg.TotalWidth;
                if (seg.TotalWidth > maxW) maxW = seg.TotalWidth;

                Vector3[] poly = seg.Polyline;
                for (int pi = 0; pi < poly.Length; pi++)
                {
                    Vector3 pt = new Vector3(poly[pi].x, 0f, poly[pi].z);
                    if (rawPts.Count == 0)
                    {
                        rawPts.Add(pt);
                        rawHalfW.Add(hw);
                        rawDist.Add(0f);
                    }
                    else
                    {
                        float step = DistanceXz(rawPts[rawPts.Count - 1], pt);
                        if (step < 0.05f)
                        {
                            // Keep minimum half-width at shared junction vertex so narrow side is respected
                            rawHalfW[rawHalfW.Count - 1] = Mathf.Min(rawHalfW[rawHalfW.Count - 1], hw);
                            continue;
                        }
                        rawPts.Add(pt);
                        rawHalfW.Add(hw);
                        rawDist.Add(rawDist[rawDist.Count - 1] + step);
                    }
                }
            }

            float availableLength = rawDist[rawDist.Count - 1];
            float clampedLength = Mathf.Min(targetLengthMeters, availableLength);
            int sampleCount = Mathf.Max(2, Mathf.FloorToInt(clampedLength / SampleStepMeters) + 1);
            float finalLength = (sampleCount - 1) * SampleStepMeters;

            var positions = new Vector3[sampleCount];
            var sampleRawHw = new float[sampleCount];

            int cursor = 0;
            for (int i = 0; i < sampleCount; i++)
            {
                float d = i * SampleStepMeters;
                while (cursor < rawDist.Count - 2 && rawDist[cursor + 1] < d) cursor++;
                float d0 = rawDist[cursor];
                float d1 = rawDist[cursor + 1];
                float alpha = d1 > d0 + 1e-4f ? Mathf.Clamp01((d - d0) / (d1 - d0)) : 0f;
                positions[i] = Vector3.Lerp(rawPts[cursor], rawPts[cursor + 1], alpha);
                // Segment width applies along the span [cursor -> cursor+1]
                sampleRawHw[i] = rawHalfW[cursor + 1];
            }

            // Build safe wide-side half-width envelope:
            //   1. Rate-limit upward & downward transitions strictly below sampleRawHw[i]
            //   2. Light smoothing clamped <= sampleRawHw[i] so camera NEVER clips a building on narrow sections
            float[] env = new float[sampleCount];
            Array.Copy(sampleRawHw, env, sampleCount);
            float maxDelta = SampleStepMeters * MaxLateralSlopePerMeter;

            for (int i = 1; i < sampleCount; i++)
                env[i] = Mathf.Min(env[i], env[i - 1] + maxDelta);
            for (int i = sampleCount - 2; i >= 0; i--)
                env[i] = Mathf.Min(env[i], env[i + 1] + maxDelta);

            float[] smoothHw = new float[sampleCount];
            const int smoothRadius = 3;
            for (int i = 0; i < sampleCount; i++)
            {
                int lo = Mathf.Max(0, i - smoothRadius);
                int hi = Mathf.Min(sampleCount - 1, i + smoothRadius);
                float sum = 0f;
                for (int k = lo; k <= hi; k++) sum += env[k];
                float avg = sum / (hi - lo + 1);
                smoothHw[i] = Mathf.Min(sampleRawHw[i], avg);
            }

            return new OfflineSidewalkCorridorPath(
                positions,
                sampleRawHw,
                smoothHw,
                finalLength,
                chain.Count,
                gapBridgeCount,
                minW,
                maxW);
        }

        public void EvaluateSidewalkRig(
            float normalizedT,
            out Vector3 anchorPos,
            out Vector3 camPos,
            out Vector3 lookTarget,
            out float distanceMeters,
            out float activeHalfWidth)
        {
            distanceMeters = Mathf.Clamp01(normalizedT) * TotalLengthMeters;
            SampleAt(distanceMeters, out Vector3 center, out Vector3 fwd, out activeHalfWidth);
            Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

            float anchorDist = Mathf.Min(TotalLengthMeters, distanceMeters + AnchorAheadMeters);
            SampleAt(anchorDist, out Vector3 anchorCenter, out _, out _);

            float lookDist = Mathf.Min(TotalLengthMeters, distanceMeters + LookAheadMeters);
            SampleAt(lookDist, out Vector3 aheadCenter, out Vector3 aheadFwd, out float aheadHalfW);
            Vector3 aheadRight = Vector3.Cross(Vector3.up, aheadFwd).normalized;

            anchorPos = anchorCenter;
            camPos = center + right * (activeHalfWidth + SidewalkCameraOffsetBeyondAsphalt) + Vector3.up * SidewalkCameraHeightMeters;
            lookTarget = aheadCenter + aheadRight * (aheadHalfW - 4.2f) + Vector3.up * 2.8f;
        }

        public void SampleCorridorPoint(float distMeters, out Vector3 center, out Vector3 fwd, out Vector3 right, out float safeHalfW)
        {
            SampleAt(distMeters, out center, out fwd, out safeHalfW);
            right = Vector3.Cross(Vector3.up, fwd).normalized;
        }

        private void SampleAt(float distMeters, out Vector3 pos, out Vector3 fwd, out float safeHalfW)
        {
            float clamped = Mathf.Clamp(distMeters, 0f, TotalLengthMeters);
            float fIdx = clamped / SampleStepMeters;
            int i0 = Mathf.Clamp(Mathf.FloorToInt(fIdx), 0, _positions.Length - 2);
            float alpha = Mathf.Clamp01(fIdx - i0);

            pos = Vector3.Lerp(_positions[i0], _positions[i0 + 1], alpha);
            safeHalfW = Mathf.Lerp(_safeHalfWidths[i0], _safeHalfWidths[i0 + 1], alpha);

            // Smooth tangent over ±TangentWindowMeters so heading never jitters at short OSM vertices
            float dBack = Mathf.Max(0f, clamped - TangentWindowMeters);
            float dFwd = Mathf.Min(TotalLengthMeters, clamped + TangentWindowMeters);
            Vector3 pBack = SamplePositionOnly(dBack);
            Vector3 pFwd = SamplePositionOnly(dFwd);
            Vector3 delta = pFwd - pBack;
            delta.y = 0f;
            fwd = delta.sqrMagnitude > 1e-4f ? delta.normalized : new Vector3(NeAxis.x, 0f, NeAxis.y);
        }

        private Vector3 SamplePositionOnly(float distMeters)
        {
            float clamped = Mathf.Clamp(distMeters, 0f, TotalLengthMeters);
            float fIdx = clamped / SampleStepMeters;
            int i0 = Mathf.Clamp(Mathf.FloorToInt(fIdx), 0, _positions.Length - 2);
            float alpha = Mathf.Clamp01(fIdx - i0);
            return Vector3.Lerp(_positions[i0], _positions[i0 + 1], alpha);
        }

        private static bool IsCorridorCandidate(CanonicalRoadSegment s)
        {
            if (s.Layer != 0 || s.IsBridge || s.IsTunnel) return false;
            if (s.Polyline == null || s.Polyline.Length < 2) return false;
            if (s.TotalWidth < 6.0f) return false;
            if (string.IsNullOrWhiteSpace(s.RoadName)) return false;

            string name = s.RoadName.Trim();
            bool matchName =
                string.Equals(name, "Đường Trần Phú", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Đường Nguyễn Trãi", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Phố Tây Sơn", StringComparison.OrdinalIgnoreCase);
            if (!matchName) return false;

            Vector3 a = s.StartPosition;
            Vector3 b = s.EndPosition;
            float dot = (b.x - a.x) * NeAxis.x + (b.z - a.z) * NeAxis.y;
            return dot > 0f;
        }

        private static float ProjectNe(Vector3 p) => p.x * NeAxis.x + p.z * NeAxis.y;

        private static float DistanceXz(Vector3 a, Vector3 b)
        {
            float dx = b.x - a.x;
            float dz = b.z - a.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static float ComputePolylineLengthXz(Vector3[] poly)
        {
            float len = 0f;
            for (int i = 1; i < poly.Length; i++) len += DistanceXz(poly[i - 1], poly[i]);
            return len;
        }

        private static float DistancePointToSegmentXz(Vector3 p, Vector3 a, Vector3 b)
        {
            float abx = b.x - a.x;
            float abz = b.z - a.z;
            float lenSq = abx * abx + abz * abz;
            if (lenSq < 1e-4f) return DistanceXz(p, a);
            float t = Mathf.Clamp01(((p.x - a.x) * abx + (p.z - a.z) * abz) / lenSq);
            float cx = a.x + abx * t;
            float cz = a.z + abz * t;
            float dx = p.x - cx;
            float dz = p.z - cz;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
