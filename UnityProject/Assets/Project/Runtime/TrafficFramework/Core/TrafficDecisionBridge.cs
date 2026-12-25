using System;
using Unity.Mathematics;

namespace Project.Traffic.Framework
{
    /// <summary>
    /// Owns the optional external ITrafficDecisionProvider lifecycle, staggered cooldown scheduling,
    /// per-vehicle override cache, and priority merging against meso coordinator goals.
    /// </summary>
    internal sealed class TrafficDecisionBridge
    {
        private ITrafficDecisionProvider _provider;
        private TrafficDecisionOptions _options = TrafficDecisionOptions.Default;
        private VehicleControlOverride[] _lastOverrides = Array.Empty<VehicleControlOverride>();
        private uint[] _lastTripIds = Array.Empty<uint>();

        public ITrafficDecisionProvider Provider => _provider;
        public TrafficDecisionOptions Options => _options;
        public bool HasProvider => _provider != null;

        public void SetProvider(ITrafficDecisionProvider provider, TrafficDecisionOptions options, TrafficSimulationState state)
        {
            if (provider == null)
            {
                Clear(state);
                return;
            }

            _provider = provider;
            _options = new TrafficDecisionOptions
            {
                DecisionIntervalSec = math.max(0f, options.DecisionIntervalSec),
                EnableStaggeredUpdates = options.EnableStaggeredUpdates,
                MaxControlledVehicles = options.MaxControlledVehicles > 0 ? options.MaxControlledVehicles : int.MaxValue
            };

            if (state != null && state.IsCreated)
            {
                EnsureCapacity(state.Capacity);
                for (int i = 0; i < state.Capacity; i++)
                {
                    state.ControlOverrides[i] = VehicleControlOverride.None;
                    state.DecisionCooldowns[i] = ComputeInitialCooldown(i);
                    _lastOverrides[i] = VehicleControlOverride.None;
                    _lastTripIds[i] = 0u;
                }
            }
        }

        public void Clear(TrafficSimulationState state)
        {
            _provider = null;
            _options = TrafficDecisionOptions.Default;

            if (state != null && state.IsCreated)
            {
                for (int i = 0; i < state.Capacity; i++)
                {
                    state.ControlOverrides[i] = VehicleControlOverride.None;
                    state.DecisionCooldowns[i] = 0f;
                }
            }
            ResetCache();
        }

        public void ResetCache()
        {
            for (int i = 0; i < _lastOverrides.Length; i++)
            {
                _lastOverrides[i] = VehicleControlOverride.None;
                _lastTripIds[i] = 0u;
            }
        }

        public void RestoreCachedOverrides(TrafficSimulationState state)
        {
            int cap = state.Capacity;
            EnsureCapacity(cap);
            for (int v = 0; v < cap; v++)
            {
                if (state.Active[v] != 0 && _lastTripIds[v] == state.Behavior[v].TripId)
                {
                    state.ControlOverrides[v] = _lastOverrides[v];
                }
                else
                {
                    state.ControlOverrides[v] = VehicleControlOverride.None;
                    _lastOverrides[v] = VehicleControlOverride.None;
                    _lastTripIds[v] = 0u;
                }
            }
        }

