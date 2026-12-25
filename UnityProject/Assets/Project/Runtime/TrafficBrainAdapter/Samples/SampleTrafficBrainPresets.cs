using System;
using BrainFrameWork;
using Project.Traffic.Framework;

namespace Project.Runtime.Traffic.BrainAdapter
{
    /// <summary>
    /// One-line registration helpers for wiring the built-in Longitudinal, Lateral, and Routing
    /// sample brains and hysteresis selectors into a BrainRuntime or standalone BrainScopes.
    /// </summary>
    public static class SampleTrafficBrainPresets
    {
        public readonly struct RegisteredTrafficScopes
        {
            public readonly BrainScope<BrainContext, LongitudinalCommand> LongitudinalScope;
            public readonly BrainScope<BrainContext, LateralCommand> LateralScope;
            public readonly BrainScope<BrainContext, RoutingCommand> RoutingScope;

            public RegisteredTrafficScopes(
                BrainScope<BrainContext, LongitudinalCommand> longitudinalScope,
                BrainScope<BrainContext, LateralCommand> lateralScope,
                BrainScope<BrainContext, RoutingCommand> routingScope)
            {
                LongitudinalScope = longitudinalScope;
                LateralScope = lateralScope;
                RoutingScope = routingScope;
            }
        }

        /// <summary>
        /// Registers any enabled default scopes that are not yet present on the given BrainRuntime.
        /// Existing Inspector-configured scopes with the same IDs are preserved untouched.
        /// </summary>
        public static RegisteredTrafficScopes RegisterDefaultScopes(
            BrainRuntime runtime,
            bool longitudinal = true,
            bool lateral = true,
            bool routing = true,
            string longitudinalScopeId = TrafficScopeIds.Longitudinal,
            string lateralScopeId = TrafficScopeIds.Lateral,
            string routingScopeId = TrafficScopeIds.Routing,
            float selectorMinDwellSeconds = 1.0f)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));

            BrainScope<BrainContext, LongitudinalCommand> longitudinalScope = null;
            BrainScope<BrainContext, LateralCommand> lateralScope = null;
            BrainScope<BrainContext, RoutingCommand> routingScope = null;

            if (longitudinal)
            {
                string id = string.IsNullOrWhiteSpace(longitudinalScopeId)
                    ? TrafficScopeIds.Longitudinal
                    : longitudinalScopeId;

                if (!runtime.TryGetScope(id, out longitudinalScope))
                {
                    longitudinalScope = runtime.CreateScope<BrainContext, LongitudinalCommand>(id);
                    PopulateDefaultLongitudinalScope(longitudinalScope, selectorMinDwellSeconds);
                }
            }

            if (lateral)
            {
                string id = string.IsNullOrWhiteSpace(lateralScopeId)
                    ? TrafficScopeIds.Lateral
                    : lateralScopeId;

                if (!runtime.TryGetScope(id, out lateralScope))
                {
                    lateralScope = runtime.CreateScope<BrainContext, LateralCommand>(id);
                    PopulateDefaultLateralScope(lateralScope, selectorMinDwellSeconds);
                }
            }

            if (routing)
            {
                string id = string.IsNullOrWhiteSpace(routingScopeId)
                    ? TrafficScopeIds.Routing
                    : routingScopeId;

                if (!runtime.TryGetScope(id, out routingScope))
                {
                    routingScope = runtime.CreateScope<BrainContext, RoutingCommand>(id);
                    PopulateDefaultRoutingScope(routingScope, selectorMinDwellSeconds);
                }
            }

            return new RegisteredTrafficScopes(longitudinalScope, lateralScope, routingScope);
        }

        public static BrainScope<BrainContext, LongitudinalCommand> CreateDefaultLongitudinalScope(
            string scopeId = TrafficScopeIds.Longitudinal,
            float minDwellSeconds = 1.0f)
        {
            var scope = new BrainScope<BrainContext, LongitudinalCommand>(scopeId);
            PopulateDefaultLongitudinalScope(scope, minDwellSeconds);
            return scope;
        }

        public static BrainScope<BrainContext, LateralCommand> CreateDefaultLateralScope(
            string scopeId = TrafficScopeIds.Lateral,
            float minDwellSeconds = 1.0f)
        {
            var scope = new BrainScope<BrainContext, LateralCommand>(scopeId);
            PopulateDefaultLateralScope(scope, minDwellSeconds);
            return scope;
        }

        public static BrainScope<BrainContext, RoutingCommand> CreateDefaultRoutingScope(
            string scopeId = TrafficScopeIds.Routing,
            float minDwellSeconds = 1.0f)
        {
            var scope = new BrainScope<BrainContext, RoutingCommand>(scopeId);
            PopulateDefaultRoutingScope(scope, minDwellSeconds);
            return scope;
        }

        public static void PopulateDefaultLongitudinalScope(
            BrainScope<BrainContext, LongitudinalCommand> scope,
            float minDwellSeconds = 1.0f)
        {
            if (scope == null)
                throw new ArgumentNullException(nameof(scope));

            var cautious = new CautiousCruiseBrain();
            var normal = new NormalIdmBrain();
            var aggressive = new AggressiveCruiseBrain();
            var selector = new TrafficConditionSpeedSelector { MinDwellSeconds = minDwellSeconds };

            scope.RegisterBrain(CautiousCruiseBrain.DefaultBrainId, cautious.Evaluate);
            scope.RegisterBrain(NormalIdmBrain.DefaultBrainId, normal.Evaluate);
            scope.RegisterBrain(AggressiveCruiseBrain.DefaultBrainId, aggressive.Evaluate);
            scope.RegisterSelector(selector.Select);
        }

        public static void PopulateDefaultLateralScope(
            BrainScope<BrainContext, LateralCommand> scope,
            float minDwellSeconds = 1.0f)
        {
            if (scope == null)
                throw new ArgumentNullException(nameof(scope));

            var keepLane = new KeepLaneBrain();
            var overtake = new CongestionOvertakeBrain();
            var selector = new LaneDensitySelector { MinDwellSeconds = minDwellSeconds };

            scope.RegisterBrain(KeepLaneBrain.DefaultBrainId, keepLane.Evaluate);
            scope.RegisterBrain(CongestionOvertakeBrain.DefaultBrainId, overtake.Evaluate);
            scope.RegisterSelector(selector.Select);
        }

        public static void PopulateDefaultRoutingScope(
            BrainScope<BrainContext, RoutingCommand> scope,
            float minDwellSeconds = 1.0f)
        {
            if (scope == null)
                throw new ArgumentNullException(nameof(scope));

            var followRoute = new FollowPlannedRouteBrain();
            var leastCongested = new LeastCongestedTurnBrain();
            var selector = new JunctionFlowSelector { MinDwellSeconds = minDwellSeconds };

            scope.RegisterBrain(FollowPlannedRouteBrain.DefaultBrainId, followRoute.Evaluate);
            scope.RegisterBrain(LeastCongestedTurnBrain.DefaultBrainId, leastCongested.Evaluate);
            scope.RegisterSelector(selector.Select);
        }
    }
}
