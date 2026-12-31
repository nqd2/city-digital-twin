using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Project.Traffic;
using Project.TrafficAI.BrainAdapter;
using UnityEngine;
using BrainDemoReport = Project.Diagnostics.Editor.TrafficBrainVideoRecorder.BrainDemoReport;
using NamedCount = Project.Diagnostics.Editor.TrafficBrainVideoRecorder.NamedCount;

namespace Project.Diagnostics.Editor
{
    internal sealed class BrainDemoReportBuilder
    {
        private readonly TrafficSimulationMetrics initial;
        private readonly int tripsAtStart;
        private double sumStepMs;
        private double sumSpeedKmh;
        private long speedSampleCount;
        private int minActive = int.MaxValue;
        private int peakActive;
        private int finalActive;

        internal BrainDemoReportBuilder(TrafficSimulationMetrics initial, int tripsAtStart)
        {
            this.initial = initial;
            this.tripsAtStart = tripsAtStart;
        }

        internal void ObserveVehicleSpeed(float speedKmh)
        {
            sumSpeedKmh += speedKmh;
            speedSampleCount++;
        }

        internal void ObserveFrame(int activeCount, float stepDurationMs)
        {
            sumStepMs += stepDurationMs;
            minActive = Math.Min(minActive, activeCount);
            peakActive = Math.Max(peakActive, activeCount);
            finalActive = activeCount;
        }

        internal BrainDemoReport Build(BrainVideoPresetConfig preset, TrafficGraphData graph, float reqRadius,
            TrafficSimulationMetrics final, BrainDecisionTelemetry telemetry, bool randomizeInitialFleet)
        {
            return new BrainDemoReport
            {
                ScenePath = preset.ScenePath,
                TargetVehicles = preset.TargetVehicles,
                InitialVehicles = initial.ActiveVehicles,
                InitialMotorbikes = initial.MotorbikeCount,
                InitialCars = initial.CarCount,
                InitialTrucks = initial.TruckCount,
                InitialBuses = initial.BusCount,
                InitialSpeedKmh = initial.AverageSpeedKmh,
                MinActiveVehicles = minActive,
                PeakActiveVehicles = peakActive,
                FinalActiveVehicles = finalActive,
                RecordedCompletedTrips = final.TotalCompletedTrips - tripsAtStart,
                RadiusMeters = reqRadius,
                BoundaryEntries = graph.BoundaryEntryLanes.Length,
                BoundaryExits = graph.BoundaryExitLanes.Length,
                WarmupTicks = preset.WarmupTicks,
                RecordedTicks = preset.RecordTicks,
                FixedDt = preset.FixedDt,
                TotalSteps = telemetry.TotalSteps,
                TotalErrors = telemetry.TotalErrors,
                TotalFallbacks = telemetry.TotalFallbacks,
                BrainSelectionCounts = ConvertSortedNamedCounts(telemetry.BrainSelectionCounts),
                QueryReadCounts = ConvertSortedNamedCounts(telemetry.QueryReadCounts),
                MeanStepMs = (float)(sumStepMs / (randomizeInitialFleet ? preset.RecordTicks - 1 : preset.RecordTicks)),
                MeanSpeedKmh = speedSampleCount > 0 ? (float)(sumSpeedKmh / speedSampleCount) : 0f,
                TotalCompletedTrips = final.TotalCompletedTrips
            };
        }

        internal static string Write(string outputDirectory, BrainDemoReport report)
        {
            string reportPath = Path.Combine(outputDirectory, "brain_demo_report.json");
            File.WriteAllText(reportPath, JsonUtility.ToJson(report, true), new UTF8Encoding(false));
            return reportPath;
        }

        private static List<NamedCount> ConvertSortedNamedCounts(IReadOnlyDictionary<string, long> source)
        {
            var list = new List<NamedCount>(source != null ? source.Count : 0);
            if (source == null) return list;

            foreach (KeyValuePair<string, long> kv in source)
            {
                list.Add(new NamedCount { Name = kv.Key, Count = kv.Value });
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
            return list;
        }
    }
}
