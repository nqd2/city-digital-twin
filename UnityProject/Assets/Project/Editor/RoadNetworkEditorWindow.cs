using UnityEditor;
using UnityEngine;
using Project.Runtime.MapData;

namespace Project.Editor
{
    /// <summary>
    /// Editor Window for generating and inspecting procedural road geometry from canonical RoadNetworkData (F-08).
    /// </summary>
    public class RoadNetworkEditorWindow : EditorWindow
    {
        private RoadNetworkAsset _networkAsset;
        private RoadGeometryGenerator _generator;
        private bool _generateColliders = true;
        private bool _generateMarkings = true;
        private bool _generateJunctions = true;
        private bool _bakeNavMesh = true;
        private float _meshSpacing = 5.0f;
        private Vector2 _scrollPos;

        [MenuItem("OSM2Unity/Road Geometry Generator")]
        public static void OpenWindow()
        {
            var window = GetWindow<RoadNetworkEditorWindow>("Road Geometry");
            window.minSize = new Vector2(360, 420);
            window.Show();
        }

        private void OnEnable()
        {
            _generator = new RoadGeometryGenerator();
        }

        private void OnGUI()
        {
            _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Procedural Road Geometry (M3)", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Generates road meshes, colliders, and markings from canonical RoadNetworkData adhering to exact widths, lane counts, and vertical grade layers.", MessageType.Info);

            EditorGUILayout.Space(8);
            _networkAsset = (RoadNetworkAsset)EditorGUILayout.ObjectField("Road Network Asset", _networkAsset, typeof(RoadNetworkAsset), false);

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Generation Options", EditorStyles.boldLabel);
            _generateColliders = EditorGUILayout.Toggle("Generate MeshColliders", _generateColliders);
            _generateMarkings = EditorGUILayout.Toggle("Generate Lane Markings", _generateMarkings);
            _generateJunctions = EditorGUILayout.Toggle("Generate Junctions", _generateJunctions);
            _bakeNavMesh = EditorGUILayout.Toggle("Bake NavMesh (F-07)", _bakeNavMesh);
            _meshSpacing = EditorGUILayout.Slider("Mesh Spacing (m)", _meshSpacing, 2.0f, 20.0f);

            EditorGUILayout.Space(12);

            EditorGUI.BeginDisabledGroup(_networkAsset == null || _networkAsset.Data == null);
            if (GUILayout.Button("Generate Road Geometry", GUILayout.Height(36)))
            {
                Generate();
            }
            EditorGUI.EndDisabledGroup();

            EditorGUILayout.Space(4);
            if (GUILayout.Button("Clear Generated Roads", GUILayout.Height(28)))
            {
                RoadGeometryGenerator.Clear();
                EditorUtility.DisplayDialog("Clear", "Cleared all generated road network objects.", "OK");
            }

            if (_networkAsset != null && _networkAsset.Data != null)
            {
                EditorGUILayout.Space(12);
                EditorGUILayout.LabelField("Dataset Summary", EditorStyles.boldLabel);
                var meta = _networkAsset.Data.Metadata;
                EditorGUILayout.LabelField("Segments:", _networkAsset.Data.Segments.Count.ToString());
                EditorGUILayout.LabelField("Lanes:", _networkAsset.Data.Lanes.Count.ToString());
                EditorGUILayout.LabelField("Junctions:", _networkAsset.Data.Junctions.Count.ToString());
                EditorGUILayout.LabelField("Restrictions:", _networkAsset.Data.Restrictions.Count.ToString());
                if (meta != null)
                {
                    EditorGUILayout.LabelField("Origin Lat/Lon:", $"{meta.OriginLatitude:F6}, {meta.OriginLongitude:F6}");
                }
            }

            EditorGUILayout.EndScrollView();
        }

        private void Generate()
        {
            if (_networkAsset == null || _networkAsset.Data == null) return;

            if (_generator == null) _generator = new RoadGeometryGenerator();
            _generator.GenerateColliders = _generateColliders;
            _generator.GenerateMarkings = _generateMarkings;
            _generator.GenerateJunctions = _generateJunctions;
            _generator.MeshSpacing = _meshSpacing;

            var root = _generator.Generate(_networkAsset.Data);
            if (root != null)
            {
                if (_bakeNavMesh)
                {
                    NavMeshRoadBaker.AddNavMeshSurfaceComponent(root);
                }

                Selection.activeGameObject = root;
                EditorUtility.DisplayDialog("Generation Complete",
                    $"Successfully generated road geometry:\n- {_networkAsset.Data.Segments.Count} segments\n- {_networkAsset.Data.Lanes.Count} lanes\n- {_networkAsset.Data.Junctions.Count} junctions",
                    "OK");
            }
        }
    }
}