        public void EvaluateStep(
            TrafficSimulationState state,
            ITrafficObservationProvider observationProvider,
            float dt,
            bool preserveExistingWhenDefault)
        {
            if (_provider == null) return;

            float interval = _options.DecisionIntervalSec;
            int maxControlled = _options.MaxControlledVehicles > 0
                ? _options.MaxControlledVehicles
                : int.MaxValue;
            int controlledCount = 0;
            int cap = state.Capacity;
            EnsureCapacity(cap);

            for (int v = 0; v < cap; v++)
            {
                if (state.Active[v] == 0)
                {
                    _lastOverrides[v] = VehicleControlOverride.None;
                    _lastTripIds[v] = 0u;
                    continue;
                }

                uint tripId = state.Behavior[v].TripId;
                if (_lastTripIds[v] != tripId)
                {
                    _lastOverrides[v] = VehicleControlOverride.None;
                    _lastTripIds[v] = tripId;
                }

                VehicleType vType = state.Types[v];
                if (!_provider.ShouldControlVehicle(v, vType))
                {
                    _lastOverrides[v] = VehicleControlOverride.None;
                    if (!preserveExistingWhenDefault)
                    {
                        state.ControlOverrides[v] = VehicleControlOverride.None;
                    }
                    continue;
                }

                if (controlledCount >= maxControlled)
                {
                    _lastOverrides[v] = VehicleControlOverride.None;
                    if (!preserveExistingWhenDefault)
                    {
                        state.ControlOverrides[v] = VehicleControlOverride.None;
                    }
                    continue;
                }

                controlledCount++;

                if (interval > 0f)
                {
                    float remaining = state.DecisionCooldowns[v] - dt;
                    if (remaining > 0f)
                    {
                        state.DecisionCooldowns[v] = remaining;
                        if (preserveExistingWhenDefault && _lastOverrides[v].HasAny)
                        {
                            // Keep staggered provider override on top of current meso goal during cooldown ticks
                            state.ControlOverrides[v] = MergeOverrides(state.ControlOverrides[v], _lastOverrides[v]);
                        }
                        continue;
                    }
                    state.DecisionCooldowns[v] = interval;
                }

                VehicleDecisionSet decision = _provider.EvaluateVehicle(v, observationProvider);
                VehicleControlOverride providerOv = VehicleControlOverride.FromDecisionSet(in decision);
                _lastOverrides[v] = providerOv;
                _lastTripIds[v] = tripId;

                if (!preserveExistingWhenDefault)
                {
                    state.ControlOverrides[v] = providerOv;
                }
                else if (providerOv.HasAny)
                {
                    state.ControlOverrides[v] = MergeOverrides(state.ControlOverrides[v], providerOv);
                }
            }
        }

        public float ComputeInitialCooldown(int slot)
        {
            if (_provider == null || !_options.EnableStaggeredUpdates || _options.DecisionIntervalSec <= 0f)
            {
                return 0f;
            }
            return (slot * 0.033f) % _options.DecisionIntervalSec;
        }

        public void OnStepCompleted(int stepIndex, double simTimeSec)
        {
            _provider?.OnStepCompleted(stepIndex, simTimeSec);
        }

        public void Detach()
        {
            _provider = null;
        }

        private void EnsureCapacity(int capacity)
        {
            if (_lastOverrides.Length >= capacity) return;
            int oldLen = _lastOverrides.Length;
            Array.Resize(ref _lastOverrides, capacity);
            Array.Resize(ref _lastTripIds, capacity);
            for (int i = oldLen; i < capacity; i++)
            {
                _lastOverrides[i] = VehicleControlOverride.None;
                _lastTripIds[i] = 0u;
            }
        }

        private static VehicleControlOverride MergeOverrides(in VehicleControlOverride baseOv, in VehicleControlOverride topOv)
        {
            if (!topOv.HasAny) return baseOv;
            VehicleControlOverride merged = baseOv;
            if (topOv.HasLongitudinal)
            {
                merged.OverrideFlags |= VehicleControlOverride.FlagLongitudinal;
                merged.LongitudinalMode = topOv.LongitudinalMode;
                merged.JunctionIntent = topOv.JunctionIntent;
                merged.TargetSpeedMps = topOv.TargetSpeedMps;
                merged.AccelerationMps2 = topOv.AccelerationMps2;
            }
            if (topOv.HasLateral)
            {
                merged.OverrideFlags |= VehicleControlOverride.FlagLateral;
                merged.LateralIntent = topOv.LateralIntent;
                merged.TargetSubLaneIndex = topOv.TargetSubLaneIndex;
                merged.RespectSafetyGap = topOv.RespectSafetyGap;
                merged.TargetLateralOffset = topOv.TargetLateralOffset;
            }
            if (topOv.HasRouting)
            {
                merged.OverrideFlags |= VehicleControlOverride.FlagRouting;
                merged.PreferredTransitionIndex = topOv.PreferredTransitionIndex;
            }
            return merged;
        }
    }
}
