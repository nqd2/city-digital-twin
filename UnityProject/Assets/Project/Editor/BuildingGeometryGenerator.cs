using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using Project.Runtime.MapData;
using Poly2Tri;

namespace Project.Editor
{
    /// <summary>
    /// Procedural 3D building mesh generator adhering to OSM2Unity aesthetic styling (F-02).
    /// Generates building walls, flat/gabled roofs, UV coordinates, materials, and colliders,
    /// aligned strictly with canonical CoordinateTransform positions.
    /// </summary>
    public class BuildingGeometryGenerator
    {
        public bool GenerateColliders = true;
        public bool TwoSidedWalls = true;

        private Material[] _wallMaterials;
        private int[] _colorWeights;
        private int _totalWeight;
        private Material _greyMat;
        private Material _roofMat;

        public BuildingGeometryGenerator()
        {
            InitializeMaterials();
        }

        private void InitializeMaterials()
        {
            // Standard OSM2Unity wall materials and palette
            // Weights from OSM2Unity BuildingMaker: beige (7), brown (5), cream (1), grey (7), peach (1), pink (1), red (3), white (10)
            _colorWeights = new int[] { 7, 5, 1, 7, 1, 1, 3, 10 };
            _totalWeight = 35;

            var beigeMat = LoadMaterial("Beige", new Color(0.85f, 0.82f, 0.75f));
            var brownMat = LoadMaterial("Brown", new Color(0.55f, 0.42f, 0.32f));
            var creamMat = LoadMaterial("Cream", new Color(0.95f, 0.92f, 0.85f));
            _greyMat = LoadMaterial("Grey", new Color(0.60f, 0.60f, 0.65f));
            var peachMat = LoadMaterial("Peach", new Color(0.93f, 0.78f, 0.70f));
            var pinkMat = LoadMaterial("Pink", new Color(0.90f, 0.75f, 0.75f));
            var redMat = LoadMaterial("Red", new Color(0.75f, 0.35f, 0.30f));
            var whiteMat = LoadMaterial("White Wall", new Color(0.92f, 0.92f, 0.92f));

            _wallMaterials = new Material[]
            {
                beigeMat, brownMat, creamMat, _greyMat, peachMat, pinkMat, redMat, whiteMat
            };

            _roofMat = LoadMaterial("Roof", new Color(0.40f, 0.25f, 0.20f));
        }

        private Material LoadMaterial(string name, Color fallbackColor)
        {
            // 1. Try Resources.Load
            Material mat = Resources.Load<Material>(name);

            // 2. Try AssetDatabase from OSM2Unity package
            if (mat == null)
            {
                mat = AssetDatabase.LoadAssetAtPath<Material>($"Packages/com.irt.osm2unity/Editor/Resources/{name}.mat");
            }

            // 3. Try project materials
            if (mat == null)
            {
                mat = AssetDatabase.LoadAssetAtPath<Material>($"Assets/Project/Materials/{name}.mat");
            }

            // 4. Create procedural fallback material
            if (mat == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit")
                             ?? Shader.Find("Standard")
                             ?? Shader.Find("Diffuse");
                mat = new Material(shader)
                {
                    name = name,
                    color = fallbackColor
                };
            }

            return mat;
        }

