using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;
using Project.Foundation.Spatial;
using Project.Map.Client;
using Project.Import.Osm;
using Project.RoadNetwork;
using Project.Configuration.Hanoi;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Environment;
using Project.Geometry.Editor.Hanoi;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Editor Window for configuring center coordinates (lat/lon), radius, Overpass API import,
    /// local OSM parsing, and generating procedural road meshes, colliders, and NavMesh (F-01, F-08).
    /// </summary>
    [MovedFrom(true, "Project.Editor", "Project.Editor", "RoadNetworkEditorWindow")]
    public class RoadNetworkEditorWindow : EditorWindow
    {
        // Input Source Mode
        private int _inputMode = 0; // 0: GPS Coordinates & Radius, 1: Local OSM XML File, 2: Road Network Asset
        private readonly string[] _inputModeTabs = new[]
        {
            "GPS & Radius (Overpass)",
            "Local OSM File",
            "Saved Asset"
        };

        // Coordinates & Radius (F-01)
        [SerializeField] private double _latitude = 20.996300;
        [SerializeField] private double _longitude = 105.808000;
        [SerializeField] private float _radiusMeters = 400.0f;
        [SerializeField] private int _selectedPresetIndex = 1;
        [SerializeField] private bool _forceRefresh = false;
        [SerializeField] private bool _includeBuildings = true;
        [SerializeField] private bool _includeVegetation = true;
        [SerializeField] private RoadWidthCalibrationMode _widthCalibration = RoadWidthCalibrationMode.VietnamUrbanRealistic;
        [SerializeField] private float _roadWidthScale = 1.0f;

        // Local File Mode
        [SerializeField] private string _localFilePath = "";

        // Saved Asset Mode
        [SerializeField] private RoadNetworkAsset _networkAsset;

        // Active Parsed Model
        private RoadNetworkData _currentData;

        // Generation Options (F-02, F-07)
        [SerializeField] private bool _generateColliders = true;
        [SerializeField] private bool _generateMarkings = true;
        [SerializeField] private bool _generateJunctions = true;
        [SerializeField] private bool _generateBuildings = true;
        [SerializeField] private bool _generateSidewalks = true;
        [SerializeField] private bool _autoFillStreetBuildings = true;
        [SerializeField] private bool _enableServiceAlleyInfill = true;
        [SerializeField] private bool _enableInteriorBlockInfill = true;
        [SerializeField] private bool _generateWater = true;
        [SerializeField] private bool _generateLandAreas = true;
        [SerializeField] private bool _generateTrees = true;
        [SerializeField] private bool _generateGroundPlane = true;
        [SerializeField] private GroundImageryProvider _groundImagery = GroundImageryProvider.EsriWorldImagery;
        [SerializeField] private BuildingStyleMode _buildingStyle = BuildingStyleMode.HanoiHybrid;
        [SerializeField] private float _nightLights = 0.0f;
        [SerializeField] private bool _applyHanoiSky = true;
        [SerializeField] private HanoiLightingPreset _lightingPreset = HanoiLightingPreset.HanoiSoftDaylight;
        [SerializeField] private bool _bakeNavMesh = true;
        [SerializeField] private bool _setupTrafficSimulation = true;
        [SerializeField] private int _initialVehicleCount = 200;
        [SerializeField] private float _meshSpacing = 5.0f;

        // Remote data source (Auto = Overpass mirrors, then official OSM API v0.6)
        [SerializeField] private OsmDataSource _dataSource = OsmDataSource.Auto;
        private static readonly string[] DataSourceLabels = new[]
        {
            "Auto (Overpass → OSM API v0.6)",
            "Overpass API only",
            "OSM API v0.6 only (api.openstreetmap.org)"
        };

        private readonly RoadNetworkAsyncFetcher _fetcher = new RoadNetworkAsyncFetcher();
        private RoadNetworkSceneSetupService _sceneSetup;
        private Vector2 _scrollPos;

        [MenuItem("OSM2Unity/Road Geometry Generator", false, 10)]
        public static void OpenWindow()
        {
            var window = GetWindow<RoadNetworkEditorWindow>("Road Geometry");
            window.minSize = new Vector2(420, 520);
            window.Show();
        }

        private void OnEnable()
        {
            _sceneSetup = new RoadNetworkSceneSetupService();
            _fetcher.InitializeCache();
        }

        private void OnDisable()
        {
            _fetcher.CancelAndDetach();
        }

        private void OnGUI()
        {
            _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("OSM2Unity Road Geometry Generator", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Nhập tọa độ trung tâm (Lat/Lon) và bán kính (Radius) để tải dữ liệu OpenStreetMap hoặc chọn file cục bộ, sinh lưới đường 3D, vạch kẻ làn và bake NavMesh.", MessageType.Info);

            EditorGUILayout.Space(6);
            _inputMode = GUILayout.Toolbar(_inputMode, _inputModeTabs, GUILayout.Height(26));
            EditorGUILayout.Space(8);

            switch (_inputMode)
            {
                case 0:
                    DrawCoordinatesPanel();
                    break;
                case 1:
                    DrawLocalFilePanel();
                    break;
                case 2:
                    DrawAssetPanel();
                    break;
            }

            EditorGUILayout.Space(10);
            DrawGenerationOptionsPanel();

            EditorGUILayout.Space(10);
            DrawActionButtons();

            EditorGUILayout.Space(10);
            DrawDataSummaryPanel();

            EditorGUILayout.EndScrollView();
        }

        private void DrawCoordinatesPanel()
        {
            EditorGUILayout.LabelField("1. Geographic Area & Coordinates (F-01)", EditorStyles.boldLabel);

            // Preset Selector
            EditorGUI.BeginChangeCheck();
            int newPreset = EditorGUILayout.Popup("Location Preset", _selectedPresetIndex, OsmLocationPresets.Names);
            if (EditorGUI.EndChangeCheck())
            {
                _selectedPresetIndex = newPreset;
                if (OsmLocationPresets.TryGetFixedLocation(_selectedPresetIndex, out var preset))
                {
                    _latitude = preset.Latitude;
                    _longitude = preset.Longitude;
                    _radiusMeters = preset.Radius;
                    GUI.FocusControl(null);
                }
            }

            EditorGUILayout.Space(4);

            // Latitude Input
            EditorGUI.BeginChangeCheck();
            _latitude = EditorGUILayout.DoubleField("Center Latitude (°)", _latitude);
            if (EditorGUI.EndChangeCheck())
            {
                _selectedPresetIndex = 0; // Set to custom
            }

            // Longitude Input
            EditorGUI.BeginChangeCheck();
            _longitude = EditorGUILayout.DoubleField("Center Longitude (°)", _longitude);
            if (EditorGUI.EndChangeCheck())
            {
                _selectedPresetIndex = 0;
            }

            // Radius Input
            EditorGUI.BeginChangeCheck();
            _radiusMeters = EditorGUILayout.Slider("Radius (Meters)", _radiusMeters, 100.0f, 3000.0f);
            if (EditorGUI.EndChangeCheck())
            {
                _selectedPresetIndex = 0;
            }

            // Quick Radius buttons
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PrefixLabel("Quick Radius");
            if (GUILayout.Button("250m", EditorStyles.miniButtonLeft)) { _radiusMeters = 250f; _selectedPresetIndex = 0; }
            if (GUILayout.Button("500m", EditorStyles.miniButtonMid)) { _radiusMeters = 500f; _selectedPresetIndex = 0; }
            if (GUILayout.Button("1000m", EditorStyles.miniButtonMid)) { _radiusMeters = 1000f; _selectedPresetIndex = 0; }
            if (GUILayout.Button("1500m", EditorStyles.miniButtonRight)) { _radiusMeters = 1500f; _selectedPresetIndex = 0; }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4);
            _dataSource = (OsmDataSource)EditorGUILayout.Popup("Data Source", (int)_dataSource, DataSourceLabels);
            _forceRefresh = EditorGUILayout.Toggle("Force Refresh (Bypass Cache)", _forceRefresh);
            _includeBuildings = EditorGUILayout.Toggle("Include Building Footprints", _includeBuildings);
            _includeVegetation = EditorGUILayout.Toggle("Include Water, Parks & Vegetation (IRL)", _includeVegetation);

            // Cache status
            var req = new GeoAreaRequest(_latitude, _longitude, _radiusMeters, _includeBuildings, _includeVegetation);
            if (_fetcher.TryGetCacheStatus(req, out bool hasCache))
            {
                if (hasCache)
                {
                    EditorGUILayout.HelpBox("✓ Local Cache: Đã có sẵn file OSM trong cache (tải tức thì & hoạt động offline).", MessageType.Info);
                }
                else
                {
                    string srcText = _dataSource == OsmDataSource.OsmApi
                        ? "OSM API v0.6 (api.openstreetmap.org)"
                        : _dataSource == OsmDataSource.Overpass
                            ? "Overpass API"
                            : "Overpass API (tự động chuyển sang OSM API v0.6 nếu Overpass quá tải)";
                    EditorGUILayout.HelpBox($"🌐 Sẽ tải dữ liệu bản đồ từ {srcText} và lưu vào cache.", MessageType.None);
                }
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginDisabledGroup(_fetcher.IsBusy);
            if (GUILayout.Button("Fetch OSM Data", GUILayout.Height(30)))
            {
                FetchFromOverpass(andGenerate: false);
            }
            if (GUILayout.Button("Fetch & Generate All-in-One", GUILayout.Height(30)))
            {
                FetchFromOverpass(andGenerate: true);
            }
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawLocalFilePanel()
        {
            EditorGUILayout.LabelField("1. Local OpenStreetMap XML File", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            _localFilePath = EditorGUILayout.TextField("OSM File Path", _localFilePath);
            if (GUILayout.Button("Browse...", GUILayout.Width(70)))
            {
                string path = EditorUtility.OpenFilePanel("Select OSM XML File", "Assets", "osm,xml");
                if (!string.IsNullOrEmpty(path))
                {
                    _localFilePath = path;
                }
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Quick Golden Synthetic Fixtures:", EditorStyles.miniBoldLabel);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Crossroad (T-10)", EditorStyles.miniButtonLeft)) LoadSyntheticFixture("simple_crossroad.osm");
            if (GUILayout.Button("Oneway -1 (T-05)", EditorStyles.miniButtonMid)) LoadSyntheticFixture("oneway_reverse.osm");
            if (GUILayout.Button("Banned Turn (T-09)", EditorStyles.miniButtonMid)) LoadSyntheticFixture("banned_turn.osm");
            if (GUILayout.Button("Multi-lane (T-06)", EditorStyles.miniButtonMid)) LoadSyntheticFixture("multilane_split.osm");
            if (GUILayout.Button("Bridge Layer (T-12)", EditorStyles.miniButtonRight)) LoadSyntheticFixture("grade_separation.osm");
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(6);
            EditorGUI.BeginDisabledGroup(string.IsNullOrEmpty(_localFilePath) || !File.Exists(_localFilePath) || _fetcher.IsBusy);
            if (GUILayout.Button("Parse Local OSM File", GUILayout.Height(30)))
            {
                ParseLocalFile(_localFilePath, andGenerate: false);
            }
            EditorGUI.EndDisabledGroup();
        }

        private void DrawAssetPanel()
        {
            EditorGUILayout.LabelField("1. Existing RoadNetworkAsset", EditorStyles.boldLabel);
            _networkAsset = (RoadNetworkAsset)EditorGUILayout.ObjectField("Road Network Asset", _networkAsset, typeof(RoadNetworkAsset), false);

            if (_networkAsset != null && _networkAsset.Data != null)
            {
                _currentData = _networkAsset.Data;
                if (_networkAsset.Data.Metadata != null)
                {
                    _latitude = _networkAsset.Data.Metadata.OriginLatitude;
                    _longitude = _networkAsset.Data.Metadata.OriginLongitude;
                    _radiusMeters = _networkAsset.Data.Metadata.RadiusMeters > 0 ? _networkAsset.Data.Metadata.RadiusMeters : _radiusMeters;
                }
            }
        }

        private void DrawGenerationOptionsPanel()
        {
            EditorGUILayout.LabelField("2. Procedural Road & NavMesh Options", EditorStyles.boldLabel);
            _generateColliders = EditorGUILayout.Toggle("Generate MeshColliders", _generateColliders);
            _generateMarkings = EditorGUILayout.Toggle("Generate Lane Markings", _generateMarkings);
            _generateJunctions = EditorGUILayout.Toggle("Generate Junction Surfaces", _generateJunctions);
            _generateSidewalks = EditorGUILayout.Toggle("Generate 3D Sidewalks & Kerbs (0.22m)", _generateSidewalks);
            _generateBuildings = EditorGUILayout.Toggle("Generate 3D Buildings (F-02)", _generateBuildings);
            _generateWater = EditorGUILayout.Toggle("Generate Water Bodies (Lakes/Rivers)", _generateWater);
            _generateLandAreas = EditorGUILayout.Toggle("Generate Parks, Grass & Plazas", _generateLandAreas);
            _generateTrees = EditorGUILayout.Toggle("Generate 3D Urban Trees", _generateTrees);
            _generateGroundPlane = EditorGUILayout.Toggle("Generate Base Ground Plane", _generateGroundPlane);
            if (_generateGroundPlane)
            {
                EditorGUI.indentLevel++;
                _groundImagery = (GroundImageryProvider)EditorGUILayout.EnumPopup("Ground Imagery (Free, No API Key)", _groundImagery);
                EditorGUI.indentLevel--;
            }

            _widthCalibration = (RoadWidthCalibrationMode)EditorGUILayout.EnumPopup("Road Width Profile", _widthCalibration);
            _roadWidthScale = EditorGUILayout.Slider("Road Width Scale", _roadWidthScale, 0.8f, 1.5f);

            if (_generateBuildings)
            {
                EditorGUI.indentLevel++;
                _buildingStyle = (BuildingStyleMode)EditorGUILayout.EnumPopup("Building Style", _buildingStyle);
                EditorGUI.BeginDisabledGroup(_buildingStyle == BuildingStyleMode.LegacySolidColors);
                _autoFillStreetBuildings = EditorGUILayout.Toggle("Auto-Fill Street Tube Houses", _autoFillStreetBuildings);
                if (_autoFillStreetBuildings)
                {
                    EditorGUI.indentLevel++;
                    _enableServiceAlleyInfill = EditorGUILayout.Toggle("Include Service / Alley Infill", _enableServiceAlleyInfill);
                    _enableInteriorBlockInfill = EditorGUILayout.Toggle("Include Interior Block Infill", _enableInteriorBlockInfill);
                    EditorGUI.indentLevel--;
                }
                EditorGUI.BeginChangeCheck();
                _nightLights = EditorGUILayout.Slider("Night Window Lights", _nightLights, 0.0f, 1.0f);
                if (EditorGUI.EndChangeCheck())
                {
                    HanoiMaterialManager.SetNightLights(_nightLights);
                }
                EditorGUI.EndDisabledGroup();
                EditorGUI.indentLevel--;
            }

            _applyHanoiSky = EditorGUILayout.Toggle("Apply Hanoi Sky & Lighting", _applyHanoiSky);
            if (_applyHanoiSky)
            {
                EditorGUI.indentLevel++;
                EditorGUI.BeginChangeCheck();
                _lightingPreset = (HanoiLightingPreset)EditorGUILayout.EnumPopup("Lighting Preset", _lightingPreset);
                if (EditorGUI.EndChangeCheck())
                {
                    RoadNetworkSceneSetupService.ApplyLighting(_lightingPreset);
                }
                EditorGUI.indentLevel--;
            }
            _bakeNavMesh = EditorGUILayout.Toggle("Bake NavMesh (F-07)", _bakeNavMesh);
            _setupTrafficSimulation = EditorGUILayout.Toggle("Setup Traffic Simulation", _setupTrafficSimulation);
            if (_setupTrafficSimulation)
            {
                EditorGUI.indentLevel++;
                _initialVehicleCount = EditorGUILayout.IntSlider("Initial Vehicle Count", _initialVehicleCount, 10, 2000);
                EditorGUI.indentLevel--;
            }
            _meshSpacing = EditorGUILayout.Slider("Ribbon Spacing (m)", _meshSpacing, 2.0f, 20.0f);
        }

        private void DrawActionButtons()
        {
            EditorGUILayout.LabelField("3. Execution & Scene Actions", EditorStyles.boldLabel);

            EditorGUI.BeginDisabledGroup(_currentData == null || _fetcher.IsBusy);
            GUI.backgroundColor = new Color(0.35f, 0.75f, 0.35f);
            if (GUILayout.Button("Generate Road Geometry", GUILayout.Height(36)))
            {
                Generate();
            }
            GUI.backgroundColor = Color.white;
            EditorGUI.EndDisabledGroup();

            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Clear Generated Roads", GUILayout.Height(28)))
            {
                RoadNetworkSceneSetupService.ClearGeneratedRoads();
            }

            if (GUILayout.Button("Open Demo Scene", GUILayout.Height(28)))
            {
                RoadNetworkSceneSetupService.OpenDemoScene();
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawDataSummaryPanel()
        {
            if (_currentData == null)
            {
                EditorGUILayout.HelpBox("Chưa có dữ liệu bản đồ nào được nạp. Hãy nhập tọa độ và nhấn 'Fetch OSM' hoặc chọn file OSM.", MessageType.Warning);
                return;
            }

            EditorGUILayout.LabelField("4. Loaded Road Network Summary", EditorStyles.boldLabel);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);

            var meta = _currentData.Metadata;
            if (meta != null)
            {
                EditorGUILayout.LabelField("Center Coordinates:", $"{meta.OriginLatitude:F6}°, {meta.OriginLongitude:F6}°");
                EditorGUILayout.LabelField("Radius:", $"{meta.RadiusMeters:F0} m");
                if (!string.IsNullOrEmpty(meta.SourceHash))
                {
                    EditorGUILayout.LabelField("Source Hash:", meta.SourceHash.Substring(0, Math.Min(16, meta.SourceHash.Length)) + "...");
                }
            }
            else
            {
                EditorGUILayout.LabelField("Center Coordinates:", $"{_latitude:F6}°, {_longitude:F6}°");
                EditorGUILayout.LabelField("Radius:", $"{_radiusMeters:F0} m");
            }

            EditorGUILayout.LabelField("Total Segments:", _currentData.Segments.Count.ToString());
            EditorGUILayout.LabelField("Total Lanes:", _currentData.Lanes.Count.ToString());
            EditorGUILayout.LabelField("Total Junctions:", _currentData.Junctions.Count.ToString());
            EditorGUILayout.LabelField("Turn Restrictions:", _currentData.Restrictions.Count.ToString());
            EditorGUILayout.LabelField("Total Buildings:", (_currentData.Buildings?.Count ?? 0).ToString());
            EditorGUILayout.LabelField("Water Bodies (Lakes/Rivers):", (_currentData.WaterBodies?.Count ?? 0).ToString());
            EditorGUILayout.LabelField("Parks / Grass / Plazas:", (_currentData.LandAreas?.Count ?? 0).ToString());
            EditorGUILayout.LabelField("OSM Trees:", (_currentData.Trees?.Count ?? 0).ToString());

            EditorGUILayout.Space(4);
            if (GUILayout.Button("Save RoadNetworkData as Asset...", GUILayout.Height(24)))
            {
                SaveCurrentDataAsAsset();
            }

            EditorGUILayout.EndVertical();
        }

        private string GetActiveProfileId()
        {
            return _widthCalibration == RoadWidthCalibrationMode.VietnamUrbanRealistic
                ? RoadWidthProfile.ProfileIdVietnamRealistic
                : RoadWidthProfile.ProfileIdStrict;
        }

        private void FetchFromOverpass(bool andGenerate)
        {
            var request = new GeoAreaRequest(_latitude, _longitude, _radiusMeters, _includeBuildings, _includeVegetation, GetActiveProfileId(), _forceRefresh, _roadWidthScale);

            _fetcher.Fetch(request, _dataSource, (data, usedEndpoint) =>
            {
                _currentData = data;
                Repaint();

                if (andGenerate)
                {
                    Generate();
                }
                else
                {
                    EditorUtility.DisplayDialog("Tải OSM Thành Công",
                        $"Đã tải và phân tích dữ liệu OpenStreetMap thành công:\n\n" +
                        $"- Nguồn dữ liệu: {usedEndpoint}\n" +
                        $"- Tọa độ trung tâm: ({request.Latitude:F6}°, {request.Longitude:F6}°)\n" +
                        $"- Bán kính: {request.RadiusMeters:F0} m\n" +
                        $"- Số đoạn đường (Segments): {data.Segments.Count}\n" +
                        $"- Số làn đường (Lanes): {data.Lanes.Count}\n" +
                        $"- Số nút giao (Junctions): {data.Junctions.Count}\n" +
                        $"- Số tòa nhà (Buildings): {data.Buildings.Count}\n\n" +
                        $"Bây giờ bạn có thể nhấn 'Generate Road Geometry' để dựng mô hình 3D trong Scene.",
                        "OK");
                }
            });
        }

        private void ParseLocalFile(string path, bool andGenerate)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                EditorUtility.DisplayDialog("File không tồn tại", $"Không tìm thấy file: {path}", "OK");
                return;
            }

            try
            {
                EditorUtility.DisplayProgressBar("Đọc File OSM", $"Đang phân tích file {Path.GetFileName(path)}...", 0.4f);

                var parser = new OsmToRoadNetworkParser();
                var req = new GeoAreaRequest(_latitude, _longitude, _radiusMeters, _includeBuildings, _includeVegetation, GetActiveProfileId(), false, _roadWidthScale);
                var data = parser.ParseFile(path, req);

                _currentData = data;
                if (_currentData.Metadata != null)
                {
                    _latitude = _currentData.Metadata.OriginLatitude;
                    _longitude = _currentData.Metadata.OriginLongitude;
                    _radiusMeters = _currentData.Metadata.RadiusMeters > 0 ? _currentData.Metadata.RadiusMeters : _radiusMeters;
                }

                EditorUtility.ClearProgressBar();
                Repaint();

                if (andGenerate)
                {
                    Generate();
                }
                else
                {
                    EditorUtility.DisplayDialog("Phân Tích Thành Công",
                        $"Đã đọc thành công file {Path.GetFileName(path)}:\n\n" +
                        $"- Số đoạn đường (Segments): {data.Segments.Count}\n" +
                        $"- Số làn đường (Lanes): {data.Lanes.Count}\n" +
                        $"- Số nút giao (Junctions): {data.Junctions.Count}\n" +
                        $"- Số tòa nhà (Buildings): {data.Buildings.Count}\n\n" +
                        $"Bây giờ bạn có thể nhấn 'Generate Road Geometry' để dựng mô hình 3D.",
                        "OK");
                }
            }
            catch (Exception ex)
            {
                EditorUtility.ClearProgressBar();
                EditorUtility.DisplayDialog("Lỗi Phân Tích File", $"Lỗi khi đọc file OSM XML:\n\n{ex.Message}", "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private void LoadSyntheticFixture(string filename)
        {
            // Project root is parent of UnityProject
            string assetsDir = Application.dataPath;
            string unityProjectDir = Path.GetDirectoryName(assetsDir);
            string projectRoot = Path.GetDirectoryName(unityProjectDir);
            string fixturePath = Path.Combine(projectRoot, "TestData", "Synthetic", filename);

            if (File.Exists(fixturePath))
            {
                _localFilePath = fixturePath;
                ParseLocalFile(fixturePath, andGenerate: false);
            }
            else
            {
                EditorUtility.DisplayDialog("Không tìm thấy Fixture", $"Không tìm thấy fixture tại: {fixturePath}", "OK");
            }
        }

        private void Generate()
        {
            var options = new RoadNetworkSceneSetupService.GenerationOptions
            {
                GenerateColliders = _generateColliders,
                GenerateMarkings = _generateMarkings,
                GenerateJunctions = _generateJunctions,
                GenerateSidewalks = _generateSidewalks,
                GenerateBuildings = _generateBuildings,
                AutoFillStreetBuildings = _autoFillStreetBuildings,
                EnableServiceAlleyInfill = _enableServiceAlleyInfill,
                EnableInteriorBlockInfill = _enableInteriorBlockInfill,
                GenerateWater = _generateWater,
                GenerateLandAreas = _generateLandAreas,
                GenerateTrees = _generateTrees,
                GenerateGroundPlane = _generateGroundPlane,
                GroundImagery = _groundImagery,
                LightingPreset = _lightingPreset,
                BuildingStyle = _buildingStyle,
                MeshSpacing = _meshSpacing,
                NightLights = _nightLights,
                ApplyHanoiSky = _applyHanoiSky,
                BakeNavMesh = _bakeNavMesh,
                SetupTrafficSimulation = _setupTrafficSimulation,
                InitialVehicleCount = _initialVehicleCount
            };
            _sceneSetup.Generate(_currentData, ref _networkAsset, options);
        }

        private void SaveCurrentDataAsAsset()
        {
            if (_currentData == null) return;

            string defaultName = $"RoadNetwork_Lat{_latitude:F4}_Lon{_longitude:F4}_R{_radiusMeters:F0}";
            RoadNetworkSceneSetupService.SaveAsAsset(_currentData, ref _networkAsset, defaultName);
        }
    }
}
