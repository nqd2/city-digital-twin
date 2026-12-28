using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Project.Geometry.Core.Common;
using Project.Import.Osm;
using Project.Map.Osm;

namespace Project.Diagnostics.Editor
{
    [Serializable]
    public sealed class BatchCoverageSummary
    {
        public string BatchName = string.Empty;
        public int Count;
        public int DedicatedMeshCount;
        public int ReusedExistingCount;
        public int AttachedToParentCount;
        public int TechnicalToggleCount;
        public int SkippedNonFeatureCount;
    }

    [Serializable]
    public sealed class ClassCountEntry
    {
        public string ModelKind = string.Empty;
        public string Batch = string.Empty;
        public int Count;
    }

    [Serializable]
    public sealed class UnknownFeatureSample
    {
        public string OsmKind = string.Empty;
        public ulong OsmId;
        public string RawTagKeys = string.Empty;
        public string Reason = string.Empty;
    }

    [Serializable]
    public sealed class FeatureCoverageReport
    {
        public int TotalFeatures;
        public int RecognizedPhysicalClasses;
        public int DedicatedModelsCovered;
        public int ReusedExistingMeshCount;
        public int AttachedToParentCount;
        public int UnrecognizedTechnicalCount;
        public int TechnicalLayerCount;
        public int SkippedNonFeatureCount;
        public int SilentlyDroppedCount;
        public double TraceabilityCoveragePercent;

        public List<BatchCoverageSummary> Batches = new List<BatchCoverageSummary>();
        public List<ClassCountEntry> ClassCounts = new List<ClassCountEntry>();
        public List<UnknownFeatureSample> UnknownSamples = new List<UnknownFeatureSample>();
    }

    /// <summary>
    /// Editor diagnostic auditing Milestone H2 (H2a–H2d + TechnicalLayer) feature classification
    /// and trace coverage, proving zero silent drops and 100% traceability.
    /// </summary>
    public static class FeatureCoverageAudit
    {
        public const int MaxUnknownSamples = 64;

        public static FeatureCoverageReport AuditRawFeatures(IReadOnlyList<LosslessOsmFeatureRecord> records)
        {
            var report = new FeatureCoverageReport();
            if (records == null || records.Count == 0)
            {
                report.TraceabilityCoveragePercent = 100.0;
                return report;
            }

            var batchMap = new Dictionary<FeatureBatch, BatchCoverageSummary>();
            var classMap = new Dictionary<FeatureModelKind, (FeatureBatch Batch, int Count)>();
            var recognizedKinds = new HashSet<FeatureModelKind>();
            int accountedCount = 0;

            for (int i = 0; i < records.Count; i++)
            {
                LosslessOsmFeatureRecord rec = records[i];
                if (rec == null) continue;

                report.TotalFeatures++;
                ClassifiedFeature classified = FeatureClassification.Classify(rec);
                if (classified == null)
                {
                    report.SilentlyDroppedCount++;
                    continue;
                }

                accountedCount++;
                if (!batchMap.TryGetValue(classified.Batch, out BatchCoverageSummary bSum))
                {
                    bSum = new BatchCoverageSummary { BatchName = classified.Batch.ToString() };
                    batchMap[classified.Batch] = bSum;
                }

                bSum.Count++;
                switch (classified.RepresentationKind)
                {
                    case FeatureRepresentationKind.DedicatedMesh:
                        bSum.DedicatedMeshCount++;
                        report.DedicatedModelsCovered++;
                        if (classified.Batch != FeatureBatch.TechnicalLayer && classified.ModelKind != FeatureModelKind.None)
                        {
                            recognizedKinds.Add(classified.ModelKind);
                        }
                        break;
                    case FeatureRepresentationKind.ReusedExistingMesh:
                        bSum.ReusedExistingCount++;
                        report.ReusedExistingMeshCount++;
                        if (classified.ModelKind != FeatureModelKind.None) recognizedKinds.Add(classified.ModelKind);
                        break;
                    case FeatureRepresentationKind.AttachedToParent:
                        bSum.AttachedToParentCount++;
                        report.AttachedToParentCount++;
                        if (classified.ModelKind != FeatureModelKind.None) recognizedKinds.Add(classified.ModelKind);
                        break;
                    case FeatureRepresentationKind.TechnicalToggleLayer:
                        bSum.TechnicalToggleCount++;
                        report.TechnicalLayerCount++;
                        if (classified.ModelKind == FeatureModelKind.UnknownTechnical)
                        {
                            report.UnrecognizedTechnicalCount++;
                            if (report.UnknownSamples.Count < MaxUnknownSamples)
                            {
                                report.UnknownSamples.Add(new UnknownFeatureSample
                                {
                                    OsmKind = classified.OsmKind.ToString(),
                                    OsmId = classified.OsmId,
                                    RawTagKeys = classified.RawTagKeys,
                                    Reason = classified.Reason
                                });
                            }
                        }
                        break;
                    case FeatureRepresentationKind.SkippedNonFeature:
                        bSum.SkippedNonFeatureCount++;
                        report.SkippedNonFeatureCount++;
                        break;
                }

                if (classMap.TryGetValue(classified.ModelKind, out var existing))
                {
                    classMap[classified.ModelKind] = (existing.Batch, existing.Count + 1);
                }
                else
                {
                    classMap[classified.ModelKind] = (classified.Batch, 1);
                }
            }

            report.RecognizedPhysicalClasses = recognizedKinds.Count;
            report.SilentlyDroppedCount = report.TotalFeatures - accountedCount;
            report.TraceabilityCoveragePercent = report.TotalFeatures == 0
                ? 100.0
                : (accountedCount * 100.0) / report.TotalFeatures;

            foreach (FeatureBatch b in Enum.GetValues(typeof(FeatureBatch)))
            {
                if (batchMap.TryGetValue(b, out BatchCoverageSummary s))
                {
                    report.Batches.Add(s);
                }
            }

            foreach (var kv in classMap)
            {
                report.ClassCounts.Add(new ClassCountEntry
                {
                    ModelKind = kv.Key.ToString(),
                    Batch = kv.Value.Batch.ToString(),
                    Count = kv.Value.Count
                });
            }
            report.ClassCounts.Sort((a, b) => b.Count.CompareTo(a.Count));
            return report;
        }