        /// <summary>
        /// Generates procedural 3D GameObjects for a collection of canonical buildings.
        /// </summary>
        public void GenerateBuildings(IList<CanonicalBuilding> buildings, Transform parent)
        {
            if (buildings == null || buildings.Count == 0 || parent == null) return;

            for (int i = 0; i < buildings.Count; i++)
            {
                var building = buildings[i];
                if (building == null || building.FootprintLocal == null || building.FootprintLocal.Length < 3)
                {
                    continue;
                }

                try
                {
                    GenerateSingleBuilding(building, parent);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[BuildingGeometryGenerator] Failed to generate building {building.OsmWayId}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Generates a single building GameObject with wall and roof submeshes.
        /// </summary>
        public GameObject GenerateSingleBuilding(CanonicalBuilding building, Transform parent)
        {
            var pts = building.FootprintLocal;
            int n = pts.Length;
            if (n < 3) return null;

            Vector3 center = building.Center;
            string objName = string.IsNullOrEmpty(building.Name)
                ? $"Building_{building.OsmWayId}"
                : $"Building_{building.OsmWayId} ({building.Name})";

            GameObject go = new GameObject(objName);
            go.transform.position = center;
            go.transform.SetParent(parent, true);

            // Determine wall material deterministically by way ID
            Material wallMat;
            if (string.Equals(building.BuildingType, "university", StringComparison.OrdinalIgnoreCase))
            {
                wallMat = _greyMat;
            }
            else
            {
                int hash = (int)(building.OsmWayId & 0x7FFFFFFF);
                int randomWeight = hash % _totalWeight;
                int cumulativeWeight = 0;
                wallMat = _wallMaterials[0];

                for (int w = 0; w < _wallMaterials.Length; w++)
                {
                    cumulativeWeight += _colorWeights[w];
                    if (randomWeight < cumulativeWeight)
                    {
                        wallMat = _wallMaterials[w];
                        break;
                    }
                }
            }

            // Convert footprint to local coordinates relative to building center
            Vector3[] localBase = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                localBase[i] = pts[i] - center;
                localBase[i].y = 0f; // ground baseline
            }

            float height = Mathf.Max(2.5f, building.Height);
            float levels = Mathf.Max(1.0f, building.BuildingLevels);

            List<Vector3> vertices = new List<Vector3>();
            List<Vector2> uvs = new List<Vector2>();
            List<Vector3> normals = new List<Vector3>();
            List<int> wallIndices = new List<int>();
            List<int> roofIndices = new List<int>();

            // 1. Build Walls
            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                Vector3 p1 = localBase[i];
                Vector3 p2 = localBase[next];

                float wallLen = Vector3.Distance(p1, p2);
                if (wallLen < 0.05f) continue; // Skip degenerate edges

                Vector3 v1 = p1;
                Vector3 v2 = p2;
                Vector3 v3 = p1 + new Vector3(0, height, 0);
                Vector3 v4 = p2 + new Vector3(0, height, 0);

                // Compute outward normal
                Vector3 edge = (v2 - v1).normalized;
                Vector3 wallNormal = Vector3.Cross(edge, Vector3.up).normalized;

                int baseIdx = vertices.Count;
                vertices.Add(v1);
                vertices.Add(v2);
                vertices.Add(v3);
                vertices.Add(v4);

                normals.Add(wallNormal);
                normals.Add(wallNormal);
                normals.Add(wallNormal);
                normals.Add(wallNormal);

                // Texture UV coordinates (tiles per ~4m horizontal, per-floor vertical)
                float uScale = wallLen / 4.0f;
                float vScale = levels;
                uvs.Add(new Vector2(0f, 0f));
                uvs.Add(new Vector2(uScale, 0f));
                uvs.Add(new Vector2(0f, vScale));
                uvs.Add(new Vector2(uScale, vScale));

                // Outer face
                wallIndices.Add(baseIdx + 0);
                wallIndices.Add(baseIdx + 2);
                wallIndices.Add(baseIdx + 1);

                wallIndices.Add(baseIdx + 2);
                wallIndices.Add(baseIdx + 3);
                wallIndices.Add(baseIdx + 1);

                if (TwoSidedWalls)
                {
                    // Inner face
                    wallIndices.Add(baseIdx + 1);
                    wallIndices.Add(baseIdx + 2);
                    wallIndices.Add(baseIdx + 0);

                    wallIndices.Add(baseIdx + 1);
                    wallIndices.Add(baseIdx + 3);
                    wallIndices.Add(baseIdx + 2);
                }
            }

            // 2. Build Roof
            bool isGabled = string.Equals(building.RoofShape, "gabled", StringComparison.OrdinalIgnoreCase) && n == 4;
            if (isGabled)
            {
                BuildGabledRoof(localBase, height, vertices, normals, uvs, roofIndices);
            }
            else
            {
                BuildFlatRoof(localBase, height, vertices, normals, uvs, roofIndices);
            }

            // Construct Mesh
            Mesh mesh = new Mesh
            {
                name = $"{objName}_Mesh"
            };

            mesh.subMeshCount = 2;
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(wallIndices, 0);
            mesh.SetTriangles(roofIndices, 1);
            mesh.RecalculateBounds();

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new Material[] { wallMat, _roofMat };

            if (GenerateColliders)
            {
                var collider = go.AddComponent<MeshCollider>();
                collider.sharedMesh = mesh;
            }

            return go;
        }

        private void BuildFlatRoof(Vector3[] localBase, float height, List<Vector3> vertices, List<Vector3> normals, List<Vector2> uvs, List<int> roofIndices)
        {
            int n = localBase.Length;
            if (n < 3) return;

            // Prepare 2D polygon for Poly2Tri Delaunay triangulation
            var polyPoints = new List<PolygonPoint>(n);
            var filteredPoints = new List<Vector3>(n);

            for (int i = 0; i < n; i++)
            {
                Vector3 p = localBase[i];
                // Deduplicate closely spaced consecutive points
                if (filteredPoints.Count > 0 && Vector2.Distance(new Vector2(p.x, p.z), new Vector2(filteredPoints[filteredPoints.Count - 1].x, filteredPoints[filteredPoints.Count - 1].z)) < 0.1f)
                {
                    continue;
                }
                filteredPoints.Add(p);
                polyPoints.Add(new PolygonPoint(p.x, p.z));
            }

            bool triangulated = false;
            if (polyPoints.Count >= 3)
            {
                try
                {
                    var polygon = new Polygon(polyPoints);
                    var tcx = new DTSweepContext();
                    tcx.PrepareTriangulation(polygon);
                    DTSweep.Triangulate(tcx);

                    if (polygon.Triangles != null && polygon.Triangles.Count > 0)
                    {
                        var vertexMap = new Dictionary<uint, int>();

                        foreach (var tri in polygon.Triangles)
                        {
                            int i0 = GetOrAddRoofVertex(tri.Points[0], height, vertices, uvs, normals, vertexMap);
                            int i1 = GetOrAddRoofVertex(tri.Points[1], height, vertices, uvs, normals, vertexMap);
                            int i2 = GetOrAddRoofVertex(tri.Points[2], height, vertices, uvs, normals, vertexMap);

                            // Top face
                            roofIndices.Add(i0);
                            roofIndices.Add(i2);
                            roofIndices.Add(i1);

                            // Underside
                            roofIndices.Add(i0);
                            roofIndices.Add(i1);
                            roofIndices.Add(i2);
                        }

                        triangulated = true;
                    }
                }
                catch
                {
                    // Fall through to centroid fan
                }
            }

            if (!triangulated)
            {
                // Robust centroid fan fallback
                int centerIdx = vertices.Count;
                vertices.Add(new Vector3(0, height, 0));
                normals.Add(Vector3.up);
                uvs.Add(new Vector2(0.5f, 0.5f));

                int[] topIdx = new int[n];
                for (int i = 0; i < n; i++)
                {
                    topIdx[i] = vertices.Count;
                    vertices.Add(new Vector3(localBase[i].x, height, localBase[i].z));
                    normals.Add(Vector3.up);
                    uvs.Add(new Vector2(localBase[i].x * 0.1f, localBase[i].z * 0.1f));
                }

                for (int i = 0; i < n; i++)
                {
                    int next = (i + 1) % n;
                    roofIndices.Add(centerIdx);
                    roofIndices.Add(topIdx[i]);
                    roofIndices.Add(topIdx[next]);

                    roofIndices.Add(centerIdx);
                    roofIndices.Add(topIdx[next]);
                    roofIndices.Add(topIdx[i]);
                }
            }
        }

        private void BuildGabledRoof(Vector3[] localBase, float height, List<Vector3> vertices, List<Vector3> normals, List<Vector2> uvs, List<int> roofIndices)
        {
            // 4-corner gabled roof
            Vector3 p0 = localBase[0];
            Vector3 p1 = localBase[1];
            Vector3 p2 = localBase[2];
            Vector3 p3 = localBase[3];

            float d01 = Vector3.Distance(p0, p1);
            float d12 = Vector3.Distance(p1, p2);

            Vector3 midA, midB;
            Vector3 b0, b1, b2, b3;

            float ridgeHeight = Mathf.Clamp(height * 0.25f, 2.0f, 6.0f);
            float totalRidgeY = height + ridgeHeight;

            if (d01 < d12)
            {
                // Ridge connects midpoint(0,1) to midpoint(2,3)
                midA = (p0 + p1) * 0.5f; midA.y = totalRidgeY;
                midB = (p2 + p3) * 0.5f; midB.y = totalRidgeY;
                b0 = p0; b1 = p1; b2 = p2; b3 = p3;
            }
            else
            {
                // Ridge connects midpoint(1,2) to midpoint(3,0)
                midA = (p1 + p2) * 0.5f; midA.y = totalRidgeY;
                midB = (p3 + p0) * 0.5f; midB.y = totalRidgeY;
                b0 = p1; b1 = p2; b2 = p3; b3 = p0;
            }

            b0.y = height;
            b1.y = height;
            b2.y = height;
            b3.y = height;

            // Gable Triangle A (b0, b1, midA)
            AddTriangleTwoSided(b0, midA, b1, vertices, normals, uvs, roofIndices);

            // Gable Triangle B (b2, b3, midB)
            AddTriangleTwoSided(b2, midB, b3, vertices, normals, uvs, roofIndices);

            // Slope 1 Quad (b1, b2, midB, midA)
            AddQuadTwoSided(b1, b2, midB, midA, vertices, normals, uvs, roofIndices);

            // Slope 2 Quad (b3, b0, midA, midB)
            AddQuadTwoSided(b3, b0, midA, midB, vertices, normals, uvs, roofIndices);
        }

        private void AddTriangleTwoSided(Vector3 v0, Vector3 v1, Vector3 v2, List<Vector3> vertices, List<Vector3> normals, List<Vector2> uvs, List<int> indices)
        {
            Vector3 norm = Vector3.Cross(v1 - v0, v2 - v0).normalized;
            int baseIdx = vertices.Count;

            vertices.Add(v0); vertices.Add(v1); vertices.Add(v2);
            normals.Add(norm); normals.Add(norm); normals.Add(norm);
            uvs.Add(new Vector2(0f, 0f)); uvs.Add(new Vector2(0.5f, 1f)); uvs.Add(new Vector2(1f, 0f));

            indices.Add(baseIdx + 0); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
        }

        private void AddQuadTwoSided(Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3, List<Vector3> vertices, List<Vector3> normals, List<Vector2> uvs, List<int> indices)
        {
            Vector3 norm = Vector3.Cross(v1 - v0, v2 - v0).normalized;
            int baseIdx = vertices.Count;

            vertices.Add(v0); vertices.Add(v1); vertices.Add(v2); vertices.Add(v3);
            normals.Add(norm); normals.Add(norm); normals.Add(norm); normals.Add(norm);
            uvs.Add(new Vector2(0f, 0f)); uvs.Add(new Vector2(1f, 0f)); uvs.Add(new Vector2(1f, 1f)); uvs.Add(new Vector2(0f, 1f));

            // Face 1
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 3);

            // Reverse
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
            indices.Add(baseIdx + 0); indices.Add(baseIdx + 3); indices.Add(baseIdx + 2);
        }

        private int GetOrAddRoofVertex(TriangulationPoint tp, float height, List<Vector3> vertices, List<Vector2> uvs, List<Vector3> normals, Dictionary<uint, int> vertexMap)
        {
            uint key = (uint)(tp.X.GetHashCode() ^ (tp.Y.GetHashCode() << 2));
            if (!vertexMap.TryGetValue(key, out int index))
            {
                index = vertices.Count;
                vertices.Add(new Vector3((float)tp.X, height, (float)tp.Y));
                uvs.Add(new Vector2((float)tp.X * 0.1f, (float)tp.Y * 0.1f));
                normals.Add(Vector3.up);
                vertexMap[key] = index;
            }
            return index;
        }
    }
}
