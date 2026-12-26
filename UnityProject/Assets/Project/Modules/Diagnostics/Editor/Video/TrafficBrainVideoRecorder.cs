using System;
using System.Collections.Generic;
using UnityEditor;

namespace Project.Diagnostics.Editor
{
    /// <summary>Editor and batchmode entrypoints for the BrainFramework demo recordings.</summary>
    public static class TrafficBrainVideoRecorder
    {
        public const string BrainDemoScenePath = "Assets/Project/Scenes/TrafficBrainDemo.unity";
        public const string SharedDemoNetworkAssetPath = "Assets/Project/Scenes/DemoRoadNetwork.asset";

        [Serializable]
        public class NamedCount
        {
            public string Name;
            public long Count;
        }

        [Serializable]
        public class BrainDemoReport
        {
            public string ScenePath;
            public int TargetVehicles;
            public int InitialVehicles;
            public int InitialMotorbikes;
            public int InitialCars;
            public int InitialTrucks;
            public int InitialBuses;
            public float InitialSpeedKmh;
            public int MinActiveVehicles;
            public int PeakActiveVehicles;
            public int FinalActiveVehicles;
            public int RecordedCompletedTrips;
            public float RadiusMeters;
            public int BoundaryEntries;
            public int BoundaryExits;
            public int WarmupTicks;
            public int RecordedTicks;
            public float FixedDt;
            public long TotalSteps;
            public long TotalErrors;
            public long TotalFallbacks;
            public List<NamedCount> BrainSelectionCounts = new List<NamedCount>();
            public List<NamedCount> QueryReadCounts = new List<NamedCount>();
            public float MeanStepMs;
            public float MeanSpeedKmh;
            public int TotalCompletedTrips;
        }

        [MenuItem("TrafficFramework/Record Brain Demo Video")]
        public static void RecordBrainDemoMenu() => BrainDemoRecording.Record(BrainVideoPresetConfig.Standard(), isBatchmode: false);

        public static void RecordBrainDemoBatchmode() => BrainDemoRecording.Record(BrainVideoPresetConfig.Standard(), isBatchmode: true);

        [MenuItem("TrafficFramework/Record Brain Demo Video (Dense 500 Vehicles)")]
        public static void RecordBrainDemoDenseMenu() => BrainDemoRecording.Record(BrainVideoPresetConfig.Dense(), isBatchmode: false);

        public static void RecordBrainDemoDenseBatchmode() => BrainDemoRecording.Record(BrainVideoPresetConfig.Dense(), isBatchmode: true);

        [MenuItem("TrafficFramework/Record Brain Demo Video (Nguyen Trai 100m Boundary Flow)")]
        public static void RecordBrainDemoBoulevardMenu() => BrainDemoRecording.Record(BrainVideoPresetConfig.Boulevard(), isBatchmode: false);

        public static void RecordBrainDemoBoulevardBatchmode() => BrainDemoRecording.Record(BrainVideoPresetConfig.Boulevard(), isBatchmode: true);

        [MenuItem("TrafficFramework/Record Slide Demo Video (Nguyen Trai Dense Random Spawn)")]
        public static void RecordBrainDemoSlideVideoMenu() => BrainDemoRecording.Record(BrainVideoPresetConfig.RandomSlide(), isBatchmode: false);

        public static void RecordBrainDemoSlideVideoBatchmode() => BrainDemoRecording.Record(BrainVideoPresetConfig.RandomSlide(), isBatchmode: true);

        [MenuItem("TrafficFramework/Record Slide Demo Video (Nguyen Trai 200m 3000v Random Start)")]
        public static void RecordNguyenTrai200mSlideMenu() => BrainDemoRecording.Record(BrainVideoPresetConfig.NguyenTraiSlide(), isBatchmode: false);

        public static void RecordNguyenTrai200mSlideBatchmode() => BrainDemoRecording.Record(BrainVideoPresetConfig.NguyenTraiSlide(), isBatchmode: true);

        public static void RecordNguyenTraiDensityBatchmode() => BrainDemoRecording.RecordDensitySweep(fullHd60: false);

        public static void RecordNguyenTraiFullHdBatchmode() => BrainDemoRecording.RecordDensitySweep(fullHd60: true);
    }
}
