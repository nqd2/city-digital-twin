using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Project.Diagnostics.Editor
{
    /// <summary>Editor and batchmode entrypoints for the Hanoi behavior audit and video.</summary>
    public static class TrafficAuditRecorder
    {
        [Serializable]
        public class AuditReport
        {
            public string MapName;
            public float RequestRadiusMeters;
            public int TotalLanes;
            public int OutlierLanesOutsideRadius;
            public int TotalTransitions;
            public int SignaledJunctions;
            public int TargetVehicles;
            public int WarmupTicks;
            public int AuditedTicks;
            public float FixedDt;

            // Spawn & routing health
            public float AvgActiveVehicles;
            public float AvgVehiclesOutsideRadiusPercent;
            public int TotalCompletedTrips;
            public float AvgSingleLaneRoutePercent;
            public int DlsLaneChanges;
            public int ParallelMotorbikeSubLaneEvents;

            // Safety & physics integrity
            public int SameLaneRearEndOverlapTicks;
            public float WorstSameLanePenetrationMeters;
            public int JunctionCrossOverlapTicks;
            public int CrossLaneProximityOverlapTicks;
            public int PositionJumpEvents;
            public float MaxPositionJumpMeters;
            public int HeadingSnapEvents;
            public float MaxHeadingSnapDeg;

            // Signal & priority compliance
            public int SignalPhaseTransitions;
            public int JunctionEntriesGreen;
            public int JunctionEntriesYellow;
            public int RedLightViolationsNormal;
            public int RedLightViolationsReckless;
            public int AllRedViolations;

            // State breakdown & deadlock check
            public float PctCruising;
            public float PctApproaching;
            public float PctWaitingSignal;
            public float PctWaitingPriority;
            public float PctBlockedJunction;
            public float PctTraversingJunction;
            public int DeadlockTimeoutHits;
            public int VehiclesStuckOver15sNotAtSignal;

            // Kinematics & performance
            public float MeanSpeedKmh;
            public float P95SpeedKmh;
            public float MaxSpeedKmh;
            public float MeanStepMs;
            public float MaxStepMs;

            // Camera framing verification
            public Vector3 OverviewCameraPos;
            public Vector3 FocusJunctionPos;
            public int FocusJunctionIndex;
            public string FramesDirectory;
            public List<string> SampleAnomalies = new List<string>();
        }

        [MenuItem("OSM2Unity/Record Traffic Audit Video (Hanoi)")]
        public static void RunAuditAndRecordMenu() => TrafficAuditRecording.Record(fetchHoanKiem500m: false);

        public static void RunAuditAndRecordBatchmode() => TrafficAuditRecording.Record(fetchHoanKiem500m: false);

        [MenuItem("OSM2Unity/Record Hoan Kiem 500m IRL + Traffic Audit")]
        public static void RunHoanKiem500mAuditMenu() => TrafficAuditRecording.Record(fetchHoanKiem500m: true);

        public static void RunHoanKiem500mAuditBatchmode() => TrafficAuditRecording.Record(fetchHoanKiem500m: true);
    }
}
