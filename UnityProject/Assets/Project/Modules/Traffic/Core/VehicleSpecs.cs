using System;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Traffic
{
    /// <summary>
    /// Regional urban traffic calibration profile controlling vehicle physical proportions,
    /// fleet composition, motorbike sub-lane filtering, and soft lane preference.
    /// </summary>
    public enum TrafficProfile : byte
    {
        VietnamUrban = 0,
        InternationalHighway = 1
    }

    /// <summary>
    /// Supported road vehicle classes.
    /// Rendered using a single unit-box mesh scaled by per-class dimensions and colored via GPU instancing.
    /// </summary>
    public enum VehicleType : byte
    {
        Motorbike = 0,
        Car = 1,
        Truck = 2,
        Bus = 3
    }

    /// <summary>
    /// Junction transit state machine (TM:PE-inspired).
    /// </summary>
    public enum VehicleTransitState : byte
    {
        Cruising = 0,
        ApproachingJunction = 1,
        WaitingSignal = 2,
        WaitingPriority = 3,
        BlockedJunction = 4,
        TraversingJunction = 5
    }

    /// <summary>
    /// Live signal state for a junction approach group.
    /// </summary>
    public enum SignalColor : byte
    {
        Green = 0,
        Yellow = 1,
        Red = 2,
        AllRed = 3
    }

    /// <summary>
    /// Simplified maneuver category for junction priority and conflict analysis.
    /// </summary>
    public enum TurnKind : byte
    {
        Straight = 0,
        Right = 1,
        Left = 2,
        UTurn = 3
    }

    /// <summary>
    /// Bitflags stored on LaneData.
    /// </summary>
    [Flags]
    public enum LaneFlags : byte
    {
        None = 0,
        BoundaryEntry = 1 << 0,
        BoundaryExit = 1 << 1,
        Roundabout = 1 << 2,
        Bridge = 1 << 3,
        Tunnel = 1 << 4,
        CoreArea = 1 << 5,
        MinorService = 1 << 6,
        DeadEndTrap = 1 << 7
    }

    /// <summary>
    /// Bitmask for vehicle types permitted on a lane.
    /// </summary>
    [Flags]
    public enum VehicleTypeMask : byte
    {
        None = 0,
        Motorbike = 1 << 0,
        Car = 1 << 1,
        Truck = 1 << 2,
        Bus = 1 << 3,
        All = Motorbike | Car | Truck | Bus
    }

    /// <summary>
    /// Blittable physical & IDM car-following specification per VehicleType.
    /// </summary>
    public struct VehicleSpec
    {
        public float Length;
        public float Width;
        public float Height;
        public float MaxSpeedMps;
        public float SpeedLimitFactor;
        public float MaxAcceleration;
        public float ComfortDeceleration;
        public float MaxBraking;
        public float MinGap;
        public float TimeHeadway;
        public byte CanUseSubLane; // 1 for motorbike, 0 for 4-wheel vehicles
        public float4 BaseColor;

        public static VehicleSpec Get(VehicleType type, TrafficProfile profile = TrafficProfile.VietnamUrban)
        {
            if (profile == TrafficProfile.InternationalHighway)
            {
                switch (type)
                {
                    case VehicleType.Motorbike:
                        return new VehicleSpec
                        {
                            Length = 2.00f,
                            Width = 0.72f,
                            Height = 1.10f,
                            MaxSpeedMps = 16.5f,
                            SpeedLimitFactor = 0.92f,
                            MaxAcceleration = 3.2f,
                            ComfortDeceleration = 4.0f,
                            MaxBraking = 7.5f,
                            MinGap = 1.0f,
                            TimeHeadway = 0.85f,
                            CanUseSubLane = 1,
                            BaseColor = new float4(0.95f, 0.45f, 0.15f, 1.0f)
                        };
                    case VehicleType.Truck:
                        return new VehicleSpec
                        {
                            Length = 7.50f,
                            Width = 2.35f,
                            Height = 2.85f,
                            MaxSpeedMps = 19.5f,
                            SpeedLimitFactor = 0.82f,
                            MaxAcceleration = 1.4f,
                            ComfortDeceleration = 2.5f,
                            MaxBraking = 5.5f,
                            MinGap = 2.6f,
                            TimeHeadway = 1.55f,
                            CanUseSubLane = 0,
                            BaseColor = new float4(0.24f, 0.56f, 0.88f, 1.0f)
                        };
                    case VehicleType.Bus:
                        return new VehicleSpec
                        {
                            Length = 10.80f,
                            Width = 2.48f,
                            Height = 3.05f,
                            MaxSpeedMps = 16.7f,
                            SpeedLimitFactor = 0.80f,
                            MaxAcceleration = 1.25f,
                            ComfortDeceleration = 2.4f,
                            MaxBraking = 5.2f,
                            MinGap = 3.0f,
                            TimeHeadway = 1.65f,
                            CanUseSubLane = 0,
                            BaseColor = new float4(0.96f, 0.78f, 0.12f, 1.0f)
                        };
                    case VehicleType.Car:
                    default:
                        return new VehicleSpec
                        {
                            Length = 4.40f,
                            Width = 1.82f,
                            Height = 1.48f,
                            MaxSpeedMps = 27.8f,
                            SpeedLimitFactor = 1.0f,
                            MaxAcceleration = 2.4f,
                            ComfortDeceleration = 3.2f,
                            MaxBraking = 7.0f,
                            MinGap = 1.9f,
                            TimeHeadway = 1.2f,
                            CanUseSubLane = 0,
                            BaseColor = new float4(0.88f, 0.90f, 0.94f, 1.0f)
                        };
                }
            }

            // Default: Vietnam Urban profile (Hanoi / HCMC inner-city vehicle dimensions & kinematics)
            switch (type)
            {
                case VehicleType.Motorbike:
                    return new VehicleSpec
                    {
                        Length = 1.85f,
                        Width = 0.65f,
                        Height = 1.00f,
                        MaxSpeedMps = 14.5f,       // ~52 km/h urban
                        SpeedLimitFactor = 0.90f,
                        MaxAcceleration = 3.1f,
                        ComfortDeceleration = 3.8f,
                        MaxBraking = 7.2f,
                        MinGap = 0.85f,
                        TimeHeadway = 0.75f,
                        CanUseSubLane = 1,
                        BaseColor = new float4(0.95f, 0.45f, 0.15f, 1.0f)
                    };

                case VehicleType.Truck:
                    return new VehicleSpec
                    {
                        Length = 5.20f,            // Urban 1.5-2.5T light truck (Porter/K250)
                        Width = 1.90f,
                        Height = 2.25f,
                        MaxSpeedMps = 16.7f,       // ~60 km/h
                        SpeedLimitFactor = 0.82f,
                        MaxAcceleration = 1.6f,
                        ComfortDeceleration = 2.7f,
                        MaxBraking = 5.8f,
                        MinGap = 2.1f,
                        TimeHeadway = 1.45f,
                        CanUseSubLane = 0,
                        BaseColor = new float4(0.24f, 0.56f, 0.88f, 1.0f)
                    };

                case VehicleType.Bus:
                    return new VehicleSpec
                    {
                        Length = 9.00f,            // Urban medium city bus (Transerco/VinBus)
                        Width = 2.30f,
                        Height = 2.80f,
                        MaxSpeedMps = 15.3f,       // ~55 km/h
                        SpeedLimitFactor = 0.80f,
                        MaxAcceleration = 1.3f,
                        ComfortDeceleration = 2.5f,
                        MaxBraking = 5.4f,
                        MinGap = 2.5f,
                        TimeHeadway = 1.55f,
                        CanUseSubLane = 0,
                        BaseColor = new float4(0.96f, 0.78f, 0.12f, 1.0f)
                    };

                case VehicleType.Car:
                default:
                    return new VehicleSpec
                    {
                        Length = 4.15f,            // Typical VN sedan/hatchback/CUV (Vios/VF5/Accent)
                        Width = 1.72f,
                        Height = 1.42f,
                        MaxSpeedMps = 22.2f,       // ~80 km/h
                        SpeedLimitFactor = 1.0f,
                        MaxAcceleration = 2.3f,
                        ComfortDeceleration = 3.2f,
                        MaxBraking = 7.0f,
                        MinGap = 1.6f,
                        TimeHeadway = 1.15f,
                        CanUseSubLane = 0,
                        BaseColor = new float4(0.88f, 0.90f, 0.94f, 1.0f)
                    };
            }
        }

        public static VehicleTypeMask ToMask(VehicleType type)
        {
            return (VehicleTypeMask)(1 << (int)type);
        }
    }

    /// <summary>
    /// Serializable user-facing configuration for the traffic simulator.
    /// </summary>
    [Serializable]
    public struct TrafficConfig
    {
        [Header("Regional Profile")]
        public TrafficProfile Profile;

        [Header("Fleet Mix (normalized automatically)")]
        [Range(0f, 1f)] public float MotorbikeRatio;
        [Range(0f, 1f)] public float CarRatio;
        [Range(0f, 1f)] public float TruckRatio;
        [Range(0f, 1f)] public float BusRatio;

        [Header("TM:PE Simulation Mechanics")]
        public bool EnableAdaptiveSignals;
        public bool EnableDynamicLaneSelection;
        public bool EnableCongestionRouting;
        public bool EnableBlockedJunctionCheck;
        public bool EnablePriorityRules;
        [Tooltip("Start with a dense randomized fleet at rest on drivable lanes. Applies only to initial placement and resets.")]
        public bool RandomizeInitialFleet;
        [Tooltip("Use outer entry and exit lanes for ongoing demand. The optional randomized initial fleet starts inside the map.")]
        public bool StrictBoundaryToBoundaryFlow;
        [Tooltip("Weight initial positions and reachable trip endpoints toward higher-capacity roads without removing local streets.")]
        public bool WeightDemandByRoadCapacity;

        [Header("Signal & Timing Parameters")]
        [Range(3f, 20f)] public float MinGreenTime;
        [Range(10f, 60f)] public float MaxGreenTime;
        [Range(1.5f, 5f)] public float YellowTime;
        [Range(0.5f, 3f)] public float AllRedTime;
        [Range(0.25f, 3f)] public float AdaptiveWaitFlowBalance;

        [Header("Safety & Determinism")]
        [Range(4f, 30f)] public float DeadlockTimeoutSec;
        [Range(0f, 0.15f)] public float RecklessDriverRatio;
        [Range(4, 128)] public int MaxPathfindsPerStep;
        public uint RandomSeed;

        public static TrafficConfig Default => new TrafficConfig
        {
            Profile = TrafficProfile.VietnamUrban,
            MotorbikeRatio = 0.68f,
            CarRatio = 0.25f,
            TruckRatio = 0.04f,
            BusRatio = 0.03f,
            EnableAdaptiveSignals = true,
            EnableDynamicLaneSelection = true,
            EnableCongestionRouting = true,
            EnableBlockedJunctionCheck = true,
            EnablePriorityRules = true,
            StrictBoundaryToBoundaryFlow = false,
            MinGreenTime = 6.0f,
            MaxGreenTime = 24.0f,
            YellowTime = 2.5f,
            AllRedTime = 1.0f,
            AdaptiveWaitFlowBalance = 1.0f,
            DeadlockTimeoutSec = 12.0f,
            RecklessDriverRatio = 0.02f,
            MaxPathfindsPerStep = 32,
            RandomSeed = 20261119u
        };

        public void ApplyProfileDefaults(TrafficProfile profile)
        {
            Profile = profile;
            if (profile == TrafficProfile.InternationalHighway)
            {
                MotorbikeRatio = 0.10f;
                CarRatio = 0.75f;
                TruckRatio = 0.10f;
                BusRatio = 0.05f;
            }
            else
            {
                MotorbikeRatio = 0.68f;
                CarRatio = 0.25f;
                TruckRatio = 0.04f;
                BusRatio = 0.03f;
            }
        }

        public VehicleType SampleVehicleType(ref Unity.Mathematics.Random rng)
        {
            float m = math.max(0f, MotorbikeRatio);
            float c = math.max(0f, CarRatio);
            float t = math.max(0f, TruckRatio);
            float b = math.max(0f, BusRatio);
            float sum = m + c + t + b;
            if (sum <= 0.0001f) return VehicleType.Car;

            float r = rng.NextFloat() * sum;
            if (r < m) return VehicleType.Motorbike;
            r -= m;
            if (r < c) return VehicleType.Car;
            r -= c;
            if (r < t) return VehicleType.Truck;
            return VehicleType.Bus;
        }
    }

    /// <summary>
    /// Live telemetry snapshot exposed to HUD, Editor, and automated tests.
    /// </summary>
    public struct TrafficSimulationMetrics
    {
        public int ActiveVehicles;
        public int TargetVehicles;
        public int MotorbikeCount;
        public int CarCount;
        public int TruckCount;
        public int BusCount;
        public int StoppedVehicles;
        public int WaitingSignalVehicles;
        public int BlockedJunctionVehicles;
        public int SignaledJunctionCount;
        public int TotalCompletedTrips;
        public int PendingPathRequests;
        public float AverageSpeedMps;
        public float AverageRelativeSpeed;
        public float LastStepDurationMs;
        public double SimulationTimeSec;

        public float AverageSpeedKmh => AverageSpeedMps * 3.6f;
        public float StoppedPercent => ActiveVehicles > 0 ? (100f * StoppedVehicles / ActiveVehicles) : 0f;
    }
}
