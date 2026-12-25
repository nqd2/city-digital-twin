namespace Project.Traffic.Framework
{
    public enum LongitudinalControlMode : byte
    {
        UseDefault = 0,
        TargetSpeed = 1,
        Acceleration = 2,
        Stop = 3
    }

    public enum JunctionControlIntent : byte
    {
        RespectRules = 0,
        ForceYield = 1,
        ForceProceed = 2
    }

    /// <summary>
    /// Longitudinal speed, acceleration, and junction rule intent command.
    /// </summary>
    public readonly struct LongitudinalCommand
    {
        public readonly LongitudinalControlMode Mode;
        public readonly float TargetSpeedMps;
        public readonly float AccelerationMps2;
        public readonly JunctionControlIntent JunctionIntent;

        public bool HasOverride => Mode != LongitudinalControlMode.UseDefault || JunctionIntent != JunctionControlIntent.RespectRules;

        public LongitudinalCommand(
            LongitudinalControlMode mode,
            float targetSpeedMps,
            float accelerationMps2,
            JunctionControlIntent junctionIntent)
        {
            Mode = mode;
            TargetSpeedMps = targetSpeedMps;
            AccelerationMps2 = accelerationMps2;
            JunctionIntent = junctionIntent;
        }

        public static LongitudinalCommand Default =>
            new LongitudinalCommand(LongitudinalControlMode.UseDefault, 0f, 0f, JunctionControlIntent.RespectRules);

        public static LongitudinalCommand Cruise(
            float targetSpeedMps,
            JunctionControlIntent junctionIntent = JunctionControlIntent.RespectRules)
        {
            return new LongitudinalCommand(LongitudinalControlMode.TargetSpeed, targetSpeedMps, 0f, junctionIntent);
        }

        public static LongitudinalCommand Accelerate(
            float accelerationMps2,
            JunctionControlIntent junctionIntent = JunctionControlIntent.RespectRules)
        {
            return new LongitudinalCommand(LongitudinalControlMode.Acceleration, 0f, accelerationMps2, junctionIntent);
        }

        public static LongitudinalCommand Stop(
            JunctionControlIntent junctionIntent = JunctionControlIntent.RespectRules)
        {
            return new LongitudinalCommand(LongitudinalControlMode.Stop, 0f, 0f, junctionIntent);
        }
    }

    public enum LateralControlIntent : byte
    {
        UseDefault = 0,
        KeepLane = 1,
        ChangeLeft = 2,
        ChangeRight = 3,
        SetSubLane = 4,
        SetLateralOffset = 5
    }

    /// <summary>
    /// Lateral lane-change, sub-lane filtering, and lateral offset command.
    /// </summary>
    public readonly struct LateralCommand
    {
        public readonly LateralControlIntent Intent;
        public readonly byte TargetSubLaneIndex;
        public readonly float TargetLateralOffset;
        public readonly bool RespectSafetyGap;

        public bool HasOverride => Intent != LateralControlIntent.UseDefault;

        public LateralCommand(
            LateralControlIntent intent,
            byte targetSubLaneIndex,
            float targetLateralOffset,
            bool respectSafetyGap)
        {
            Intent = intent;
            TargetSubLaneIndex = targetSubLaneIndex;
            TargetLateralOffset = targetLateralOffset;
            RespectSafetyGap = respectSafetyGap;
        }

        public static LateralCommand Default =>
            new LateralCommand(LateralControlIntent.UseDefault, 0, 0f, true);

        public static LateralCommand KeepLane()
        {
            return new LateralCommand(LateralControlIntent.KeepLane, 0, 0f, true);
        }

        public static LateralCommand ChangeLeft(bool respectSafetyGap = true)
        {
            return new LateralCommand(LateralControlIntent.ChangeLeft, 0, 0f, respectSafetyGap);
        }

        public static LateralCommand ChangeRight(bool respectSafetyGap = true)
        {
            return new LateralCommand(LateralControlIntent.ChangeRight, 0, 0f, respectSafetyGap);
        }

        public static LateralCommand SetSubLane(byte subLaneIndex, bool respectSafetyGap = true)
        {
            return new LateralCommand(LateralControlIntent.SetSubLane, subLaneIndex, 0f, respectSafetyGap);
        }

        public static LateralCommand SetLateralOffset(float lateralOffsetMeters)
        {
            return new LateralCommand(LateralControlIntent.SetLateralOffset, 0, lateralOffsetMeters, true);
        }
    }

    /// <summary>
    /// Routing command allowing an external decision provider to pick a specific outgoing transition.
    /// </summary>
    public readonly struct RoutingCommand
    {
        public readonly bool HasOverride;
        public readonly int PreferredTransitionIndex;

        public RoutingCommand(bool hasOverride, int preferredTransitionIndex)
        {
            HasOverride = hasOverride;
            PreferredTransitionIndex = preferredTransitionIndex;
        }

        public static RoutingCommand Default => new RoutingCommand(false, -1);

        public static RoutingCommand UseTransition(int transitionIndex)
        {
            return new RoutingCommand(transitionIndex >= 0, transitionIndex);
        }
    }

    /// <summary>
    /// Combined per-vehicle decision across longitudinal, lateral, and routing scopes.
    /// </summary>
    public readonly struct VehicleDecisionSet
    {
        public readonly LongitudinalCommand Longitudinal;
        public readonly LateralCommand Lateral;
        public readonly RoutingCommand Routing;

        public bool HasAnyOverride => Longitudinal.HasOverride || Lateral.HasOverride || Routing.HasOverride;

        public static VehicleDecisionSet Default =>
            new VehicleDecisionSet(LongitudinalCommand.Default, LateralCommand.Default, RoutingCommand.Default);

        public VehicleDecisionSet(
            LongitudinalCommand longitudinal,
            LateralCommand lateral,
            RoutingCommand routing)
        {
            Longitudinal = longitudinal;
            Lateral = lateral;
            Routing = routing;
        }
    }

    /// <summary>
    /// Unmanaged blittable override struct consumed directly by Burst Jobs
    /// (DynamicLaneSelectionJob & VehicleMicroSimJob) with zero managed overhead.
    /// </summary>
    public struct VehicleControlOverride
    {
        public const byte FlagNone = 0;
        public const byte FlagLongitudinal = 1;
        public const byte FlagLateral = 2;
        public const byte FlagRouting = 4;

        public byte OverrideFlags;
        public byte LongitudinalMode;
        public byte JunctionIntent;
        public float TargetSpeedMps;
        public float AccelerationMps2;
        public byte LateralIntent;
        public byte TargetSubLaneIndex;
        public byte RespectSafetyGap;
        public float TargetLateralOffset;
        public int PreferredTransitionIndex;

        public bool HasLongitudinal => (OverrideFlags & FlagLongitudinal) != 0;
        public bool HasLateral => (OverrideFlags & FlagLateral) != 0;
        public bool HasRouting => (OverrideFlags & FlagRouting) != 0;
        public bool HasAny => OverrideFlags != FlagNone;

        public static VehicleControlOverride None => new VehicleControlOverride
        {
            OverrideFlags = FlagNone,
            LongitudinalMode = (byte)LongitudinalControlMode.UseDefault,
            JunctionIntent = (byte)JunctionControlIntent.RespectRules,
            TargetSpeedMps = 0f,
            AccelerationMps2 = 0f,
            LateralIntent = (byte)LateralControlIntent.UseDefault,
            TargetSubLaneIndex = 0,
            RespectSafetyGap = 1,
            TargetLateralOffset = 0f,
            PreferredTransitionIndex = -1
        };

        public static VehicleControlOverride FromDecisionSet(in VehicleDecisionSet decision)
        {
            byte flags = FlagNone;
            if (decision.Longitudinal.HasOverride) flags |= FlagLongitudinal;
            if (decision.Lateral.HasOverride) flags |= FlagLateral;
            if (decision.Routing.HasOverride && decision.Routing.PreferredTransitionIndex >= 0) flags |= FlagRouting;

            return new VehicleControlOverride
            {
                OverrideFlags = flags,
                LongitudinalMode = (byte)decision.Longitudinal.Mode,
                JunctionIntent = (byte)decision.Longitudinal.JunctionIntent,
                TargetSpeedMps = decision.Longitudinal.TargetSpeedMps,
                AccelerationMps2 = decision.Longitudinal.AccelerationMps2,
                LateralIntent = (byte)decision.Lateral.Intent,
                TargetSubLaneIndex = decision.Lateral.TargetSubLaneIndex,
                RespectSafetyGap = (byte)(decision.Lateral.RespectSafetyGap ? 1 : 0),
                TargetLateralOffset = decision.Lateral.TargetLateralOffset,
                PreferredTransitionIndex = decision.Routing.HasOverride ? decision.Routing.PreferredTransitionIndex : -1
            };
        }
    }
}
