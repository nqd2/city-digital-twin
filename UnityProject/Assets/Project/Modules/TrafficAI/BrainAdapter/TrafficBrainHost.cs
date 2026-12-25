using System;
using BrainFrameWork;
using Project.Traffic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

namespace Project.TrafficAI.BrainAdapter
{
    /// <summary>
    /// MonoBehaviour host that binds a BrainFrameWork.BrainRuntime (configured in the Inspector or via
    /// built-in sample presets) to a TrafficSimulationHostBehaviour via BrainFrameworkDecisionProvider.
    /// </summary>
    [MovedFrom(true, "Project.Runtime.Traffic.BrainAdapter", "Project.Runtime.Traffic.BrainAdapter", "TrafficBrainHost")]
    [RequireComponent(typeof(BrainRuntime))]
    public sealed class TrafficBrainHost : MonoBehaviour
    {
        [Header("Simulation Binding")]
        public TrafficSimulationHostBehaviour SimulationManager;
        public bool UseBuiltInDemoPreset = true;

        [Header("Fleet Filtering & Cadence")]
        public VehicleTypeMask ControlledVehicleTypes = VehicleTypeMask.All;
        public int MaxControlledVehicles = -1;
        [Min(0f)] public float DecisionIntervalSec = 0.1f;
        public bool EnableStaggeredUpdates = true;
        [Min(0f)] public float NeighborScanRangeMeters = 25f;

        [Header("Active Scopes")]
        public bool EnableLongitudinalScope = true;
        public bool EnableLateralScope = true;
        public bool EnableRoutingScope = true;

        [Header("Scope IDs")]
        public string LongitudinalScopeId = TrafficScopeIds.Longitudinal;
        public string LateralScopeId = TrafficScopeIds.Lateral;
        public string RoutingScopeId = TrafficScopeIds.Routing;

        [Header("Visual Diagnostics")]
        [Tooltip("When enabled, colors vehicles live by their active Brain (Cyan=Aggressive, Green=Normal, Orange=Cautious, Gold=Overtake).")]
        public bool TintVehiclesByBrain = false;

        public BrainRuntime Runtime { get; private set; }
        public BrainFrameworkDecisionProvider Provider { get; private set; }
        public BrainDecisionTelemetry Telemetry => Provider != null ? Provider.Telemetry : null;
        public bool IsBound { get; private set; }

        /// <summary>
        /// Optional external knowledge version provider forwarded to BrainFrameworkDecisionProvider.
        /// </summary>
        public Func<long?> KnowledgeVersionProvider
        {
            get => _knowledgeVersionProvider;
            set
            {
                _knowledgeVersionProvider = value;
                if (Provider != null)
                {
                    Provider.KnowledgeVersionProvider = value;
                }
            }
        }

        private Func<long?> _knowledgeVersionProvider;

        private void Start()
        {
            InitializeProvider();
            BindToSimulation();
        }

        private void LateUpdate()
        {
            if (!TintVehiclesByBrain || !IsBound || SimulationManager == null || !SimulationManager.IsInitialized || Provider == null)
            {
                return;
            }

            if (!SimulationManager.ColorVehiclesByBrain)
            {
                SimulationManager.ColorVehiclesByBrain = true;
            }

            ApplyBrainColors(SimulationManager.Engine, Provider);
        }

        private void OnDisable()
        {
            UnbindFromSimulation();
        }

        private void OnDestroy()
        {
            UnbindFromSimulation();
        }

        /// <summary>
        /// Resolves BrainRuntime scopes (falling back to SampleTrafficBrainPresets when UseBuiltInDemoPreset is true)
        /// and constructs Provider. Safe to call explicitly from tests or bootstrap scripts.
        /// </summary>
        public void InitializeProvider()
        {
            if (Runtime == null)
            {
                Runtime = GetComponent<BrainRuntime>();
            }

            if (SimulationManager == null)
            {
                SimulationManager = GetComponent<TrafficSimulationHostBehaviour>();
            }

            if (Runtime == null)
            {
                Debug.LogError("[TrafficBrainHost] BrainRuntime component is missing.");
                return;
            }

            BrainScope<BrainContext, LongitudinalCommand> longitudinalScope = null;
            BrainScope<BrainContext, LateralCommand> lateralScope = null;
            BrainScope<BrainContext, RoutingCommand> routingScope = null;

            string longId = string.IsNullOrWhiteSpace(LongitudinalScopeId)
                ? TrafficScopeIds.Longitudinal
                : LongitudinalScopeId;
            string latId = string.IsNullOrWhiteSpace(LateralScopeId)
                ? TrafficScopeIds.Lateral
                : LateralScopeId;
            string routeId = string.IsNullOrWhiteSpace(RoutingScopeId)
                ? TrafficScopeIds.Routing
                : RoutingScopeId;

            if (EnableLongitudinalScope)
            {
                Runtime.TryGetScope(longId, out longitudinalScope);
            }

            if (EnableLateralScope)
            {
                Runtime.TryGetScope(latId, out lateralScope);
            }

            if (EnableRoutingScope)
            {
                Runtime.TryGetScope(routeId, out routingScope);
            }

            if (UseBuiltInDemoPreset)
            {
                bool needLong = EnableLongitudinalScope && longitudinalScope == null;
                bool needLat = EnableLateralScope && lateralScope == null;
                bool needRoute = EnableRoutingScope && routingScope == null;

                if (needLong || needLat || needRoute)
                {
                    SampleTrafficBrainPresets.RegisteredTrafficScopes preset =
                        SampleTrafficBrainPresets.RegisterDefaultScopes(
                            Runtime,
                            longitudinal: needLong,
                            lateral: needLat,
                            routing: needRoute,
                            longitudinalScopeId: longId,
                            lateralScopeId: latId,
                            routingScopeId: routeId);

                    if (needLong) longitudinalScope = preset.LongitudinalScope;
                    if (needLat) lateralScope = preset.LateralScope;
                    if (needRoute) routingScope = preset.RoutingScope;
                }
            }

            Provider = new BrainFrameworkDecisionProvider(
                longitudinalScope: longitudinalScope,
                lateralScope: lateralScope,
                routingScope: routingScope,
                controlledVehicleTypes: ControlledVehicleTypes,
                neighborScanRangeMeters: NeighborScanRangeMeters,
                knowledgeVersionProvider: _knowledgeVersionProvider,
                onBrainError: HandleBrainError);
        }

