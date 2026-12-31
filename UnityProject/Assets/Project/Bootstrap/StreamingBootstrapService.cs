using System;
using System.Collections.Generic;
using System.IO;
using Project.Configuration.Hanoi;
using Project.Map.Osm;
using Project.RoadNetwork;
using Project.Traffic;
using Project.Traffic.Meso;
using Project.WorldStreaming.Data;
using Project.WorldStreaming.Geometry;
using Project.WorldStreaming.Residency;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Simulation;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.Bootstrap
{
    public sealed class OfflineBakeSummary
    {
        public string OutputDirectory = string.Empty;
        public string SnapshotId = string.Empty;
        public float ChunkSizeMeters;
        public int MinChunkX;
        public int MaxChunkX;
        public int MinChunkZ;
        public int MaxChunkZ;
        public int IndexedChunkCount;
        public int VerifiedChunkChecksumCount;
        public int ElementCount;
        public int TotalRoadSegments;
        public int TotalLanes;
        public int TotalJunctions;
        public int TotalBuildings;
        public int TotalLosslessFeatures;
        public long PackSizeBytes;
    }

    /// <summary>
    /// Stateless bootstrap and offline-bake service supporting <see cref="WorldStreamingManager"/>:
    /// offline store path resolution, PBF/OSMP baking with CRC verification, regional material provider
    /// construction, and local stitched traffic bootstrap from ready streaming topology.
    /// </summary>
    internal static class StreamingBootstrapService
    {
        public static OfflineBakeSummary BakeOfflineStoreFromPbfFile(
            string pbfPath,
            string outputStoreDir,
            double originLatitude = OsmPbfReader.DefaultHanoiOriginLat,
            double originLongitude = OsmPbfReader.DefaultHanoiOriginLon,
            float chunkSizeMeters = WorldChunkGrid.DefaultChunkSizeMeters)
        {
            ProjectedOsmDocument doc = OsmPbfReader.ReadProjectedFile(pbfPath, originLatitude, originLongitude);
            OfflineStoreBakeReport report = OfflineChunkStore.BakeFromProjectedDocument(doc, outputStoreDir, chunkSizeMeters);
            int verified = VerifyStoreChecksums(outputStoreDir);
            return ToBakeSummary(report, verified);
        }

        public static OfflineBakeSummary BakeOfflineStoreFromProjectedFile(
            string projectedBinPath,
            string outputStoreDir,
            float chunkSizeMeters = WorldChunkGrid.DefaultChunkSizeMeters)
        {
            if (string.IsNullOrWhiteSpace(projectedBinPath) || !File.Exists(projectedBinPath))
            {
                throw new FileNotFoundException($"Projected OSMP binary file not found: {projectedBinPath}", projectedBinPath);
            }

            OfflineStoreBakeReport report;
            using (var fs = new FileStream(projectedBinPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            {
                report = OfflineChunkStore.BakeFromProjectedStream(
                    fs,
                    outputStoreDir,
                    chunkSizeMeters,
                    RoadWidthCalibrationMode.VietnamUrbanRealistic);
            }

            int verifiedChunks = VerifyStoreChecksums(outputStoreDir);
            return ToBakeSummary(report, verifiedChunks);
        }

        public static string ResolveOfflineStorePath(string configuredPath)
        {
            if (Path.IsPathRooted(configuredPath))
                return Path.GetFullPath(configuredPath);

            string streamingCandidate = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, configuredPath));
            if (Directory.Exists(streamingCandidate))
                return streamingCandidate;

            string projectCandidate = Path.GetFullPath(Path.Combine(Application.dataPath, "..", configuredPath));
            if (Directory.Exists(projectCandidate))
                return projectCandidate;

            return streamingCandidate;
        }

        public static ChunkMaterialProviders BuildMaterialProviders(
            HanoiMaterialCatalog materialCatalog,
            HanoiFeatureCatalog featureCatalog,
            bool showTechnicalOverlay)
        {
            if (materialCatalog == null && featureCatalog == null)
            {
                return new ChunkMaterialProviders();
            }

            return new ChunkMaterialProviders
            {
                Roads = materialCatalog,
                Buildings = materialCatalog,
                VertexColorShader = Shader.Find("Hanoi/VertexColorLit"),
                BuildingVariants = materialCatalog,
                BuildingVariantMeshes = materialCatalog,
                BuildingPrefabs = materialCatalog,
                Environment = materialCatalog,
                StreetDressing = materialCatalog,
                Features = featureCatalog,
                ShowTechnicalOverlay = showTechnicalOverlay
            };
        }

        public static void ConfigureTrafficForOfflineStore(
            TrafficSimulationManager trafficManager,
            int targetVehicles,
            uint randomSeed)
        {
            if (trafficManager == null) return;

            trafficManager.AutoStart = false;
            trafficManager.SetTargetVehicleCount(targetVehicles);
            trafficManager.Config.RandomSeed = randomSeed;
            if (trafficManager.IsInitialized)
            {
                trafficManager.ClearSimulation();
            }
        }

        public static void TryBootstrapLocalTraffic(
            WorldStreamingController controller,
            TrafficSimulationManager trafficManager,
            SimulationResidencyCoordinator simResidency,
            StreamingAnchorState anchor,
            in ChunkResidencyPolicy policy,
            uint offlineRandomSeed,
            bool enableVoronoiMesoOnSwap,
            List<ChunkCoord> readySimWindowScratch,
            Action onSimulationInitialized,
            ref bool pendingOfflineTrafficBootstrap,
            ref bool pendingJumpReinitialize)
        {
            if (controller == null || trafficManager == null)
            {
                pendingOfflineTrafficBootstrap = false;
                pendingJumpReinitialize = false;
                return;
            }

            if (trafficManager.IsInitialized && !pendingJumpReinitialize)
            {
                pendingOfflineTrafficBootstrap = false;
                return;
            }

            controller.CollectReadySimulationWindowChunks(anchor, in policy, readySimWindowScratch);
            if (readySimWindowScratch.Count == 0)
            {
                return;
            }

            RoadNetworkData localStitched = controller.Topology.BuildStitchedNetwork(readySimWindowScratch);
            if (localStitched.Lanes == null || localStitched.Lanes.Count == 0)
            {
                // Roadless area: remain waiting quietly without crashing; once viewer moves to roaded chunks, traffic initializes.
                return;
            }

            if (offlineRandomSeed != 0u)
            {
                trafficManager.Config.RandomSeed = offlineRandomSeed;
            }

            // Keep the whole local graph, but give through roads more trips than side streets.
            trafficManager.Config.WeightDemandByRoadCapacity = true;
            trafficManager.InitializeSimulation(localStitched);
            onSimulationInitialized?.Invoke();

            if (trafficManager.IsInitialized && simResidency != null)
            {
                simResidency.Reset();
                simResidency.Window.Evaluate(anchor, controller.Grid, in policy, controller.Topology);
                simResidency.Window.MarkEpochCommitted(controller.Topology.TopologyRevision, readySimWindowScratch);

                if (enableVoronoiMesoOnSwap && trafficManager.Engine != null && trafficManager.Engine.MesoCoordinator == null)
                {
                    trafficManager.Engine.SetMesoCoordinator(new VoronoiMesoCoordinator(trafficManager.Engine.Graph));
                }
            }

            pendingOfflineTrafficBootstrap = false;
            pendingJumpReinitialize = false;
        }

        private static int VerifyStoreChecksums(string outputStoreDir)
        {
            using (var store = new OfflineChunkStore(outputStoreDir))
            {
                return store.VerifyAllChunkChecksums();
            }
        }

        private static OfflineBakeSummary ToBakeSummary(OfflineStoreBakeReport report, int verifiedChunks)
        {
            return new OfflineBakeSummary
            {
                OutputDirectory = report.OutputDirectory,
                SnapshotId = report.SnapshotId,
                ChunkSizeMeters = report.ChunkSizeMeters,
                MinChunkX = report.MinChunkX,
                MaxChunkX = report.MaxChunkX,
                MinChunkZ = report.MinChunkZ,
                MaxChunkZ = report.MaxChunkZ,
                IndexedChunkCount = report.IndexedChunkCount,
                VerifiedChunkChecksumCount = verifiedChunks,
                ElementCount = report.ElementCount,
                TotalRoadSegments = report.TotalRoadSegments,
                TotalLanes = report.TotalLanes,
                TotalJunctions = report.TotalJunctions,
                TotalBuildings = report.TotalBuildings,
                TotalLosslessFeatures = report.TotalLosslessFeatures,
                PackSizeBytes = report.PackSizeBytes
            };
        }
    }
}
