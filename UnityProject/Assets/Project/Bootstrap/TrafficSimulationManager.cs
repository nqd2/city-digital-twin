using Project.Configuration.Hanoi;
using Project.Traffic;
using Project.Visualization.Rendering;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

namespace Project.Bootstrap
{
    /// <summary>
    /// Concrete MonoBehaviour runtime entry point wiring TrafficSimulationHostBehaviour (Project.Traffic)
    /// to GPU-instanced vehicle/signal rendering, no-texture wireframe rendering, and Scene-view gizmos
    /// from Project.Visualization.
    /// </summary>
    [DisallowMultipleComponent]
    [MovedFrom(true, "Project.Runtime.Traffic", "Project.Runtime.Traffic", "TrafficSimulationManager")]
    public class TrafficSimulationManager : TrafficSimulationHostBehaviour
    {
        [Header("Hanoi V2 Visuals")]
        [Tooltip("Optional HanoiMaterialCatalog supplying V2 3D vehicle meshes (motorbike, sedan, truck, bus).")]
        public HanoiMaterialCatalog MaterialCatalog;

        private TrafficVisualRenderer _renderer;
        private TrafficLaneWireframeRenderer _wireframeRenderer;

        protected override void OnInitializeRenderers()
        {
            if (RenderVehicles)
            {
                _renderer = CreateVehicleRenderer();
            }
        }

        private TrafficVisualRenderer CreateVehicleRenderer()
        {
            var renderer = new TrafficVisualRenderer
            {
                UseInstanceColors = ColorVehiclesByBrain
            };
            if (MaterialCatalog != null)
            {
                renderer.SetVehicleMeshes(
                    MaterialCatalog.MotorbikeMesh,
                    MaterialCatalog.SedanMesh,
                    MaterialCatalog.TruckMesh,
                    MaterialCatalog.BusMesh);
            }
            return renderer;
        }

        protected override void OnRenderFrame()
        {
            TrafficSimulationEngine engine = Engine;
            if (engine == null || !engine.IsInitialized) return;

            if (RenderVehicles)
            {
                if (_renderer == null)
                {
                    _renderer = CreateVehicleRenderer();
                }

                // Honor the legacy host tint switch without changing serialized manager settings.
                _renderer.BrainRoleProvider = BrainRoleProvider;
                _renderer.UseInstanceColors = ColorVehiclesByBrain || (BrainRoleProvider?.IsBrainTintRequested ?? false);
                _renderer.Render(engine, ShowSignalBeacons);
            }

            if (NoTextureLaneView)
            {
                if (_wireframeRenderer == null)
                {
                    _wireframeRenderer = new TrafficLaneWireframeRenderer();
                }

                _wireframeRenderer.Render(engine, true);
            }
            else if (_wireframeRenderer != null)
            {
                _wireframeRenderer.Render(engine, false);
            }
        }

        protected override void OnDrawDebugGizmos()
        {
            TrafficSimulationEngine engine = Engine;
            if (engine == null || !engine.IsInitialized) return;

            TrafficDebugOverlay.DrawGizmos(
                engine,
                ShowLaneCenterlines,
                ShowCongestionHeatmap,
                ShowJunctionCurves,
                ShowSampleRoutes);
        }

        protected override void OnDisposeRenderers()
        {
            _renderer?.Dispose();
            _renderer = null;

            _wireframeRenderer?.Dispose();
            _wireframeRenderer = null;
        }
    }
}
