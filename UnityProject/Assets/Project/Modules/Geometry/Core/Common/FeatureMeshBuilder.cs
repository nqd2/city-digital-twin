using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using static Project.Geometry.Core.Common.FeatureMeshPrimitives;

namespace Project.Geometry.Core.Common
{
    /// <summary>
    /// Pure C# worker-safe parametric 3D mesh generator producing categorized <see cref="MeshBlueprint"/>
    /// buckets for every physical feature class (H2a–H2d), a toggleable technical overlay mesh, and
    /// 100%-coverage <see cref="FeatureTraceEntry"/> diagnostics.
    /// Zero UnityEngine.Mesh / GameObject / RNG calls.
    /// </summary>
    public static class FeatureMeshBuilder
    {
        private struct MeshCountSnapshot
        {
            public int Vertices;
            public int Triangles;
        }

        public static void BuildChunkFeatures(
            IReadOnlyList<FeatureRenderRequest> requests,
            ChunkBlueprintSet targetSet,
            bool isLod0,
            CancellationToken cancellationToken = default,
            IPolygonTriangulator2D triangulator = null)
        {
            if (targetSet == null || requests == null || requests.Count == 0) return;

            triangulator ??= EarClippingTriangulator2D.Instance;

            for (int i = 0; i < requests.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FeatureRenderRequest req = requests[i];
                if (req == null) continue;

                ResolvedFeatureDimensions dims = FeatureModelRules.ResolveDimensions(in req);
                FeatureVisualCategory primaryCat = FeatureModelRules.PrimaryCategory(req.ModelType);

                var trace = new FeatureTraceEntry
                {
                    OsmKind = req.OsmKindName ?? string.Empty,
                    OsmId = req.OsmId,
                    PartIndex = req.PartIndex,
                    ModelKindName = req.ModelType.ToString(),
                    Category = primaryCat,
                    RepresentationKind = req.Representation,
                    Reason = req.Reason ?? string.Empty,
                    UsedExplicitHeight = dims.UsedExplicitHeight,
                    UsedExplicitWidth = dims.UsedExplicitWidth
                };

                if (req.Representation == FeatureRepresentationType.SkippedNonFeature ||
                    req.Representation == FeatureRepresentationType.ReusedExistingMesh)
                {
                    targetSet.FeatureTraces.Add(trace);
                    continue;
                }

                if (req.Representation == FeatureRepresentationType.TechnicalToggleLayer)
                {
                    if (isLod0)
                    {
                        MeshBlueprint techBp = EnsureTechnicalOverlay(targetSet);
                        MeshCountSnapshot before = Snapshot(techBp);
                        BuildTechnicalMarker(techBp, req);
                        MeshCountSnapshot after = Snapshot(techBp);
                        trace.VertexCount = after.Vertices - before.Vertices;
                        trace.TriangleCount = after.Triangles - before.Triangles;
                    }
                    else
                    {
                        trace.SkippedForLod = true;
                    }

                    targetSet.FeatureTraces.Add(trace);
                    continue;
                }

                if (!isLod0 && !FeatureModelRules.IsLargeEnoughForLod1(req.ModelType))
                {
                    trace.SkippedForLod = true;
                    targetSet.FeatureTraces.Add(trace);
                    continue;
                }

                Dictionary<FeatureVisualCategory, MeshCountSnapshot> beforeCounts = SnapshotCategories(targetSet.FeatureMeshes);
                DispatchBuild(targetSet, req, in dims, isLod0, triangulator);
                DiffCategories(targetSet.FeatureMeshes, beforeCounts, out int addedVerts, out int addedTris);

                trace.VertexCount = addedVerts;
                trace.TriangleCount = addedTris;
                targetSet.FeatureTraces.Add(trace);
            }
        }

        private static MeshBlueprint GetOrCreate(ChunkBlueprintSet set, FeatureVisualCategory category)
        {
            if (!set.FeatureMeshes.TryGetValue(category, out MeshBlueprint bp) || bp == null)
            {
                bp = new MeshBlueprint($"Feature_{category}", 256);
                set.FeatureMeshes[category] = bp;
            }
            return bp;
        }

        private static MeshBlueprint EnsureTechnicalOverlay(ChunkBlueprintSet set)
        {
            if (set.TechnicalOverlayMesh == null)
            {
                set.TechnicalOverlayMesh = new MeshBlueprint("TechnicalOverlay_Mesh", 128);
            }
            return set.TechnicalOverlayMesh;
        }

