using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;
using Project.Foundation.Spatial;
using Project.Map.Cache;
using Project.Map.Client;
using Project.RoadNetwork;
using Project.RoadNetwork.Topology;
using Project.Configuration.Hanoi;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Environment;
using Project.Geometry.Editor.Hanoi;
using Project.Bootstrap;
using Project.Visualization.UI;
using Project.Visualization.Camera;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Editor Window for configuring center coordinates (lat/lon), radius, Overpass API import,
    /// local OSM parsing, and generating procedural road meshes, colliders, and NavMesh (F-01, F-08).
    /// </summary>
    [MovedFrom(true, "Project.Editor", "Project.Editor", "RoadNetworkEditorWindow")]
    public class RoadNetworkEditorWindow : EditorWindow
    {
        private struct LocationPreset
        {
            public string Name;
            public double Latitude;
            public double Longitude;
            public float Radius;

            public LocationPreset(string name, double lat, double lon, float radius)
            {
                Name = name;
                Latitude = lat;
                Longitude = lon;
                Radius = radius;
            }
        }

        private static readonly LocationPreset[] Presets = new[]
        {
            new LocationPreset("Custom Coordinates...", 20.996300, 105.808000, 400f),
            new LocationPreset("Hà Nội — Nguyễn Trãi (ĐH Khoa học Tự nhiên)", 20.996300, 105.808000, 400f),
            new LocationPreset("Hà Nội — Hồ Hoàn Kiếm", 21.028511, 105.854444, 500f),
            new LocationPreset("Hà Nội — Ngã Tư Sở (Nút giao nhiều tầng)", 21.003112, 105.820123, 600f),
            new LocationPreset("Hà Nội — ĐHBK Cổng Giải Phóng (Parabol)", 21.005099, 105.841615, 400f),
            new LocationPreset("Hà Nội — ĐHBK Cổng Trần Đại Nghĩa", 21.005029, 105.845510, 400f),
            new LocationPreset("Hà Nội — ĐHBK Cổng Đại Cồ Việt", 21.007471, 105.843570, 400f),
            new LocationPreset("TP. Hồ Chí Minh — Chợ Bến Thành / Vòng xoay", 10.772535, 106.698032, 500f),
            new LocationPreset("Đà Nẵng — Cầu Rồng", 16.061100, 108.223900, 500f),
            new LocationPreset("Paris — Arc de Triomphe (Roundabout)", 48.873792, 2.295028, 450f),
            new LocationPreset("Aachen — RWTH Campus (OSM2Unity Base)", 50.778800, 6.064500, 500f),
            new LocationPreset("Tokyo — Shibuya Crossing", 35.659500, 139.700500, 400f),
            new LocationPreset("New York — Times Square", 40.758000, -73.985500, 450f)
        };

        private static string[] _presetNames;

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
        private RoadGeometryGenerator _generator;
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

        private LocalOsmCache _cache;
        private Vector2 _scrollPos;
        private bool _isBusy = false;

        // Background download state (written from worker thread, read by EditorApplication.update)
        private System.Threading.CancellationTokenSource _fetchCts;
        private volatile float _fetchProgress;
        private volatile string _fetchStatus = "";

        [MenuItem("OSM2Unity/Road Geometry Generator", false, 10)]
        public static void OpenWindow()
        {
            var window = GetWindow<RoadNetworkEditorWindow>("Road Geometry");
            window.minSize = new Vector2(420, 520);
            window.Show();
        }

        private void OnEnable()
        {
            _generator = new RoadGeometryGenerator();
            _cache = new LocalOsmCache();

            if (_presetNames == null || _presetNames.Length != Presets.Length)
            {
                _presetNames = new string[Presets.Length];
                for (int i = 0; i < Presets.Length; i++)
                {
                    _presetNames[i] = Presets[i].Name;
                }
            }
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
            int newPreset = EditorGUILayout.Popup("Location Preset", _selectedPresetIndex, _presetNames);
            if (EditorGUI.EndChangeCheck())
            {
                _selectedPresetIndex = newPreset;
                if (_selectedPresetIndex > 0 && _selectedPresetIndex < Presets.Length)
                {
                    _latitude = Presets[_selectedPresetIndex].Latitude;
                    _longitude = Presets[_selectedPresetIndex].Longitude;
                    _radiusMeters = Presets[_selectedPresetIndex].Radius;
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
            if (_cache != null)
            {
                var req = new GeoAreaRequest(_latitude, _longitude, _radiusMeters, _includeBuildings, _includeVegetation);
                bool hasCache = _cache.HasValidCache(req);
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
            EditorGUI.BeginDisabledGroup(_isBusy);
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
            EditorGUI.BeginDisabledGroup(string.IsNullOrEmpty(_localFilePath) || !File.Exists(_localFilePath) || _isBusy);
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
                    HanoiLighting.Apply(updateReflectionEnvironment: true, preset: _lightingPreset);
                    SyncSceneBackdropColor(_lightingPreset);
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

            EditorGUI.BeginDisabledGroup(_currentData == null || _isBusy);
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
                RoadGeometryGenerator.Clear();
                EditorUtility.DisplayDialog("Clear", "Đã xóa toàn bộ lưới đường được sinh trong Scene.", "OK");
            }

            if (GUILayout.Button("Open Demo Scene", GUILayout.Height(28)))
            {
                string demoPath = "Assets/Project/Scenes/TrafficSimulationDemo.unity";
                if (File.Exists(Path.Combine(Application.dataPath, "Project/Scenes/TrafficSimulationDemo.unity")))
                {
                    UnityEditor.SceneManagement.EditorSceneManager.OpenScene(demoPath);
                }
                else
                {
                    EditorUtility.DisplayDialog("Demo Scene", $"Scene not found at {demoPath}", "OK");
                }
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

            try
            {
                request.Validate();
            }
            catch (Exception ex)
            {
                EditorUtility.DisplayDialog("Tọa độ không hợp lệ", ex.Message, "OK");
                return;
            }

            _isBusy = true;
            _fetchProgress = 0.02f;
            _fetchStatus = $"Đang chuẩn bị tải dữ liệu bản đồ ({_latitude:F4}, {_longitude:F4}, R={_radiusMeters:F0}m)...";
            _fetchCts = new System.Threading.CancellationTokenSource();
            var token = _fetchCts.Token;
            EditorApplication.update -= UpdateFetchProgress;
            EditorApplication.update += UpdateFetchProgress;

            var client = new OverpassClient(_cache)
            {
                Source = _dataSource,
                StatusCallback = msg => _fetchStatus = msg
            };

            Task.Run(async () =>
            {
                try
                {
                    string xml = await client.FetchOsmDataAsync(request, new SyncProgress(p => _fetchProgress = p), token);

                    _fetchStatus = $"Đang phân tích {xml.Length / 1024} KB dữ liệu OSM...";
                    _fetchProgress = 0.95f;
                    token.ThrowIfCancellationRequested();

                    var parser = new OsmToRoadNetworkParser();
                    var data = parser.Parse(xml, request);
                    string usedEndpoint = client.LastUsedEndpoint;

                    EditorApplication.delayCall += () =>
                    {
                        EndFetch();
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
                    };
                }
                catch (OperationCanceledException)
                {
                    EditorApplication.delayCall += () =>
                    {
                        EndFetch();
                        Debug.Log("[RoadNetworkEditorWindow] OSM download cancelled by user. Existing scene was left untouched.");
                    };
                }
                catch (Exception ex)
                {
                    EditorApplication.delayCall += () =>
                    {
                        EndFetch();
                        EditorUtility.DisplayDialog("Lỗi Tải Dữ Liệu OSM",
                            $"Không thể tải hoặc phân tích dữ liệu OSM:\n\n{ex.Message}\n\n" +
                            "Gợi ý: Overpass thường xuyên quá tải — chọn Data Source = 'OSM API v0.6 only', " +
                            "giảm bán kính (Radius), hoặc dùng tab 'Local OSM File'.",
                            "OK");
                    };
                }
            });
        }

        /// <summary>IProgress that invokes synchronously (System.Progress posts to the captured context, which a worker thread lacks).</summary>
        private sealed class SyncProgress : IProgress<float>
        {
            private readonly Action<float> _report;
            public SyncProgress(Action<float> report) { _report = report; }
            public void Report(float value) { _report(value); }
        }

        private void UpdateFetchProgress()
        {
            if (!_isBusy)
            {
                EditorApplication.update -= UpdateFetchProgress;
                return;
            }

            if (EditorUtility.DisplayCancelableProgressBar("Tải dữ liệu OpenStreetMap", _fetchStatus ?? "", Mathf.Clamp01(_fetchProgress)))
            {
                _fetchStatus = "Đang hủy...";
                _fetchCts?.Cancel();
            }
        }

        private void EndFetch()
        {
            _isBusy = false;
            EditorApplication.update -= UpdateFetchProgress;
            EditorUtility.ClearProgressBar();
            _fetchCts?.Dispose();
            _fetchCts = null;
        }

        private void OnDisable()
        {
            _fetchCts?.Cancel();
            EditorApplication.update -= UpdateFetchProgress;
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

        private static void SyncSceneBackdropColor(HanoiLightingPreset preset)
        {
            Color col = HanoiLighting.GetHorizonBackdropColor(preset);
            var satRoot = GameObject.Find("BaseGroundPlane_Satellite");
            if (satRoot != null)
            {
                foreach (var mr in satRoot.GetComponentsInChildren<MeshRenderer>())
                {
                    if (mr != null && mr.sharedMaterial != null && mr.sharedMaterial.HasProperty("_BackdropColor"))
                    {
                        mr.sharedMaterial.SetColor("_BackdropColor", col);
                        EditorUtility.SetDirty(mr.sharedMaterial);
                    }
                }
            }
            var backdrop = GameObject.Find("BaseGroundBackdrop");
            if (backdrop != null)
            {
                var mr = backdrop.GetComponent<MeshRenderer>();
                if (mr != null && mr.sharedMaterial != null)
                {
                    if (mr.sharedMaterial.HasProperty("_BaseColor")) mr.sharedMaterial.SetColor("_BaseColor", col);
                    if (mr.sharedMaterial.HasProperty("_Color")) mr.sharedMaterial.SetColor("_Color", col);
                    EditorUtility.SetDirty(mr.sharedMaterial);
                }
            }
        }

        private void Generate()
        {
            if (_currentData == null)
            {
                EditorUtility.DisplayDialog("Thiếu Dữ Liệu", "Vui lòng tải hoặc phân tích dữ liệu OSM trước khi sinh hình học đường.", "OK");
                return;
            }

            if (_generator == null) _generator = new RoadGeometryGenerator();
            _generator.GenerateColliders = _generateColliders;
            _generator.GenerateMarkings = _generateMarkings;
            _generator.GenerateJunctions = _generateJunctions;
            _generator.GenerateSidewalks = _generateSidewalks;
            _generator.GenerateBuildings = _generateBuildings;
            _generator.AutoFillStreetBuildings = _autoFillStreetBuildings;
            _generator.EnableServiceAlleyInfill = _enableServiceAlleyInfill;
            _generator.EnableInteriorBlockInfill = _enableInteriorBlockInfill;
            _generator.GenerateWater = _generateWater;
            _generator.GenerateLandAreas = _generateLandAreas;
            _generator.GenerateTrees = _generateTrees;
            _generator.GenerateGroundPlane = _generateGroundPlane;
            _generator.GroundImagery = _groundImagery;
            _generator.LightingPreset = _lightingPreset;
            _generator.BuildingStyle = _buildingStyle;
            _generator.MeshSpacing = _meshSpacing;

            HanoiMaterialManager.SetNightLights(_nightLights);

            EditorUtility.DisplayProgressBar("Sinh Lưới Đường", "Đang tạo lưới 3D, tòa nhà, MeshColliders và vạch kẻ làn...", 0.5f);

            try
            {
                var root = _generator.Generate(_currentData);
                if (root != null)
                {
                    if (_applyHanoiSky)
                    {
                        HanoiLighting.Apply(updateReflectionEnvironment: true, preset: _lightingPreset);
                        SyncSceneBackdropColor(_lightingPreset);
                    }

                    if (_bakeNavMesh)
                    {
                        EditorUtility.DisplayProgressBar("Bake NavMesh", "Đang tính toán NavMeshData trên mặt đường...", 0.8f);
                        NavMeshRoadBaker.AddNavMeshSurfaceComponent(root);
                    }

                    if (_setupTrafficSimulation)
                    {
                        EditorUtility.DisplayProgressBar("Thiết Lập Traffic Sim", "Đang gắn TrafficSimulationManager & HUD vào Scene...", 0.92f);
                        SetupTrafficSimulationInScene(_currentData);
                    }

                    Selection.activeGameObject = root;

                    EditorUtility.ClearProgressBar();
                    EditorUtility.DisplayDialog("Sinh Bản Đồ Thành Công",
                        $"Đã sinh hoàn tất hệ thống đường bộ và kiến trúc 3D:\n\n" +
                        $"- Số đoạn đường (Segments): {_currentData.Segments.Count}\n" +
                        $"- Số làn đường (Lanes): {_currentData.Lanes.Count}\n" +
                        $"- Số nút giao (Junctions): {_currentData.Junctions.Count}\n" +
                        $"- Số tòa nhà (Buildings): {(_generateBuildings ? $"{_currentData?.Buildings?.Count ?? 0} tòa nhà" : "Tắt")}\n" +
                        $"- MeshColliders: {(_generateColliders ? "Bật" : "Tắt")}\n" +
                        $"- Vạch kẻ làn: {(_generateMarkings ? "Bật" : "Tắt")}\n" +
                        $"- NavMesh: {(_bakeNavMesh ? "Đã Bake" : "Tắt")}\n" +
                        $"- Traffic Simulation: {(_setupTrafficSimulation ? $"Sẵn sàng ({_initialVehicleCount} xe — nhấn Play để chạy)" : "Tắt")}",
                        "OK");
                }
            }
            catch (Exception ex)
            {
                EditorUtility.ClearProgressBar();
                EditorUtility.DisplayDialog("Lỗi Sinh Hình Học", $"Lỗi trong quá trình sinh lưới đường:\n\n{ex.Message}", "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private void SetupTrafficSimulationInScene(RoadNetworkData data)
        {
            const string generatedAssetPath = "Assets/Project/Scenes/GeneratedRoadNetwork.asset";
            string dir = Path.GetDirectoryName(generatedAssetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            RoadNetworkAsset asset = _networkAsset;
            if (asset == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(asset)))
            {
                asset = AssetDatabase.LoadAssetAtPath<RoadNetworkAsset>(generatedAssetPath);
                if (asset == null)
                {
                    asset = CreateInstance<RoadNetworkAsset>();
                    asset.Data = data;
                    AssetDatabase.CreateAsset(asset, generatedAssetPath);
                }
                else
                {
                    asset.Data = data;
                    EditorUtility.SetDirty(asset);
                }
                AssetDatabase.SaveAssets();
                _networkAsset = asset;
            }
            else if (asset.Data != data)
            {
                asset.Data = data;
                EditorUtility.SetDirty(asset);
                AssetDatabase.SaveAssets();
            }

            var manager = FindObjectOfType<TrafficSimulationManager>();
            if (manager == null)
            {
                var go = new GameObject("TrafficSimulationManager");
                manager = go.AddComponent<TrafficSimulationManager>();
            }

            manager.NetworkAsset = asset;
            manager.VehicleCount = _initialVehicleCount;
            manager.AutoStart = true;

            var hud = manager.GetComponent<TrafficSimulationHud>();
            if (hud == null)
            {
                hud = manager.gameObject.AddComponent<TrafficSimulationHud>();
            }
            hud.Manager = manager;

            // Attach & frame Minecraft-style Viewer Controller on Main Camera
            Camera mainCam = Camera.main ?? FindObjectOfType<Camera>();
            if (mainCam == null)
            {
                var camObj = new GameObject("Main Camera");
                camObj.tag = "MainCamera";
                mainCam = camObj.AddComponent<Camera>();
                mainCam.clearFlags = CameraClearFlags.Skybox;
                mainCam.fieldOfView = 60f;
                camObj.AddComponent<AudioListener>();
            }

            var viewer = mainCam.GetComponent<MinecraftViewerController>();
            if (viewer == null)
            {
                viewer = mainCam.gameObject.AddComponent<MinecraftViewerController>();
            }
            viewer.TrafficManager = manager;
            viewer.FrameNetworkData(data, ViewerPreset.Overview);
            hud.Viewer = viewer;

            EditorUtility.SetDirty(viewer);
            EditorUtility.SetDirty(manager);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(manager.gameObject.scene);
        }

        private void SaveCurrentDataAsAsset()
        {
            if (_currentData == null) return;

            string defaultName = $"RoadNetwork_Lat{_latitude:F4}_Lon{_longitude:F4}_R{_radiusMeters:F0}";
            string path = EditorUtility.SaveFilePanelInProject("Lưu RoadNetworkAsset", defaultName, "asset", "Chọn vị trí lưu asset bản đồ");
            if (!string.IsNullOrEmpty(path))
            {
                var asset = CreateInstance<RoadNetworkAsset>();
                asset.Data = _currentData;
                AssetDatabase.CreateAsset(asset, path);
                AssetDatabase.SaveAssets();
                _networkAsset = asset;
                EditorUtility.DisplayDialog("Đã Lưu Asset", $"Đã lưu RoadNetworkAsset thành công tại:\n{path}", "OK");
            }
        }
    }
}
