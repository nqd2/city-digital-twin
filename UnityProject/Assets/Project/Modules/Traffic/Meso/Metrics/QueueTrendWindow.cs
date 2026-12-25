using System;
using Unity.Mathematics;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Sliding ring-buffer accumulators for:
    /// 1) Per-movement stop-line crossing timestamps within the rolling discharge window.
    /// 2) Per-lane queue length & vehicle count OLS trend slopes (growing vs draining).
    /// </summary>
    internal sealed class QueueTrendWindow
    {
        private readonly int _laneCount;
        private readonly int _movementCount;
        private readonly float _trendWindowSec;
        private readonly float _trendSampleIntervalSec;
        private readonly int _crossingRingCap;
        private readonly int _trendRingCap;

        // Per-movement crossing event timestamp ring buffer
        private readonly double[] _crossingTimestamps;
        private readonly int[] _crossingHead;
        private readonly int[] _crossingCount;

        // Per-lane queue trend sample ring buffer
        private readonly float[] _laneQueueLenTrend;
        private readonly float[] _laneQueueCountTrend;
        private readonly double[] _laneLastSampleTime;
        private readonly double[] _trendTimes;
        private readonly float[] _trendQueueLens;
        private readonly int[] _trendQueueCounts;
        private readonly int[] _trendHead;
        private readonly int[] _trendCount;

        public QueueTrendWindow(
            int laneCount,
            int movementCount,
            float trendWindowSec,
            float trendSampleIntervalSec,
            int crossingRingCap,
            int trendRingCap)
        {
            _laneCount = laneCount;
            _movementCount = movementCount;
            _trendWindowSec = trendWindowSec;
            _trendSampleIntervalSec = trendSampleIntervalSec;
            _crossingRingCap = crossingRingCap;
            _trendRingCap = trendRingCap;

            if (laneCount == 0 && movementCount == 0)
            {
                _crossingTimestamps = Array.Empty<double>();
                _crossingHead = Array.Empty<int>();
                _crossingCount = Array.Empty<int>();
                _laneQueueLenTrend = Array.Empty<float>();
                _laneQueueCountTrend = Array.Empty<float>();
                _laneLastSampleTime = Array.Empty<double>();
                _trendTimes = Array.Empty<double>();
                _trendQueueLens = Array.Empty<float>();
                _trendQueueCounts = Array.Empty<int>();
                _trendHead = Array.Empty<int>();
                _trendCount = Array.Empty<int>();
                return;
            }

            _crossingTimestamps = new double[math.max(1, movementCount) * crossingRingCap];
            _crossingHead = new int[movementCount];
            _crossingCount = new int[movementCount];

            _laneQueueLenTrend = new float[laneCount];
            _laneQueueCountTrend = new float[laneCount];
            _laneLastSampleTime = new double[laneCount];
            for (int l = 0; l < laneCount; l++)
                _laneLastSampleTime[l] = double.NegativeInfinity;

            _trendTimes = new double[math.max(1, laneCount) * trendRingCap];
            _trendQueueLens = new float[math.max(1, laneCount) * trendRingCap];
            _trendQueueCounts = new int[math.max(1, laneCount) * trendRingCap];
            _trendHead = new int[laneCount];
            _trendCount = new int[laneCount];
        }

        public void Reset()
        {
            Array.Clear(_crossingHead, 0, _crossingHead.Length);
            Array.Clear(_crossingCount, 0, _crossingCount.Length);
            Array.Clear(_laneQueueLenTrend, 0, _laneQueueLenTrend.Length);
            Array.Clear(_laneQueueCountTrend, 0, _laneQueueCountTrend.Length);
            Array.Clear(_trendHead, 0, _trendHead.Length);
            Array.Clear(_trendCount, 0, _trendCount.Length);

            for (int l = 0; l < _laneCount; l++)
                _laneLastSampleTime[l] = double.NegativeInfinity;
        }

        public void RecordCrossing(int transitionIndex, double simTimeSec)
        {
            if ((uint)transitionIndex >= (uint)_movementCount)
                return;

            int baseOffset = transitionIndex * _crossingRingCap;
            int head = _crossingHead[transitionIndex];
            _crossingTimestamps[baseOffset + head] = simTimeSec;
            _crossingHead[transitionIndex] = (head + 1) % _crossingRingCap;
            if (_crossingCount[transitionIndex] < _crossingRingCap)
                _crossingCount[transitionIndex]++;
        }

        public int CountCrossingsInWindow(int transitionIndex, double windowStart, double now)
        {
            if ((uint)transitionIndex >= (uint)_movementCount)
                return 0;

            int count = _crossingCount[transitionIndex];
            if (count == 0)
                return 0;

            int baseOffset = transitionIndex * _crossingRingCap;
            int head = _crossingHead[transitionIndex];
            int result = 0;

            for (int i = 0; i < count; i++)
            {
                int slot = (head - 1 - i + _crossingRingCap) % _crossingRingCap;
                double ts = _crossingTimestamps[baseOffset + slot];
                if (ts < windowStart)
                    break; // Ring is chronologically ordered when timestamps are monotonic
                if (ts <= now + 1e-6)
                    result++;
            }

            return result;
        }

        public void UpdateLaneTrend(int laneIndex, double simTimeSec, float queueLen, int queueCount)
        {
            if ((uint)laneIndex >= (uint)_laneCount)
                return;

            if (simTimeSec - _laneLastSampleTime[laneIndex] >= _trendSampleIntervalSec - 1e-6)
            {
                RecordLaneTrendSample(laneIndex, simTimeSec, queueLen, queueCount);
                _laneLastSampleTime[laneIndex] = simTimeSec;
            }

            ComputeLaneQueueTrends(laneIndex, simTimeSec, out float lenSlope, out float cntSlope);
            _laneQueueLenTrend[laneIndex] = lenSlope;
            _laneQueueCountTrend[laneIndex] = cntSlope;
        }

        public float GetLaneQueueLengthTrendMps(int laneIndex)
        {
            if ((uint)laneIndex >= (uint)_laneQueueLenTrend.Length)
                return 0f;
            return _laneQueueLenTrend[laneIndex];
        }

        public float GetLaneQueueCountTrendVehPerSec(int laneIndex)
        {
            if ((uint)laneIndex >= (uint)_laneQueueCountTrend.Length)
                return 0f;
            return _laneQueueCountTrend[laneIndex];
        }

        private void RecordLaneTrendSample(int laneIndex, double simTimeSec, float queueLen, int queueCount)
        {
            int baseOffset = laneIndex * _trendRingCap;
            int head = _trendHead[laneIndex];
            _trendTimes[baseOffset + head] = simTimeSec;
            _trendQueueLens[baseOffset + head] = queueLen;
            _trendQueueCounts[baseOffset + head] = queueCount;
            _trendHead[laneIndex] = (head + 1) % _trendRingCap;
            if (_trendCount[laneIndex] < _trendRingCap)
                _trendCount[laneIndex]++;
        }

        private void ComputeLaneQueueTrends(int laneIndex, double now, out float lenSlopeMps, out float countSlopeVehPerSec)
        {
            int count = _trendCount[laneIndex];
            if (count < 2)
            {
                lenSlopeMps = 0f;
                countSlopeVehPerSec = 0f;
                return;
            }

            double windowStart = now - _trendWindowSec;
            int baseOffset = laneIndex * _trendRingCap;
            int head = _trendHead[laneIndex];

            int n = 0;
            double sumT = 0.0;
            double sumL = 0.0;
            double sumC = 0.0;
            double sumTT = 0.0;
            double sumTL = 0.0;
            double sumTC = 0.0;

            for (int i = 0; i < count; i++)
            {
                int slot = (head - 1 - i + _trendRingCap) % _trendRingCap;
                double t = _trendTimes[baseOffset + slot];
                if (t < windowStart)
                    break;

                double dt = t - now; // Negative offsets near 0 for numerical stability
                double lVal = _trendQueueLens[baseOffset + slot];
                double cVal = _trendQueueCounts[baseOffset + slot];

                n++;
                sumT += dt;
                sumL += lVal;
                sumC += cVal;
                sumTT += dt * dt;
                sumTL += dt * lVal;
                sumTC += dt * cVal;
            }

            if (n < 2)
            {
                lenSlopeMps = 0f;
                countSlopeVehPerSec = 0f;
                return;
            }

            double denom = n * sumTT - sumT * sumT;
            if (denom <= 1e-8)
            {
                lenSlopeMps = 0f;
                countSlopeVehPerSec = 0f;
                return;
            }

            lenSlopeMps = (float)((n * sumTL - sumT * sumL) / denom);
            countSlopeVehPerSec = (float)((n * sumTC - sumT * sumC) / denom);
        }
    }
}