        private static void DispatchBuild(
            ChunkBlueprintSet set,
            FeatureRenderRequest req,
            in ResolvedFeatureDimensions dims,
            bool isLod0,
            IPolygonTriangulator2D triangulator)
        {
            float baseY = req.Layer * FeatureModelRules.LayerElevationStep;
            Vector3[] line = GetPrimaryRing(req);
            if (line == null || line.Length == 0) return;

            Vector3 pt = SanitizePoint(line[0], baseY);
            float yawRad = req.HasOrientation
                ? req.OrientationDegrees * Mathf.Deg2Rad
                : InferYawRadians(line, dims.DeterministicVariation * Mathf.PI * 2f);

            switch (req.ModelType)
            {
                // ---- H2a: Transport & Civil ----
                case FeatureModelType.BridgeDeckRailing:
                    BuildBridgeDeckRailing(set, line, baseY, in dims, isLod0);
                    break;
                case FeatureModelType.TunnelPortal:
                    BuildTunnelPortal(set, line, baseY, in dims);
                    break;
                case FeatureModelType.RailwayTrack:
                case FeatureModelType.SubwayTrack:
                    BuildRailwayTrack(set, line, baseY, in dims, isLod0);
                    break;
                case FeatureModelType.RailwayStation:
                    BuildRailwayStation(set, req, pt, baseY, yawRad, in dims, triangulator);
                    break;
                case FeatureModelType.PlatformEdgeOrSurface:
                    BuildPlatformSurface(set, req, pt, baseY, yawRad, in dims, triangulator);
                    break;
                case FeatureModelType.LevelCrossing:
                    BuildLevelCrossing(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.BusStopPole:
                    BuildBusStopPole(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.BusShelter:
                    BuildBusShelter(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.AirportRunwayTaxiway:
                    BuildFlatSurfaceOrRibbon(set, FeatureVisualCategory.AsphaltPaving, req, pt, baseY + 0.04f, dims.Width, 0.12f, yawRad, dims.Depth, triangulator);
                    break;
                case FeatureModelType.RoadMarkingArea:
                    BuildFlatSurfaceOrRibbon(set, FeatureVisualCategory.AsphaltPaving, req, pt, baseY + 0.03f, dims.Width, 0.06f, yawRad, dims.Depth, triangulator);
                    break;
                case FeatureModelType.CrosswalkStripe:
                    BuildCrosswalk(set, pt, baseY + 0.03f, yawRad, in dims);
                    break;
                case FeatureModelType.RumbleStrip:
                    BuildRumbleStrip(set, pt, baseY + 0.02f, yawRad, in dims);
                    break;
                case FeatureModelType.SpeedBump:
                    BuildSpeedBump(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.TollBoothOrGantry:
                    BuildTollBoothOrGantry(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.HighwayTurningCircle:
                    AddCylinderOrFrustum(GetOrCreate(set, FeatureVisualCategory.CivilConcrete), pt, dims.Radius, dims.Radius, 0.10f, 16, 0f, true);
                    break;
                case FeatureModelType.PierOrQuay:
                    BuildPierOrQuay(set, req, line, baseY, in dims, triangulator);
                    break;

                // ---- H2b: Utilities & Street Furniture ----
                case FeatureModelType.PowerPole:
                    BuildPowerPole(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.PowerTower:
                    BuildPowerTower(set, pt, baseY, yawRad, in dims, isLod0);
                    break;
                case FeatureModelType.PowerLine:
                    BuildPowerLine(set, line, baseY + dims.Height, dims.Radius, sagFactor: 0.032f, segs: isLod0 ? 8 : 4);
                    break;
                case FeatureModelType.PowerCableOrMinor:
                    BuildPowerLine(set, line, baseY + dims.Height, dims.Radius, sagFactor: 0.022f, segs: isLod0 ? 6 : 3);
                    break;
                case FeatureModelType.PowerPortal:
                    BuildPowerPortal(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.PowerSubstation:
                    BuildPowerSubstation(set, req, pt, baseY, yawRad, in dims, triangulator);
                    break;
                case FeatureModelType.PowerTransformer:
                    BuildPowerTransformer(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.StreetLamp:
                    BuildStreetLamp(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.StreetCabinet:
                    BuildStreetCabinet(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.TrafficSignal:
                    BuildTrafficSignal(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.TrafficSign:
                    BuildTrafficSign(set, pt, baseY, yawRad, in dims, req.OsmId);
                    break;
                case FeatureModelType.Bench:
                    BuildBench(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.WasteBasket:
                    BuildWasteBasket(set, pt, baseY, in dims);
                    break;
                case FeatureModelType.FireHydrant:
                    BuildFireHydrant(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.SurveillanceCamera:
                    BuildCameraPost(set, pt, baseY, yawRad, in dims, isSpeedCamera: false);
                    break;
                case FeatureModelType.SpeedCamera:
                    BuildCameraPost(set, pt, baseY, yawRad, in dims, isSpeedCamera: true);
                    break;
                case FeatureModelType.TrafficMirror:
                    BuildTrafficMirror(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.UtilityMastOrAntenna:
                    BuildUtilityMast(set, pt, baseY, in dims);
                    break;
                case FeatureModelType.StorageTankOrChimney:
                    BuildStorageTank(set, pt, baseY, in dims);
                    break;
                case FeatureModelType.BarrierFence:
                    BuildFence(set, line, baseY, in dims, isLod0);
                    break;
                case FeatureModelType.BarrierWall:
                    BuildLinearWall(set, FeatureVisualCategory.BuildingPartWall, line, baseY, dims.Width, dims.Height);
                    break;
                case FeatureModelType.RetainingWall:
                    BuildRetainingWall(set, line, baseY, in dims);
                    break;
                case FeatureModelType.BarrierGate:
                    BuildGate(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.BarrierLiftGate:
                    BuildLiftGate(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.BarrierBollard:
                    BuildBollard(set, line, baseY, in dims);
                    break;
                case FeatureModelType.BarrierKerb:
                    BuildLinearWall(set, FeatureVisualCategory.CivilConcrete, line, baseY, dims.Width, dims.Height);
                    break;
                case FeatureModelType.BarrierHedge:
                    BuildLinearWall(set, FeatureVisualCategory.FoliageCanopy, line, baseY, dims.Width, dims.Height);
                    break;
                case FeatureModelType.BarrierJerseyOrGuardRail:
                    BuildGuardRail(set, line, baseY, in dims);
                    break;
                case FeatureModelType.ChargingPoint:
                    BuildChargingPoint(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.Flagpole:
                    BuildFlagpole(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.EntranceMarker:
                    BuildEntranceMarker(set, pt, baseY, yawRad, in dims);
                    break;

                // ---- H2c: Buildings, Services & Public Spaces ----
                case FeatureModelType.BuildingPartVolume:
                    BuildVolumeOrBox(set, FeatureVisualCategory.BuildingPartWall, req, pt, baseY, yawRad, in dims, triangulator);
                    break;
                case FeatureModelType.AttachedPoiSign:
                    BuildAttachedPoiSign(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.StandaloneKioskOrShelter:
                    BuildKioskOrShelter(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.SportsPitchSurface:
                    BuildSportsPitch(set, req, pt, baseY + 0.04f, yawRad, in dims, triangulator);
                    break;
                case FeatureModelType.PlaygroundZone:
                    BuildPlayground(set, req, pt, baseY + 0.04f, yawRad, in dims, triangulator);
                    break;
                case FeatureModelType.SwimmingPool:
                    BuildSwimmingPool(set, req, pt, baseY + 0.02f, yawRad, in dims, triangulator);
                    break;
                case FeatureModelType.GrandstandOrStadium:
                    BuildGrandstand(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.CeremonialGateOrArch:
                    BuildCeremonialArch(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.HistoricMonument:
                    BuildMonument(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.AdvertisingBoard:
                    BuildAdvertisingBoard(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.SolarOrWorksFacility:
                    BuildSolarFacility(set, pt, baseY, yawRad, in dims);
                    break;
                case FeatureModelType.ParkingSurface:
                {
                    float surfY = req.Layer == 0 ? (ChunkMeshBlueprintGenerator.GroundElevationY + 0.020f) : (baseY + 0.03f);
                    BuildFlatSurfaceOrRibbon(set, FeatureVisualCategory.AsphaltPaving, req, pt, surfY, dims.Width, 0.06f, yawRad, dims.Depth, triangulator);
                    break;
                }

                // ---- H2d: Nature & Remaining ----
                case FeatureModelType.WaterwayChannel:
                    BuildWaterwayChannel(set, line, baseY, in dims);
                    break;
                case FeatureModelType.WaterwayEmbankmentOrDam:
                    BuildRetainingWall(set, line, baseY, in dims);
                    break;
                case FeatureModelType.TreeSingle:
                    BuildSingleTree(set, pt, baseY, in dims, isLod0);
                    break;
                case FeatureModelType.TreeRow:
                    BuildTreeRow(set, line, baseY, in dims, isLod0);
                    break;
                case FeatureModelType.ShrubCluster:
                    BuildShrubCluster(set, pt, baseY, in dims);
                    break;
                case FeatureModelType.WoodlandCanopyArea:
                    BuildWoodlandCanopy(set, req, pt, baseY, in dims, isLod0, triangulator);
                    break;
                case FeatureModelType.GrassOrFarmlandArea:
                case FeatureModelType.WetlandOrSandOrMudArea:
                case FeatureModelType.CemeteryGround:
                {
                    float groundY = req.Layer == 0 ? (ChunkMeshBlueprintGenerator.GroundElevationY + 0.015f) : (baseY + 0.02f);
                    BuildFlatSurfaceOrRibbon(set, FeatureVisualCategory.NaturalGround, req, pt, groundY, dims.Width, 0.05f, yawRad, dims.Depth, triangulator);
                    break;
                }
                case FeatureModelType.GolfFeature:
                {
                    float groundY = req.Layer == 0 ? (ChunkMeshBlueprintGenerator.GroundElevationY + 0.020f) : (baseY + 0.03f);
                    BuildFlatSurfaceOrRibbon(set, FeatureVisualCategory.SportsSurface, req, pt, groundY, dims.Width, 0.05f, yawRad, dims.Depth, triangulator);
                    break;
                }
                case FeatureModelType.ConstructionSite:
                {
                    float groundY = req.Layer == 0 ? (ChunkMeshBlueprintGenerator.GroundElevationY + 0.020f) : (baseY + 0.03f);
                    BuildFlatSurfaceOrRibbon(set, FeatureVisualCategory.SignalAmber, req, pt, groundY, dims.Width, 0.08f, yawRad, dims.Depth, triangulator);
                    break;
                }
                case FeatureModelType.RockOrPeakOrSaddle:
                    BuildRockFormation(set, pt, baseY, in dims);
                    break;
                case FeatureModelType.WaterWellOrTap:
                    BuildWaterWell(set, pt, baseY, in dims);
                    break;
                case FeatureModelType.HelipadOrApron:
                    BuildHelipad(set, pt, baseY + 0.05f, in dims);
                    break;
            }
        }

        // ============================================================
        // H2a — Transport & Civil Builders
        // ============================================================

        private static void BuildBridgeDeckRailing(ChunkBlueprintSet set, Vector3[] line, float baseY, in ResolvedFeatureDimensions dims, bool isLod0)
        {
            var concrete = GetOrCreate(set, FeatureVisualCategory.CivilConcrete);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            float halfW = Mathf.Max(2.0f, dims.Width * 0.5f);
            float railH = Mathf.Max(0.9f, dims.Height);

            if (line.Length >= 2)
            {
                // Bridge deck underside slab + side girders
                AddRibbon(concrete, line, baseY - 0.55f, halfW * 2f, 0.45f);
                Vector3[] leftEdge = OffsetPolyline(line, -halfW);
                Vector3[] rightEdge = OffsetPolyline(line, halfW);
                AddRibbon(steel, leftEdge, baseY - 0.35f, 0.28f, 0.65f);
                AddRibbon(steel, rightEdge, baseY - 0.35f, 0.28f, 0.65f);
                // Top handrail bars
                AddRibbon(steel, leftEdge, baseY + railH - 0.08f, 0.12f, 0.10f);
                AddRibbon(steel, rightEdge, baseY + railH - 0.08f, 0.12f, 0.10f);

                if (isLod0)
                {
                    AddPostsAlongPolyline(steel, leftEdge, baseY, railH, 0.07f, 3.0f);
                    AddPostsAlongPolyline(steel, rightEdge, baseY, railH, 0.07f, 3.0f);
                }
            }
            else
            {
                Vector3 p = SanitizePoint(line[0], baseY);
                AddBox(concrete, p + new Vector3(0f, -0.35f, 0f), new Vector3(dims.Width, 0.5f, 4.0f), 0f);
                AddBox(steel, p + new Vector3(-halfW, railH * 0.5f, 0f), new Vector3(0.14f, railH, 4.0f), 0f);
                AddBox(steel, p + new Vector3(halfW, railH * 0.5f, 0f), new Vector3(0.14f, railH, 4.0f), 0f);
            }
        }

        private static void BuildTunnelPortal(ChunkBlueprintSet set, Vector3[] line, float baseY, in ResolvedFeatureDimensions dims)
        {
            var concrete = GetOrCreate(set, FeatureVisualCategory.CivilConcrete);
            if (line.Length >= 2)
            {
                Vector3 start = SanitizePoint(line[0], baseY);
                Vector3 end = SanitizePoint(line[line.Length - 1], baseY);
                Vector3 dir = FlattenNorm(line[1] - line[0]);
                Vector3 endDir = FlattenNorm(line[line.Length - 2] - line[line.Length - 1]);
                AddArchPortal(concrete, start, dir, dims.Width, dims.Height, dims.Depth);
                if ((end - start).sqrMagnitude > 4.0f)
                {
                    AddArchPortal(concrete, end, endDir, dims.Width, dims.Height, dims.Depth);
                }
            }
            else
            {
                AddArchPortal(concrete, SanitizePoint(line[0], baseY), Vector3.forward, dims.Width, dims.Height, dims.Depth);
            }
        }

        private static void BuildRailwayTrack(ChunkBlueprintSet set, Vector3[] line, float baseY, in ResolvedFeatureDimensions dims, bool isLod0)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var wood = GetOrCreate(set, FeatureVisualCategory.TimberWood);
            float halfGauge = Mathf.Max(0.4f, dims.Width * 0.5f);

            if (line.Length >= 2)
            {
                Vector3[] leftRail = OffsetPolyline(line, -halfGauge);
                Vector3[] rightRail = OffsetPolyline(line, halfGauge);
                AddRibbon(steel, leftRail, baseY + 0.14f, 0.11f, 0.16f);
                AddRibbon(steel, rightRail, baseY + 0.14f, 0.11f, 0.16f);

                if (isLod0)
                {
                    AddSleepersAlongPolyline(wood, line, baseY + 0.04f, dims.Width + 0.9f, 0.24f, 0.14f, 0.85f);
                }
            }
            else
            {
                Vector3 p = SanitizePoint(line[0], baseY);
                AddBox(wood, p + new Vector3(0f, 0.06f, 0f), new Vector3(dims.Width + 0.9f, 0.12f, 2.0f), 0f);
                AddBox(steel, p + new Vector3(-halfGauge, 0.18f, 0f), new Vector3(0.11f, 0.16f, 2.0f), 0f);
                AddBox(steel, p + new Vector3(halfGauge, 0.18f, 0f), new Vector3(0.11f, 0.16f, 2.0f), 0f);
            }
        }

        private static void BuildRailwayStation(ChunkBlueprintSet set, FeatureRenderRequest req, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims, IPolygonTriangulator2D triangulator)
        {
            var concrete = GetOrCreate(set, FeatureVisualCategory.CivilConcrete);
            var glass = GetOrCreate(set, FeatureVisualCategory.GlassCanopy);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);

            if (IsClosedPolygon(req.Rings))
            {
                AddPolygonPrism(concrete, req.Rings[0], GetHoles(req.Rings, req.RingRoles), baseY, 1.1f, triangulator);
                AddPolygonPrism(glass, req.Rings[0], GetHoles(req.Rings, req.RingRoles), baseY + 4.4f, 0.35f, triangulator);
                return;
            }

            AddBox(concrete, pt + new Vector3(0f, 0.55f, 0f), new Vector3(dims.Width, 1.1f, dims.Depth), yawRad);
            AddBox(glass, pt + new Vector3(0f, dims.Height, 0f), new Vector3(dims.Width * 0.95f, 0.35f, dims.Depth * 0.95f), yawRad);
            float colX = dims.Width * 0.38f;
            float colZ = dims.Depth * 0.38f;
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 off = RotateY(new Vector3(sx * colX, 0f, sz * colZ), yawRad);
                AddCylinderOrFrustum(steel, pt + off + new Vector3(0f, 1.1f, 0f), 0.16f, 0.14f, dims.Height - 1.1f, 8, 0f, true);
            }
        }

        private static void BuildPlatformSurface(ChunkBlueprintSet set, FeatureRenderRequest req, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims, IPolygonTriangulator2D triangulator)
        {
            var concrete = GetOrCreate(set, FeatureVisualCategory.CivilConcrete);
            var accent = GetOrCreate(set, FeatureVisualCategory.SignalAmber);
            if (IsClosedPolygon(req.Rings))
            {
                AddPolygonPrism(concrete, req.Rings[0], GetHoles(req.Rings, req.RingRoles), baseY, dims.Height, triangulator);
            }
            else if (req.Rings != null && req.Rings.Length > 0 && req.Rings[0] != null && req.Rings[0].Length >= 2)
            {
                AddRibbon(concrete, req.Rings[0], baseY, dims.Width, dims.Height);
                AddRibbon(accent, OffsetPolyline(req.Rings[0], dims.Width * 0.42f), baseY + dims.Height, 0.28f, 0.04f);
            }
            else
            {
                AddBox(concrete, pt + new Vector3(0f, dims.Height * 0.5f, 0f), new Vector3(dims.Width, dims.Height, dims.Depth), yawRad);
                Vector3 edgeOff = RotateY(new Vector3(dims.Width * 0.44f, dims.Height + 0.02f, 0f), yawRad);
                AddBox(accent, pt + edgeOff, new Vector3(0.26f, 0.04f, dims.Depth), yawRad);
            }
        }

        private static void BuildLevelCrossing(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var concrete = GetOrCreate(set, FeatureVisualCategory.CivilConcrete);
            var red = GetOrCreate(set, FeatureVisualCategory.SignalRed);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            AddBox(concrete, pt + new Vector3(0f, 0.06f, 0f), new Vector3(dims.Width, 0.12f, dims.Depth), yawRad);
            Vector3 postOff = RotateY(new Vector3(dims.Width * 0.52f, 0f, 0f), yawRad);
            AddCylinderOrFrustum(steel, pt + postOff, 0.07f, 0.07f, 2.8f, 8, 0f, true);
            AddBox(red, pt + postOff + new Vector3(0f, 2.5f, 0f), new Vector3(0.95f, 0.16f, 0.08f), yawRad + 0.785f);
            AddBox(red, pt + postOff + new Vector3(0f, 2.5f, 0f), new Vector3(0.95f, 0.16f, 0.08f), yawRad - 0.785f);
        }

        private static void BuildBusStopPole(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var accent = GetOrCreate(set, FeatureVisualCategory.TransitAccent);
            AddCylinderOrFrustum(steel, pt, 0.055f, 0.05f, dims.Height, 8, 0f, true);
            Vector3 signOff = RotateY(new Vector3(dims.Width * 0.55f, dims.Height - 0.35f, 0f), yawRad);
            AddBox(accent, pt + signOff, new Vector3(dims.Width, 0.62f, 0.08f), yawRad);
        }

        private static void BuildBusShelter(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var glass = GetOrCreate(set, FeatureVisualCategory.GlassCanopy);
            var wood = GetOrCreate(set, FeatureVisualCategory.TimberWood);
            var accent = GetOrCreate(set, FeatureVisualCategory.TransitAccent);

            float hw = dims.Width * 0.45f;
            float hd = dims.Depth * 0.45f;
            float h = dims.Height;

            // 4 corner posts
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 off = RotateY(new Vector3(sx * hw, 0f, sz * hd), yawRad);
                AddCylinderOrFrustum(steel, pt + off, 0.065f, 0.06f, h, 8, 0f, true);
            }
            // Cantilevered pitched roof + fascia band
            AddBox(glass, pt + new Vector3(0f, h + 0.08f, 0f), new Vector3(dims.Width + 0.35f, 0.14f, dims.Depth + 0.45f), yawRad);
            Vector3 fasciaOff = RotateY(new Vector3(0f, h + 0.12f, hd + 0.2f), yawRad);
            AddBox(accent, pt + fasciaOff, new Vector3(dims.Width + 0.36f, 0.22f, 0.08f), yawRad);
            // Back glass panel
            Vector3 backOff = RotateY(new Vector3(0f, h * 0.5f, -hd), yawRad);
            AddBox(glass, pt + backOff, new Vector3(dims.Width * 0.9f, h * 0.72f, 0.08f), yawRad);
            // Integrated passenger bench inside shelter
            Vector3 benchOff = RotateY(new Vector3(0f, 0.48f, -hd + 0.36f), yawRad);
            AddBox(wood, pt + benchOff, new Vector3(dims.Width * 0.65f, 0.09f, 0.42f), yawRad);
        }

        private static void BuildCrosswalk(ChunkBlueprintSet set, Vector3 pt, float y, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var accent = GetOrCreate(set, FeatureVisualCategory.TransitAccent);
            const int stripeCount = 5;
            float spacing = dims.Width / stripeCount;
            for (int i = 0; i < stripeCount; i++)
            {
                float xOff = -dims.Width * 0.5f + spacing * (i + 0.5f);
                Vector3 p = new Vector3(pt.x, y, pt.z) + RotateY(new Vector3(xOff, 0f, 0f), yawRad);
                AddBox(accent, p, new Vector3(spacing * 0.55f, 0.05f, dims.Depth), yawRad);
            }
        }

        private static void BuildRumbleStrip(ChunkBlueprintSet set, Vector3 pt, float y, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var amber = GetOrCreate(set, FeatureVisualCategory.SignalAmber);
            for (int i = 0; i < 3; i++)
            {
                float zOff = (i - 1) * 0.45f;
                Vector3 p = new Vector3(pt.x, y, pt.z) + RotateY(new Vector3(0f, 0f, zOff), yawRad);
                AddBox(amber, p, new Vector3(dims.Width, 0.06f, 0.22f), yawRad);
            }
        }

        private static void BuildSpeedBump(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var amber = GetOrCreate(set, FeatureVisualCategory.SignalAmber);
            AddBox(amber, pt + new Vector3(0f, dims.Height * 0.5f, 0f), new Vector3(dims.Width, dims.Height, dims.Depth), yawRad);
        }

        private static void BuildTollBoothOrGantry(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var concrete = GetOrCreate(set, FeatureVisualCategory.CivilConcrete);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var accent = GetOrCreate(set, FeatureVisualCategory.TransitAccent);
            float hw = dims.Width * 0.5f;
            AddBox(concrete, pt + RotateY(new Vector3(-hw, dims.Height * 0.5f, 0f), yawRad), new Vector3(1.1f, dims.Height, 1.8f), yawRad);
            AddBox(concrete, pt + RotateY(new Vector3(hw, dims.Height * 0.5f, 0f), yawRad), new Vector3(1.1f, dims.Height, 1.8f), yawRad);
            AddBox(steel, pt + new Vector3(0f, dims.Height, 0f), new Vector3(dims.Width + 1.4f, 0.85f, dims.Depth), yawRad);
            AddBox(accent, pt + new Vector3(0f, 1.4f, 0f), new Vector3(1.8f, 2.8f, 2.2f), yawRad);
        }

        private static void BuildPierOrQuay(ChunkBlueprintSet set, FeatureRenderRequest req, Vector3[] line, float baseY, in ResolvedFeatureDimensions dims, IPolygonTriangulator2D triangulator)
        {
            var wood = GetOrCreate(set, FeatureVisualCategory.TimberWood);
            var concrete = GetOrCreate(set, FeatureVisualCategory.CivilConcrete);
            if (IsClosedPolygon(req.Rings))
            {
                AddPolygonPrism(wood, req.Rings[0], GetHoles(req.Rings, req.RingRoles), baseY, dims.Height, triangulator);
            }
            else if (line.Length >= 2)
            {
                AddRibbon(wood, line, baseY + dims.Height * 0.5f, dims.Width, 0.35f);
                AddPostsAlongPolyline(concrete, OffsetPolyline(line, -dims.Width * 0.38f), baseY - 1.2f, dims.Height + 1.2f, 0.22f, 4.0f);
                AddPostsAlongPolyline(concrete, OffsetPolyline(line, dims.Width * 0.38f), baseY - 1.2f, dims.Height + 1.2f, 0.22f, 4.0f);
            }
            else
            {
                Vector3 p = SanitizePoint(line[0], baseY);
                AddBox(wood, p + new Vector3(0f, dims.Height, 0f), new Vector3(dims.Width, 0.32f, dims.Depth), 0f);
            }
        }

        // ============================================================
        // H2b — Utilities & Street Furniture Builders
        // ============================================================

        private static void BuildPowerPole(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var poleMat = GetOrCreate(set, FeatureVisualCategory.UtilityConcrete);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            float h = dims.Height;
            AddCylinderOrFrustum(poleMat, pt, dims.Radius, dims.Radius * 0.62f, h, 8, 0f, true);
            // Dual crossarms + ceramic insulator nubs
            AddBox(steel, pt + new Vector3(0f, h - 0.8f, 0f), new Vector3(dims.Width, 0.14f, 0.14f), yawRad);
            AddBox(steel, pt + new Vector3(0f, h - 1.9f, 0f), new Vector3(dims.Width * 0.85f, 0.12f, 0.12f), yawRad);
            for (int i = -1; i <= 1; i += 2)
            {
                Vector3 insOff = RotateY(new Vector3(i * dims.Width * 0.42f, h - 0.65f, 0f), yawRad);
                AddCylinderOrFrustum(steel, pt + insOff, 0.06f, 0.05f, 0.22f, 6, 0f, true);
            }
        }

        private static void BuildPowerTower(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims, bool isLod0)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            float h = dims.Height;
            float baseSpread = dims.Radius;
            float topSpread = baseSpread * 0.34f;

            // 4 tapering lattice corner legs
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 b = pt + RotateY(new Vector3(sx * baseSpread, 0f, sz * baseSpread), yawRad);
                Vector3 t = pt + RotateY(new Vector3(sx * topSpread, h, sz * topSpread), yawRad);
                AddBeam(steel, b, t, isLod0 ? 0.22f : 0.32f);
            }

            // Horizontal lattice bracing rings
            int tiers = isLod0 ? 4 : 2;
            for (int k = 1; k <= tiers; k++)
            {
                float frac = (float)k / tiers;
                float y = h * frac;
                float s = Mathf.Lerp(baseSpread, topSpread, frac);
                AddBox(steel, pt + new Vector3(0f, y, 0f), new Vector3(s * 2f, 0.22f, s * 2f), yawRad);
            }

            // Dual high-voltage crossarms
            AddBox(steel, pt + new Vector3(0f, h * 0.72f, 0f), new Vector3(dims.Width * 1.4f, 0.34f, 0.42f), yawRad);
            AddBox(steel, pt + new Vector3(0f, h * 0.88f, 0f), new Vector3(dims.Width * 1.15f, 0.30f, 0.38f), yawRad);
        }

        private static void BuildPowerLine(ChunkBlueprintSet set, Vector3[] line, float yAttach, float radius, float sagFactor, int segs)
        {
            var cable = GetOrCreate(set, FeatureVisualCategory.PowerLineCable);
            if (line.Length < 2) return;
            for (int i = 0; i < line.Length - 1; i++)
            {
                Vector3 p0 = new Vector3(line[i].x, yAttach, line[i].z);
                Vector3 p1 = new Vector3(line[i + 1].x, yAttach, line[i + 1].z);
                float span = Vector3.Distance(p0, p1);
                if (span < 0.5f || !IsFinite(p0) || !IsFinite(p1)) continue;
                float sag = Mathf.Clamp(span * sagFactor, 0.25f, 4.5f);
                AddCatenaryWire(cable, p0, p1, sag, Mathf.Max(0.05f, radius), segs);
            }
        }

        private static void BuildPowerPortal(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            float hw = dims.Width * 0.5f;
            AddCylinderOrFrustum(steel, pt + RotateY(new Vector3(-hw, 0f, 0f), yawRad), 0.22f, 0.16f, dims.Height, 8, 0f, true);
            AddCylinderOrFrustum(steel, pt + RotateY(new Vector3(hw, 0f, 0f), yawRad), 0.22f, 0.16f, dims.Height, 8, 0f, true);
            AddBox(steel, pt + new Vector3(0f, dims.Height - 0.3f, 0f), new Vector3(dims.Width + 0.6f, 0.45f, 0.45f), yawRad);
        }

        private static void BuildPowerSubstation(ChunkBlueprintSet set, FeatureRenderRequest req, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims, IPolygonTriangulator2D triangulator)
        {
            var concrete = GetOrCreate(set, FeatureVisualCategory.UtilityConcrete);
            var accent = GetOrCreate(set, FeatureVisualCategory.TransitAccent);
            if (IsClosedPolygon(req.Rings))
            {
                AddPolygonPrism(concrete, req.Rings[0], GetHoles(req.Rings, req.RingRoles), baseY, 0.35f, triangulator);
            }
            AddBox(accent, pt + new Vector3(0f, dims.Height * 0.5f, 0f), new Vector3(dims.Width * 0.65f, dims.Height, dims.Depth * 0.5f), yawRad);
        }

        private static void BuildPowerTransformer(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var accent = GetOrCreate(set, FeatureVisualCategory.TransitAccent);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            AddBox(accent, pt + new Vector3(0f, dims.Height * 0.45f, 0f), new Vector3(dims.Width, dims.Height * 0.9f, dims.Depth), yawRad);
            AddCylinderOrFrustum(steel, pt + new Vector3(0f, dims.Height * 0.9f, 0f), 0.12f, 0.08f, 0.55f, 6, 0f, true);
        }

        private static void BuildStreetLamp(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var amber = GetOrCreate(set, FeatureVisualCategory.SignalAmber);
            AddCylinderOrFrustum(steel, pt, 0.10f, 0.055f, dims.Height, 8, 0f, true);
            Vector3 armEnd = pt + RotateY(new Vector3(dims.Width * 0.85f, dims.Height + 0.35f, 0f), yawRad);
            AddBeam(steel, pt + new Vector3(0f, dims.Height - 0.15f, 0f), armEnd, 0.07f);
            AddBox(amber, armEnd + new Vector3(0f, -0.06f, 0f), new Vector3(0.45f, 0.12f, 0.24f), yawRad);
        }

        private static void BuildStreetCabinet(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var accent = GetOrCreate(set, FeatureVisualCategory.TransitAccent);
            var concrete = GetOrCreate(set, FeatureVisualCategory.CivilConcrete);
            AddBox(concrete, pt + new Vector3(0f, 0.08f, 0f), new Vector3(dims.Width + 0.14f, 0.16f, dims.Depth + 0.14f), yawRad);
            AddBox(accent, pt + new Vector3(0f, dims.Height * 0.5f + 0.12f, 0f), new Vector3(dims.Width, dims.Height, dims.Depth), yawRad);
        }

        private static void BuildTrafficSignal(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var accent = GetOrCreate(set, FeatureVisualCategory.TransitAccent);
            var red = GetOrCreate(set, FeatureVisualCategory.SignalRed);
            var amber = GetOrCreate(set, FeatureVisualCategory.SignalAmber);
            var green = GetOrCreate(set, FeatureVisualCategory.SignalGreen);

            AddCylinderOrFrustum(steel, pt, 0.14f, 0.10f, dims.Height, 8, 0f, true);
            Vector3 armTip = pt + RotateY(new Vector3(dims.Width, dims.Height - 0.4f, 0f), yawRad);
            AddBeam(steel, pt + new Vector3(0f, dims.Height - 0.55f, 0f), armTip, 0.11f);
            Vector3 housingPos = pt + RotateY(new Vector3(dims.Width * 0.85f, dims.Height - 0.72f, 0f), yawRad);
            AddBox(accent, housingPos, new Vector3(0.42f, 1.05f, 0.36f), yawRad);
            // 3 distinct lens aspects
            Vector3 fwd = RotateY(new Vector3(0f, 0f, 0.19f), yawRad);
            AddSphereOrDome(red, housingPos + new Vector3(0f, 0.30f, 0f) + fwd, 0.11f, 0.11f, 0.08f, 6, 4);
            AddSphereOrDome(amber, housingPos + fwd, 0.11f, 0.11f, 0.08f, 6, 4);
            AddSphereOrDome(green, housingPos + new Vector3(0f, -0.30f, 0f) + fwd, 0.11f, 0.11f, 0.08f, 6, 4);
        }

        private static void BuildTrafficSign(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims, ulong osmId)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            int shape = (int)(osmId % 3UL);
            AddCylinderOrFrustum(steel, pt, 0.045f, 0.04f, dims.Height, 6, 0f, true);
            Vector3 platePos = pt + new Vector3(0f, dims.Height - 0.25f, 0f);
            if (shape == 0)
            {
                AddBox(GetOrCreate(set, FeatureVisualCategory.SignalRed), platePos, new Vector3(dims.Width, dims.Width, 0.06f), yawRad);
            }
            else if (shape == 1)
            {
                AddCylinderOrFrustum(GetOrCreate(set, FeatureVisualCategory.TransitAccent), platePos + new Vector3(0f, -0.25f, 0f), dims.Width * 0.52f, dims.Width * 0.52f, 0.08f, 8, yawRad, true);
            }
            else
            {
                AddBox(GetOrCreate(set, FeatureVisualCategory.SignalAmber), platePos, new Vector3(dims.Width * 0.9f, dims.Width * 0.9f, 0.06f), yawRad + 0.785f);
            }
        }

        private static void BuildBench(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var wood = GetOrCreate(set, FeatureVisualCategory.TimberWood);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            AddBox(wood, pt + new Vector3(0f, 0.45f, 0f), new Vector3(dims.Width, 0.09f, dims.Depth * 0.85f), yawRad);
            Vector3 backOff = RotateY(new Vector3(0f, 0.74f, -dims.Depth * 0.34f), yawRad);
            AddBox(wood, pt + backOff, new Vector3(dims.Width, 0.34f, 0.08f), yawRad);
            for (int sx = -1; sx <= 1; sx += 2)
            {
                Vector3 legOff = RotateY(new Vector3(sx * dims.Width * 0.40f, 0.22f, 0f), yawRad);
                AddBox(steel, pt + legOff, new Vector3(0.10f, 0.44f, dims.Depth * 0.78f), yawRad);
            }
        }

        private static void BuildWasteBasket(ChunkBlueprintSet set, Vector3 pt, float baseY, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var wood = GetOrCreate(set, FeatureVisualCategory.TimberWood);
            AddCylinderOrFrustum(wood, pt, dims.Radius * 0.85f, dims.Radius, dims.Height * 0.88f, 8, 0f, true);
            AddCylinderOrFrustum(steel, pt + new Vector3(0f, dims.Height * 0.88f, 0f), dims.Radius * 1.05f, dims.Radius * 0.9f, 0.12f, 8, 0f, true);
        }

        private static void BuildFireHydrant(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var red = GetOrCreate(set, FeatureVisualCategory.SignalRed);
            AddCylinderOrFrustum(red, pt, dims.Radius * 1.15f, dims.Radius * 0.9f, dims.Height * 0.78f, 8, 0f, true);
            AddSphereOrDome(red, pt + new Vector3(0f, dims.Height * 0.80f, 0f), dims.Radius * 0.95f, dims.Radius * 0.95f, dims.Radius * 0.95f, 8, 5);
            Vector3 nozzleOff = RotateY(new Vector3(dims.Radius * 1.05f, dims.Height * 0.52f, 0f), yawRad);
            AddBox(red, pt + nozzleOff, new Vector3(0.18f, 0.14f, 0.14f), yawRad);
        }

        private static void BuildCameraPost(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims, bool isSpeedCamera)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var headMat = GetOrCreate(set, isSpeedCamera ? FeatureVisualCategory.SignalAmber : FeatureVisualCategory.TransitAccent);
            AddCylinderOrFrustum(steel, pt, 0.065f, 0.055f, dims.Height, 8, 0f, true);
            Vector3 headOff = RotateY(new Vector3(0f, dims.Height + 0.12f, 0.22f), yawRad);
            AddBox(headMat, pt + headOff, new Vector3(dims.Width, isSpeedCamera ? 0.48f : 0.22f, dims.Depth), yawRad);
        }

        private static void BuildTrafficMirror(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var amber = GetOrCreate(set, FeatureVisualCategory.SignalAmber);
            AddCylinderOrFrustum(steel, pt, 0.05f, 0.045f, dims.Height, 8, 0f, true);
            AddCylinderOrFrustum(amber, pt + new Vector3(0f, dims.Height - 0.15f, 0f), dims.Radius, dims.Radius, 0.10f, 10, yawRad, true);
        }

        private static void BuildUtilityMast(ChunkBlueprintSet set, Vector3 pt, float baseY, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var red = GetOrCreate(set, FeatureVisualCategory.SignalRed);
            AddCylinderOrFrustum(steel, pt, dims.Radius, dims.Radius * 0.35f, dims.Height, 8, 0f, true);
            AddSphereOrDome(red, pt + new Vector3(0f, dims.Height + 0.2f, 0f), 0.24f, 0.24f, 0.24f, 6, 4);
        }

        private static void BuildStorageTank(ChunkBlueprintSet set, Vector3 pt, float baseY, in ResolvedFeatureDimensions dims)
        {
            var concrete = GetOrCreate(set, FeatureVisualCategory.UtilityConcrete);
            AddCylinderOrFrustum(concrete, pt, dims.Radius, dims.Radius * 0.96f, dims.Height, 12, 0f, true);
            AddSphereOrDome(concrete, pt + new Vector3(0f, dims.Height, 0f), dims.Radius * 0.96f, dims.Radius * 0.22f, dims.Radius * 0.96f, 12, 4);
        }

        private static void BuildFence(ChunkBlueprintSet set, Vector3[] line, float baseY, in ResolvedFeatureDimensions dims, bool isLod0)
        {
            var wood = GetOrCreate(set, FeatureVisualCategory.TimberWood);
            if (line.Length < 2)
            {
                AddBox(wood, SanitizePoint(line[0], baseY) + new Vector3(0f, dims.Height * 0.5f, 0f), new Vector3(2.0f, dims.Height, 0.12f), 0f);
                return;
            }
            AddRibbon(wood, line, baseY + dims.Height * 0.32f, 0.08f, 0.10f);
            AddRibbon(wood, line, baseY + dims.Height * 0.80f, 0.08f, 0.10f);
            if (isLod0)
            {
                AddPostsAlongPolyline(wood, line, baseY, dims.Height, 0.08f, 2.5f);
            }
        }

        private static void BuildLinearWall(ChunkBlueprintSet set, FeatureVisualCategory cat, Vector3[] line, float baseY, float width, float height)
        {
            var bp = GetOrCreate(set, cat);
            if (line.Length >= 2)
            {
                AddRibbon(bp, line, baseY + height * 0.5f, width, height);
            }
            else
            {
                AddBox(bp, SanitizePoint(line[0], baseY) + new Vector3(0f, height * 0.5f, 0f), new Vector3(2.0f, height, width), 0f);
            }
        }

        private static void BuildRetainingWall(ChunkBlueprintSet set, Vector3[] line, float baseY, in ResolvedFeatureDimensions dims)
        {
            var concrete = GetOrCreate(set, FeatureVisualCategory.CivilConcrete);
            if (line.Length >= 2)
            {
                AddRibbon(concrete, line, baseY + dims.Height * 0.5f, dims.Width, dims.Height);
                AddRibbon(concrete, line, baseY + dims.Height + 0.10f, dims.Width + 0.25f, 0.20f);
            }
            else
            {
                Vector3 p = SanitizePoint(line[0], baseY);
                AddBox(concrete, p + new Vector3(0f, dims.Height * 0.5f, 0f), new Vector3(4.0f, dims.Height, dims.Width), 0f);
            }
        }

        private static void BuildGate(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            float hw = dims.Width * 0.5f;
            AddBox(steel, pt + RotateY(new Vector3(-hw, dims.Height * 0.5f, 0f), yawRad), new Vector3(0.22f, dims.Height, 0.22f), yawRad);
            AddBox(steel, pt + RotateY(new Vector3(hw, dims.Height * 0.5f, 0f), yawRad), new Vector3(0.22f, dims.Height, 0.22f), yawRad);
            AddBox(steel, pt + new Vector3(0f, dims.Height * 0.52f, 0f), new Vector3(dims.Width, dims.Height * 0.85f, 0.10f), yawRad);
        }

        private static void BuildLiftGate(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var red = GetOrCreate(set, FeatureVisualCategory.SignalRed);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            Vector3 pivot = pt + RotateY(new Vector3(-dims.Width * 0.5f, 0f, 0f), yawRad);
            AddBox(steel, pivot + new Vector3(0f, dims.Height * 0.5f, 0f), new Vector3(0.28f, dims.Height, 0.28f), yawRad);
            AddBox(red, pt + new Vector3(0f, dims.Height * 0.88f, 0f), new Vector3(dims.Width, 0.14f, 0.12f), yawRad);
        }

        private static void BuildBollard(ChunkBlueprintSet set, Vector3[] line, float baseY, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            for (int i = 0; i < line.Length; i++)
            {
                Vector3 p = SanitizePoint(line[i], baseY);
                AddCylinderOrFrustum(steel, p, dims.Radius, dims.Radius * 0.9f, dims.Height, 8, 0f, true);
            }
        }

        private static void BuildGuardRail(ChunkBlueprintSet set, Vector3[] line, float baseY, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            if (line.Length >= 2)
            {
                AddRibbon(steel, line, baseY + dims.Height * 0.72f, 0.14f, 0.30f);
                AddPostsAlongPolyline(steel, line, baseY, dims.Height * 0.82f, 0.08f, 2.5f);
            }
            else
            {
                AddBox(steel, SanitizePoint(line[0], baseY) + new Vector3(0f, dims.Height * 0.5f, 0f), new Vector3(2.0f, dims.Height, dims.Width), 0f);
            }
        }

        private static void BuildChargingPoint(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var green = GetOrCreate(set, FeatureVisualCategory.SignalGreen);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            AddBox(steel, pt + new Vector3(0f, dims.Height * 0.5f, 0f), new Vector3(dims.Width, dims.Height, dims.Depth), yawRad);
            AddBox(green, pt + new Vector3(0f, dims.Height - 0.16f, 0f), new Vector3(dims.Width + 0.04f, 0.24f, dims.Depth + 0.04f), yawRad);
        }

        private static void BuildFlagpole(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var red = GetOrCreate(set, FeatureVisualCategory.SignalRed);
            AddCylinderOrFrustum(steel, pt, dims.Radius, dims.Radius * 0.45f, dims.Height, 8, 0f, true);
            Vector3 flagOff = RotateY(new Vector3(dims.Width * 0.5f, dims.Height - 0.55f, 0f), yawRad);
            AddBox(red, pt + flagOff, new Vector3(dims.Width, 0.88f, 0.05f), yawRad);
        }

        private static void BuildEntranceMarker(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            AddBox(steel, pt + new Vector3(0f, dims.Height * 0.5f, 0f), new Vector3(dims.Width, dims.Height, 0.18f), yawRad);
        }

        // ============================================================
        // H2c — Buildings, Services & Public Spaces Builders
        // ============================================================

        private static void BuildVolumeOrBox(ChunkBlueprintSet set, FeatureVisualCategory cat, FeatureRenderRequest req, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims, IPolygonTriangulator2D triangulator)
        {
            var bp = GetOrCreate(set, cat);
            if (IsClosedPolygon(req.Rings))
            {
                AddPolygonPrism(bp, req.Rings[0], GetHoles(req.Rings, req.RingRoles), baseY, dims.Height, triangulator);
            }
            else
            {
                AddBox(bp, pt + new Vector3(0f, dims.Height * 0.5f, 0f), new Vector3(dims.Width, dims.Height, dims.Depth), yawRad);
            }
        }

        private static void BuildAttachedPoiSign(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var sign = GetOrCreate(set, FeatureVisualCategory.PoiSignboard);
            // Compact fascia signboard mounted at shopfront height (3.1m) flush with host wall (0.16m depth)
            AddBox(sign, pt + new Vector3(0f, 3.1f, 0f), new Vector3(dims.Width, dims.Height, dims.Depth), yawRad);
        }

        private static void BuildKioskOrShelter(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var glass = GetOrCreate(set, FeatureVisualCategory.GlassCanopy);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            AddBox(glass, pt + new Vector3(0f, dims.Height * 0.45f, 0f), new Vector3(dims.Width, dims.Height * 0.9f, dims.Depth), yawRad);
            AddBox(steel, pt + new Vector3(0f, dims.Height, 0f), new Vector3(dims.Width + 0.5f, 0.22f, dims.Depth + 0.5f), yawRad);
        }

        private static void BuildSportsPitch(ChunkBlueprintSet set, FeatureRenderRequest req, Vector3 pt, float y, float yawRad, in ResolvedFeatureDimensions dims, IPolygonTriangulator2D triangulator)
        {
            BuildFlatSurfaceOrRibbon(set, FeatureVisualCategory.SportsSurface, req, pt, y, dims.Width, 0.08f, yawRad, dims.Depth, triangulator);
        }

        private static void BuildPlayground(ChunkBlueprintSet set, FeatureRenderRequest req, Vector3 pt, float y, float yawRad, in ResolvedFeatureDimensions dims, IPolygonTriangulator2D triangulator)
        {
            BuildFlatSurfaceOrRibbon(set, FeatureVisualCategory.SportsSurface, req, pt, y, dims.Width, 0.08f, yawRad, dims.Depth, triangulator);
            var amber = GetOrCreate(set, FeatureVisualCategory.SignalAmber);
            AddBox(amber, pt + new Vector3(0f, 1.4f, 0f), new Vector3(2.2f, 2.2f, 2.2f), yawRad);
        }

        private static void BuildSwimmingPool(ChunkBlueprintSet set, FeatureRenderRequest req, Vector3 pt, float y, float yawRad, in ResolvedFeatureDimensions dims, IPolygonTriangulator2D triangulator)
        {
            var water = GetOrCreate(set, FeatureVisualCategory.WaterSurface);
            var concrete = GetOrCreate(set, FeatureVisualCategory.CivilConcrete);
            if (IsClosedPolygon(req.Rings))
            {
                AddPolygonSurface(water, req.Rings[0], GetHoles(req.Rings, req.RingRoles), y + 0.08f, triangulator);
            }
            else
            {
                AddBox(concrete, pt + new Vector3(0f, 0.10f, 0f), new Vector3(dims.Width + 1.2f, 0.20f, dims.Depth + 1.2f), yawRad);
                AddBox(water, pt + new Vector3(0f, 0.14f, 0f), new Vector3(dims.Width, 0.14f, dims.Depth), yawRad);
            }
        }

        private static void BuildGrandstand(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var wall = GetOrCreate(set, FeatureVisualCategory.BuildingPartWall);
            const int tiers = 4;
            for (int t = 0; t < tiers; t++)
            {
                float frac = (float)(t + 1) / tiers;
                float tierH = dims.Height * frac;
                float zOff = (t - (tiers - 1) * 0.5f) * (dims.Depth / tiers);
                Vector3 pos = pt + RotateY(new Vector3(0f, tierH * 0.5f, zOff), yawRad);
                AddBox(wall, pos, new Vector3(dims.Width, tierH, dims.Depth / tiers + 0.1f), yawRad);
            }
        }

        private static void BuildCeremonialArch(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var wall = GetOrCreate(set, FeatureVisualCategory.BuildingPartWall);
            Vector3 fwd = RotateY(Vector3.forward, yawRad);
            AddArchPortal(wall, pt, fwd, dims.Width, dims.Height, dims.Depth);
        }

        private static void BuildMonument(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var wall = GetOrCreate(set, FeatureVisualCategory.BuildingPartWall);
            AddBox(wall, pt + new Vector3(0f, 0.45f, 0f), new Vector3(dims.Width, 0.9f, dims.Depth), yawRad);
            AddCylinderOrFrustum(wall, pt + new Vector3(0f, 0.9f, 0f), dims.Width * 0.28f, dims.Width * 0.10f, dims.Height - 0.9f, 4, yawRad + 0.785f, true);
        }

        private static void BuildAdvertisingBoard(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            var sign = GetOrCreate(set, FeatureVisualCategory.PoiSignboard);
            AddCylinderOrFrustum(steel, pt, 0.14f, 0.12f, dims.Height * 0.65f, 8, 0f, true);
            AddBox(sign, pt + new Vector3(0f, dims.Height * 0.78f, 0f), new Vector3(dims.Width, dims.Height * 0.48f, dims.Depth), yawRad);
        }

        private static void BuildSolarFacility(ChunkBlueprintSet set, Vector3 pt, float baseY, float yawRad, in ResolvedFeatureDimensions dims)
        {
            var glass = GetOrCreate(set, FeatureVisualCategory.GlassCanopy);
            var steel = GetOrCreate(set, FeatureVisualCategory.SteelMetal);
            AddBox(steel, pt + new Vector3(0f, 0.45f, 0f), new Vector3(dims.Width * 0.8f, 0.9f, dims.Depth * 0.8f), yawRad);
            AddBox(glass, pt + new Vector3(0f, 1.05f, 0f), new Vector3(dims.Width, 0.14f, dims.Depth), yawRad);
        }

        // ============================================================
        // H2d — Nature & Remaining Builders
        // ============================================================

        private static void BuildWaterwayChannel(ChunkBlueprintSet set, Vector3[] line, float baseY, in ResolvedFeatureDimensions dims)
        {
            var water = GetOrCreate(set, FeatureVisualCategory.WaterSurface);
            if (line.Length >= 2)
            {
                AddRibbon(water, line, baseY - 0.08f, dims.Width, 0.14f);
            }
            else
            {
                AddBox(water, SanitizePoint(line[0], baseY) + new Vector3(0f, -0.05f, 0f), new Vector3(dims.Width, 0.12f, dims.Width), 0f);
            }
        }

        private static void BuildSingleTree(ChunkBlueprintSet set, Vector3 pt, float baseY, in ResolvedFeatureDimensions dims, bool isLod0)
        {
            var trunk = GetOrCreate(set, FeatureVisualCategory.TimberWood);
            var foliage = GetOrCreate(set, FeatureVisualCategory.FoliageCanopy);
            float trunkH = dims.Height * 0.45f;
            float trunkR = Mathf.Clamp(dims.Radius * 0.10f, 0.12f, 0.42f);
            AddCylinderOrFrustum(trunk, pt, trunkR * 1.2f, trunkR * 0.8f, trunkH, isLod0 ? 8 : 5, 0f, true);

            // Multi-tier organic canopy
            int lon = isLod0 ? 8 : 5;
            int lat = isLod0 ? 5 : 3;
            AddSphereOrDome(foliage, pt + new Vector3(0f, trunkH + dims.Radius * 0.55f, 0f), dims.Radius, dims.Radius * 0.85f, dims.Radius, lon, lat);
            if (isLod0)
            {
                AddSphereOrDome(foliage, pt + new Vector3(0f, trunkH + dims.Radius * 1.15f, 0f), dims.Radius * 0.72f, dims.Radius * 0.68f, dims.Radius * 0.72f, 7, 4);
            }
        }

        private static void BuildTreeRow(ChunkBlueprintSet set, Vector3[] line, float baseY, in ResolvedFeatureDimensions dims, bool isLod0)
        {
            if (line.Length == 1)
            {
                BuildSingleTree(set, SanitizePoint(line[0], baseY), baseY, in dims, isLod0);
                return;
            }
            float spacing = Mathf.Max(5.5f, dims.Radius * 2.5f);
            var points = SamplePointsAlongPolyline(line, baseY, spacing);
            for (int i = 0; i < points.Count; i++)
            {
                BuildSingleTree(set, points[i], baseY, in dims, isLod0);
            }
        }

        private static void BuildShrubCluster(ChunkBlueprintSet set, Vector3 pt, float baseY, in ResolvedFeatureDimensions dims)
        {
            var foliage = GetOrCreate(set, FeatureVisualCategory.FoliageCanopy);
            AddSphereOrDome(foliage, pt + new Vector3(0f, dims.Height * 0.4f, 0f), dims.Radius, dims.Height * 0.55f, dims.Radius, 7, 4);
            AddSphereOrDome(foliage, pt + new Vector3(dims.Radius * 0.55f, dims.Height * 0.32f, 0f), dims.Radius * 0.68f, dims.Height * 0.42f, dims.Radius * 0.68f, 6, 3);
        }

        private static void BuildWoodlandCanopy(ChunkBlueprintSet set, FeatureRenderRequest req, Vector3 pt, float baseY, in ResolvedFeatureDimensions dims, bool isLod0, IPolygonTriangulator2D triangulator)
        {
            var foliage = GetOrCreate(set, FeatureVisualCategory.FoliageCanopy);
            if (IsClosedPolygon(req.Rings))
            {
                AddPolygonPrism(foliage, req.Rings[0], GetHoles(req.Rings, req.RingRoles), baseY + 1.2f, dims.Height * 0.55f, triangulator);
            }
            else
            {
                BuildSingleTree(set, pt, baseY, in dims, isLod0);
            }
        }

        private static void BuildRockFormation(ChunkBlueprintSet set, Vector3 pt, float baseY, in ResolvedFeatureDimensions dims)
        {
            var ground = GetOrCreate(set, FeatureVisualCategory.NaturalGround);
            AddSphereOrDome(ground, pt + new Vector3(0f, dims.Height * 0.35f, 0f), dims.Radius, dims.Height * 0.6f, dims.Radius * 0.85f, 7, 4);
        }

        private static void BuildWaterWell(ChunkBlueprintSet set, Vector3 pt, float baseY, in ResolvedFeatureDimensions dims)
        {
            var concrete = GetOrCreate(set, FeatureVisualCategory.UtilityConcrete);
            var water = GetOrCreate(set, FeatureVisualCategory.WaterSurface);
            AddCylinderOrFrustum(concrete, pt, dims.Radius, dims.Radius, dims.Height, 10, 0f, true);
            AddCylinderOrFrustum(water, pt + new Vector3(0f, dims.Height - 0.15f, 0f), dims.Radius * 0.78f, dims.Radius * 0.78f, 0.18f, 10, 0f, true);
        }

        private static void BuildHelipad(ChunkBlueprintSet set, Vector3 pt, float y, in ResolvedFeatureDimensions dims)
        {
            var asphalt = GetOrCreate(set, FeatureVisualCategory.AsphaltPaving);
            var accent = GetOrCreate(set, FeatureVisualCategory.SignalAmber);
            AddCylinderOrFrustum(asphalt, pt, dims.Radius, dims.Radius, dims.Height, 16, 0f, true);
            AddBox(accent, new Vector3(pt.x, y + dims.Height + 0.02f, pt.z), new Vector3(dims.Radius * 0.16f, 0.04f, dims.Radius * 0.72f), 0f);
            AddBox(accent, new Vector3(pt.x - dims.Radius * 0.25f, y + dims.Height + 0.02f, pt.z), new Vector3(dims.Radius * 0.14f, 0.04f, dims.Radius * 0.72f), 0f);
            AddBox(accent, new Vector3(pt.x + dims.Radius * 0.25f, y + dims.Height + 0.02f, pt.z), new Vector3(dims.Radius * 0.14f, 0.04f, dims.Radius * 0.72f), 0f);
        }

        private static void BuildTechnicalMarker(MeshBlueprint techBp, FeatureRenderRequest req)
        {
            Vector3[] line = GetPrimaryRing(req);
            if (line == null || line.Length == 0) return;
            float baseY = req.Layer * FeatureModelRules.LayerElevationStep + 0.35f;
            if (line.Length >= 2)
            {
                AddRibbon(techBp, line, baseY, 0.35f, 0.20f);
            }
            else
            {
                Vector3 p = SanitizePoint(line[0], baseY);
                AddCylinderOrFrustum(techBp, p, 0.35f, 0.05f, 1.4f, 6, 0f, true);
            }
        }

        private static void BuildFlatSurfaceOrRibbon(
            ChunkBlueprintSet set,
            FeatureVisualCategory cat,
            FeatureRenderRequest req,
            Vector3 pt,
            float y,
            float width,
            float thickness,
            float yawRad,
            float depth,
            IPolygonTriangulator2D triangulator)
        {
            var bp = GetOrCreate(set, cat);
            if (IsClosedPolygon(req.Rings))
            {
                AddPolygonSurface(bp, req.Rings[0], GetHoles(req.Rings, req.RingRoles), y, triangulator);
            }
            else if (req.Rings != null && req.Rings.Length > 0 && req.Rings[0] != null && req.Rings[0].Length >= 2)
            {
                AddRibbon(bp, req.Rings[0], y, width, thickness);
            }
            else
            {
                AddBox(bp, new Vector3(pt.x, y + thickness * 0.5f, pt.z), new Vector3(width, thickness, depth), yawRad);
            }
        }

        private static MeshCountSnapshot Snapshot(MeshBlueprint bp)
        {
            if (bp == null) return default;
            int tris = 0;
            for (int i = 0; i < bp.SubmeshTriangles.Count; i++) tris += bp.SubmeshTriangles[i].Count / 3;
            return new MeshCountSnapshot { Vertices = bp.Vertices.Count, Triangles = tris };
        }

        private static Dictionary<FeatureVisualCategory, MeshCountSnapshot> SnapshotCategories(Dictionary<FeatureVisualCategory, MeshBlueprint> map)
        {
            var snap = new Dictionary<FeatureVisualCategory, MeshCountSnapshot>(map.Count);
            foreach (var kv in map) snap[kv.Key] = Snapshot(kv.Value);
            return snap;
        }

        private static void DiffCategories(
            Dictionary<FeatureVisualCategory, MeshBlueprint> map,
            Dictionary<FeatureVisualCategory, MeshCountSnapshot> before,
            out int addedVerts,
            out int addedTris)
        {
            addedVerts = 0;
            addedTris = 0;
            foreach (var kv in map)
            {
                MeshCountSnapshot now = Snapshot(kv.Value);
                before.TryGetValue(kv.Key, out MeshCountSnapshot prev);
                addedVerts += now.Vertices - prev.Vertices;
                addedTris += now.Triangles - prev.Triangles;
            }
        }
    }
}