        /// <summary>
        /// Attaches the configured BrainFrameworkDecisionProvider to SimulationManager.
        /// </summary>
        public void BindToSimulation()
        {
            if (Provider == null)
            {
                InitializeProvider();
            }

            if (SimulationManager == null)
            {
                SimulationManager = GetComponent<TrafficSimulationHostBehaviour>();
            }

            if (SimulationManager == null)
            {
                Debug.LogWarning("[TrafficBrainHost] Cannot bind: TrafficSimulationManager is not assigned.");
                return;
            }

            if (Provider == null)
            {
                Debug.LogWarning("[TrafficBrainHost] Cannot bind: BrainFrameworkDecisionProvider was not initialized.");
                return;
            }

            var options = new TrafficDecisionOptions
            {
                DecisionIntervalSec = Mathf.Max(0f, DecisionIntervalSec),
                EnableStaggeredUpdates = EnableStaggeredUpdates,
                MaxControlledVehicles = MaxControlledVehicles > 0 ? MaxControlledVehicles : int.MaxValue
            };

            SimulationManager.AttachDecisionProvider(Provider, options);
            if (TintVehiclesByBrain)
            {
                SimulationManager.ColorVehiclesByBrain = true;
            }
            IsBound = true;
        }

        private static void ApplyBrainColors(TrafficSimulationEngine engine, BrainFrameworkDecisionProvider provider)
        {
            if (engine == null || !engine.IsInitialized || provider == null) return;

            TrafficSimulationState st = engine.State;
            int cap = st.Capacity;
            for (int v = 0; v < cap; v++)
            {
                if (st.Active[v] == 0) continue;
                if (!provider.TryGetLastTrace(v, out VehicleDecisionTrace trace)) continue;

                string latBrain = trace.LateralOutcome != null && trace.LateralOutcome.Report != null
                    ? trace.LateralOutcome.Report.BrainId
                    : null;
                if (string.Equals(latBrain, CongestionOvertakeBrain.DefaultBrainId, StringComparison.Ordinal))
                {
                    st.InstanceColors[v] = new float4(1.00f, 0.88f, 0.20f, 1.0f); // Gold = Overtake
                    continue;
                }

                string longBrain = trace.LongitudinalOutcome != null && trace.LongitudinalOutcome.Report != null
                    ? trace.LongitudinalOutcome.Report.BrainId
                    : null;
                if (string.Equals(longBrain, AggressiveCruiseBrain.DefaultBrainId, StringComparison.Ordinal))
                {
                    st.InstanceColors[v] = new float4(0.12f, 0.82f, 1.00f, 1.0f); // Cyan = Aggressive
                }
                else if (string.Equals(longBrain, CautiousCruiseBrain.DefaultBrainId, StringComparison.Ordinal))
                {
                    st.InstanceColors[v] = new float4(1.00f, 0.36f, 0.12f, 1.0f); // Orange = Cautious
                }
                else if (string.Equals(longBrain, NormalIdmBrain.DefaultBrainId, StringComparison.Ordinal))
                {
                    st.InstanceColors[v] = new float4(0.20f, 0.88f, 0.36f, 1.0f); // Green = Normal
                }
            }
        }

        /// <summary>
        /// Detaches the decision provider from SimulationManager so pure Burst simulation resumes.
        /// </summary>
        public void UnbindFromSimulation()
        {
            if (SimulationManager != null && IsBound)
            {
                SimulationManager.DetachDecisionProvider();
            }

            IsBound = false;
        }

        private static void HandleBrainError(Exception ex)
        {
            if (ex != null)
            {
                Debug.LogError($"[TrafficBrainHost] BrainFramework evaluation error (fallback command applied): {ex}");
            }
        }
    }
}
