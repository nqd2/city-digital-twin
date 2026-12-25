using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using BrainFrameWork;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// Immutable per-scope telemetry summary produced by BrainDecisionTelemetry.
    /// </summary>
    public sealed class ScopeTelemetrySnapshot
    {
        public string ScopeId { get; }
        public long TotalSteps { get; }
        public long ErrorCount { get; }
        public long FallbackCount { get; }
        public long SkipCount { get; }
        public double TotalLatencyMs { get; }
        public double MaxLatencyMs { get; }
        public double MeanLatencyMs => TotalSteps > 0 ? TotalLatencyMs / TotalSteps : 0.0;

        public ScopeTelemetrySnapshot(
            string scopeId,
            long totalSteps,
            long errorCount,
            long fallbackCount,
            long skipCount,
            double totalLatencyMs,
            double maxLatencyMs)
        {
            ScopeId = scopeId;
            TotalSteps = totalSteps;
            ErrorCount = errorCount;
            FallbackCount = fallbackCount;
            SkipCount = skipCount;
            TotalLatencyMs = totalLatencyMs;
            MaxLatencyMs = maxLatencyMs;
        }
    }

    /// <summary>
    /// Thread-safe fleet-level telemetry aggregator for BrainFramework decisions,
    /// tracking step counts, fallbacks, skips, per-brain selection frequency,
    /// SelectorReads + BrainReads query audit counts, and latency statistics.
    /// </summary>
    public sealed class BrainDecisionTelemetry
    {
        private sealed class MutableScopeStats
        {
            public long TotalSteps;
            public long ErrorCount;
            public long FallbackCount;
            public long SkipCount;
            public double TotalLatencyMs;
            public double MaxLatencyMs;
        }

        private readonly object _sync = new object();
        private readonly Dictionary<string, MutableScopeStats> _scopeStats =
            new Dictionary<string, MutableScopeStats>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _brainSelectionCounts =
            new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _queryReadCounts =
            new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _selectorReadCounts =
            new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _brainReadCounts =
            new Dictionary<string, long>(StringComparer.Ordinal);

        private long _totalSteps;
        private long _totalErrors;
        private long _totalFallbacks;
        private long _totalSkips;
        private double _totalLatencyMs;
        private double _maxLatencyMs;

        public long TotalSteps
        {
            get { lock (_sync) { return _totalSteps; } }
        }

        public long TotalErrors
        {
            get { lock (_sync) { return _totalErrors; } }
        }

        public long TotalFallbacks
        {
            get { lock (_sync) { return _totalFallbacks; } }
        }

        public long TotalSkips
        {
            get { lock (_sync) { return _totalSkips; } }
        }

        public double TotalLatencyMs
        {
            get { lock (_sync) { return _totalLatencyMs; } }
        }

        public double MaxLatencyMs
        {
            get { lock (_sync) { return _maxLatencyMs; } }
        }

        public double MeanLatencyMs
        {
            get
            {
                lock (_sync)
                {
                    return _totalSteps > 0 ? _totalLatencyMs / _totalSteps : 0.0;
                }
            }
        }

        public IReadOnlyDictionary<string, long> BrainSelectionCounts
        {
            get
            {
                lock (_sync)
                {
                    return new ReadOnlyDictionary<string, long>(
                        new Dictionary<string, long>(_brainSelectionCounts, StringComparer.Ordinal));
                }
            }
        }

        public IReadOnlyDictionary<string, long> QueryReadCounts
        {
            get
            {
                lock (_sync)
                {
                    return new ReadOnlyDictionary<string, long>(
                        new Dictionary<string, long>(_queryReadCounts, StringComparer.Ordinal));
                }
            }
        }

        public IReadOnlyDictionary<string, long> SelectorQueryReadCounts
        {
            get
            {
                lock (_sync)
                {
                    return new ReadOnlyDictionary<string, long>(
                        new Dictionary<string, long>(_selectorReadCounts, StringComparer.Ordinal));
                }
            }
        }

        public IReadOnlyDictionary<string, long> BrainQueryReadCounts
        {
            get
            {
                lock (_sync)
                {
                    return new ReadOnlyDictionary<string, long>(
                        new Dictionary<string, long>(_brainReadCounts, StringComparer.Ordinal));
                }
            }
        }

        public IReadOnlyDictionary<string, ScopeTelemetrySnapshot> ScopeStats
        {
            get
            {
                lock (_sync)
                {
                    var copy = new Dictionary<string, ScopeTelemetrySnapshot>(_scopeStats.Count, StringComparer.Ordinal);
                    foreach (KeyValuePair<string, MutableScopeStats> kv in _scopeStats)
                    {
                        MutableScopeStats s = kv.Value;
                        copy[kv.Key] = new ScopeTelemetrySnapshot(
                            kv.Key,
                            s.TotalSteps,
                            s.ErrorCount,
                            s.FallbackCount,
                            s.SkipCount,
                            s.TotalLatencyMs,
                            s.MaxLatencyMs);
                    }

                    return new ReadOnlyDictionary<string, ScopeTelemetrySnapshot>(copy);
                }
            }
        }

        public void Record<TResult>(SafeBrainStepOutcome<TResult> outcome)
        {
            if (outcome == null)
                return;

            string scopeId = !string.IsNullOrWhiteSpace(outcome.ScopeId)
                ? outcome.ScopeId
                : (outcome.Report != null && !string.IsNullOrWhiteSpace(outcome.Report.ScopeId)
                    ? outcome.Report.ScopeId
                    : "unknown");

            Record(scopeId, outcome);
        }

        public void Record<TResult>(string scopeId, SafeBrainStepOutcome<TResult> outcome)
        {
            if (outcome == null)
                return;

            string key = string.IsNullOrWhiteSpace(scopeId) ? "unknown" : scopeId;
            double latencyMs = outcome.ElapsedMs >= 0.0 ? outcome.ElapsedMs : 0.0;

            lock (_sync)
            {
                _totalSteps++;
                _totalLatencyMs += latencyMs;
                if (latencyMs > _maxLatencyMs)
                    _maxLatencyMs = latencyMs;

                if (!outcome.Succeeded || outcome.Exception != null)
                    _totalErrors++;
                if (outcome.UsedFallback)
                    _totalFallbacks++;
                if (outcome.WasSkippedBySelector)
                    _totalSkips++;

                if (!_scopeStats.TryGetValue(key, out MutableScopeStats scope))
                {
                    scope = new MutableScopeStats();
                    _scopeStats.Add(key, scope);
                }

                scope.TotalSteps++;
                scope.TotalLatencyMs += latencyMs;
                if (latencyMs > scope.MaxLatencyMs)
                    scope.MaxLatencyMs = latencyMs;

                if (!outcome.Succeeded || outcome.Exception != null)
                    scope.ErrorCount++;
                if (outcome.UsedFallback)
                    scope.FallbackCount++;
                if (outcome.WasSkippedBySelector)
                    scope.SkipCount++;

                BrainReport<TResult> report = outcome.Report;
                if (report != null)
                {
                    if (!string.IsNullOrEmpty(report.BrainId))
                    {
                        IncrementCounter(_brainSelectionCounts, report.BrainId);
                    }

                    if (report.SelectorReads != null)
                    {
                        for (int i = 0; i < report.SelectorReads.Count; i++)
                        {
                            string queryId = report.SelectorReads[i];
                            if (!string.IsNullOrEmpty(queryId))
                            {
                                IncrementCounter(_selectorReadCounts, queryId);
                                IncrementCounter(_queryReadCounts, queryId);
                            }
                        }
                    }

                    if (report.BrainReads != null)
                    {
                        for (int i = 0; i < report.BrainReads.Count; i++)
                        {
                            string queryId = report.BrainReads[i];
                            if (!string.IsNullOrEmpty(queryId))
                            {
                                IncrementCounter(_brainReadCounts, queryId);
                                IncrementCounter(_queryReadCounts, queryId);
                            }
                        }
                    }
                }
            }
        }

        public long GetBrainSelectionCount(string brainId)
        {
            if (string.IsNullOrEmpty(brainId))
                return 0L;

            lock (_sync)
            {
                return _brainSelectionCounts.TryGetValue(brainId, out long count) ? count : 0L;
            }
        }

        public long GetQueryReadCount(string queryId)
        {
            if (string.IsNullOrEmpty(queryId))
                return 0L;

            lock (_sync)
            {
                return _queryReadCounts.TryGetValue(queryId, out long count) ? count : 0L;
            }
        }

        public void Reset()
        {
            lock (_sync)
            {
                _totalSteps = 0L;
                _totalErrors = 0L;
                _totalFallbacks = 0L;
                _totalSkips = 0L;
                _totalLatencyMs = 0.0;
                _maxLatencyMs = 0.0;
                _scopeStats.Clear();
                _brainSelectionCounts.Clear();
                _queryReadCounts.Clear();
                _selectorReadCounts.Clear();
                _brainReadCounts.Clear();
            }
        }

        public string BuildSummaryString()
        {
            lock (_sync)
            {
                double meanMs = _totalSteps > 0 ? _totalLatencyMs / _totalSteps : 0.0;
                var sb = new StringBuilder(256);
                sb.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "BrainDecisionTelemetry: Steps={0}, Errors={1}, Fallbacks={2}, Skips={3}, LatencyMean={4:F3}ms, LatencyMax={5:F3}ms",
                    _totalSteps,
                    _totalErrors,
                    _totalFallbacks,
                    _totalSkips,
                    meanMs,
                    _maxLatencyMs);

                if (_scopeStats.Count > 0)
                {
                    sb.Append(" | Scopes=[");
                    bool first = true;
                    foreach (KeyValuePair<string, MutableScopeStats> kv in _scopeStats)
                    {
                        if (!first) sb.Append(", ");
                        first = false;
                        MutableScopeStats s = kv.Value;
                        sb.AppendFormat(
                            CultureInfo.InvariantCulture,
                            "{0}:{1}(err={2},skip={3})",
                            kv.Key,
                            s.TotalSteps,
                            s.ErrorCount,
                            s.SkipCount);
                    }
                    sb.Append("]");
                }

                if (_brainSelectionCounts.Count > 0)
                {
                    sb.Append(" | Brains=[");
                    bool first = true;
                    foreach (KeyValuePair<string, long> kv in _brainSelectionCounts)
                    {
                        if (!first) sb.Append(", ");
                        first = false;
                        sb.AppendFormat(CultureInfo.InvariantCulture, "{0}:{1}", kv.Key, kv.Value);
                    }
                    sb.Append("]");
                }

                if (_queryReadCounts.Count > 0)
                {
                    sb.Append(" | Queries=[");
                    bool first = true;
                    foreach (KeyValuePair<string, long> kv in _queryReadCounts)
                    {
                        if (!first) sb.Append(", ");
                        first = false;
                        sb.AppendFormat(CultureInfo.InvariantCulture, "{0}:{1}", kv.Key, kv.Value);
                    }
                    sb.Append("]");
                }

                return sb.ToString();
            }
        }

        private static void IncrementCounter(Dictionary<string, long> dict, string key)
        {
            if (dict.TryGetValue(key, out long current))
            {
                dict[key] = current + 1L;
            }
            else
            {
                dict[key] = 1L;
            }
        }
    }
}