        public static FeatureCoverageReport AuditTraces(
            IReadOnlyList<FeatureTraceEntry> traces,
            int expectedTotalInputCount = -1)
        {
            var report = new FeatureCoverageReport();
            if (traces == null)
            {
                report.TotalFeatures = Math.Max(0, expectedTotalInputCount);
                report.SilentlyDroppedCount = report.TotalFeatures;
                report.TraceabilityCoveragePercent = report.TotalFeatures == 0 ? 100.0 : 0.0;
                return report;
            }

            int total = expectedTotalInputCount >= 0 ? expectedTotalInputCount : traces.Count;
            report.TotalFeatures = total;
            var recognizedKinds = new HashSet<string>(StringComparer.Ordinal);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int i = 0; i < traces.Count; i++)
            {
                FeatureTraceEntry t = traces[i];
                if (t == null) continue;

                string key = t.ModelKindName ?? string.Empty;
                counts.TryGetValue(key, out int prev);
                counts[key] = prev + 1;

                switch (t.RepresentationKind)
                {
                    case FeatureRepresentationType.DedicatedMesh:
                        report.DedicatedModelsCovered++;
                        recognizedKinds.Add(key);
                        break;
                    case FeatureRepresentationType.ReusedExistingMesh:
                        report.ReusedExistingMeshCount++;
                        recognizedKinds.Add(key);
                        break;
                    case FeatureRepresentationType.AttachedToParent:
                        report.AttachedToParentCount++;
                        recognizedKinds.Add(key);
                        break;
                    case FeatureRepresentationType.TechnicalToggleLayer:
                        report.TechnicalLayerCount++;
                        if (string.Equals(key, nameof(FeatureModelType.UnknownTechnical), StringComparison.Ordinal))
                        {
                            report.UnrecognizedTechnicalCount++;
                            if (report.UnknownSamples.Count < MaxUnknownSamples)
                            {
                                report.UnknownSamples.Add(new UnknownFeatureSample
                                {
                                    OsmKind = t.OsmKind,
                                    OsmId = t.OsmId,
                                    RawTagKeys = string.Empty,
                                    Reason = t.Reason
                                });
                            }
                        }
                        break;
                    case FeatureRepresentationType.SkippedNonFeature:
                        report.SkippedNonFeatureCount++;
                        break;
                }
            }

            report.RecognizedPhysicalClasses = recognizedKinds.Count;
            report.SilentlyDroppedCount = Math.Max(0, total - traces.Count);
            report.TraceabilityCoveragePercent = total == 0 ? 100.0 : (Math.Min(total, traces.Count) * 100.0) / total;

            foreach (var kv in counts)
            {
                report.ClassCounts.Add(new ClassCountEntry
                {
                    ModelKind = kv.Key,
                    Batch = string.Empty,
                    Count = kv.Value
                });
            }
            report.ClassCounts.Sort((a, b) => b.Count.CompareTo(a.Count));
            return report;
        }

        public static void WriteReportJson(FeatureCoverageReport report, string path)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Output path must not be empty.", nameof(path));

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = UnityEngine.JsonUtility.ToJson(report, prettyPrint: true);
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }
    }
}
