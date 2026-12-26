using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Tests.EditMode
{
    [TestFixture]
    [Category("Architecture")]
    public class ArchitectureBoundaryTests
    {
        private static readonly string[] ExpectedProjectModules =
        {
            "Project.Foundation",
            "Project.Map",
            "Project.RoadNetwork",
            "Project.Import.Osm",
            "Project.Configuration",
            "Project.Geometry.Core",
            "Project.Geometry.Unity",
            "Project.Geometry.Editor",
            "Project.Traffic",
            "Project.TrafficAI",
            "Project.Visualization",
            "Project.Bootstrap",
            "Project.Diagnostics.Editor"
        };

        private static readonly string[] RuntimeModules =
        {
            "Project.Foundation",
            "Project.Map",
            "Project.RoadNetwork",
            "Project.Import.Osm",
            "Project.Configuration",
            "Project.Geometry.Core",
            "Project.Geometry.Unity",
            "Project.Traffic",
            "Project.TrafficAI",
            "Project.Visualization",
            "Project.Bootstrap"
        };

        private static readonly string[] ObsoleteModules =
        {
            "Project.Runtime.MapData",
            "Project.Traffic.Framework",
            "Project.Runtime.Traffic",
            "Project.Runtime.Traffic.BrainAdapter",
            "Project.Editor"
        };

        private static readonly string[] AuditedScenes =
        {
            "Assets/Project/Scenes/TrafficSimulationDemo.unity",
            "Assets/NgaTuSo500.unity",
            "Assets/Project/Scenes/TrafficBrainDemo.unity",
            "Assets/Project/Scenes/NguyenTrai_200.unity"
        };

        private static readonly Dictionary<string, string[]> ModuleReferenceAllowlist =
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["Project.Foundation"] = new[]
                {
                    "Unity.Mathematics"
                },
                ["Project.Map"] = new[]
                {
                    "Project.Foundation"
                },
                ["Project.RoadNetwork"] = new[]
                {
                    "Project.Foundation"
                },
                ["Project.Import.Osm"] = new[]
                {
                    "Project.Foundation",
                    "Project.Map",
                    "Project.RoadNetwork"
                },
                ["Project.Configuration"] = new[]
                {
                    "Project.Foundation",
                    "Project.RoadNetwork",
                    "Project.Geometry.Core",
                    "Project.Geometry.Unity",
                    "Unity.RenderPipelines.Universal.Runtime",
                    "Unity.RenderPipelines.Core.Runtime"
                },
                ["Project.Geometry.Core"] = new[]
                {
                    "Project.Foundation",
                    "Project.RoadNetwork",
                    "Unity.Mathematics"
                },
                ["Project.Geometry.Unity"] = new[]
                {
                    "Project.Foundation",
                    "Project.RoadNetwork",
                    "Project.Geometry.Core",
                    "Unity.RenderPipelines.Universal.Runtime",
                    "Unity.RenderPipelines.Core.Runtime",
                    "Unity.Mathematics"
                },
                ["Project.Traffic"] = new[]
                {
                    "Project.Foundation",
                    "Project.RoadNetwork",
                    "Unity.Burst",
                    "Unity.Collections",
                    "Unity.Mathematics"
                },
                ["Project.TrafficAI"] = new[]
                {
                    "Project.Foundation",
                    "Project.Traffic",
                    "BrainFramework",
                    "Unity.Mathematics"
                },
                ["Project.Visualization"] = new[]
                {
                    "Project.Foundation",
                    "Project.RoadNetwork",
                    "Project.Traffic",
                    "UnityEngine.UI",
                    "Unity.Collections",
                    "Unity.Mathematics"
                },
                ["Project.Bootstrap"] = new[]
                {
                    "Project.Foundation",
                    "Project.Map",
                    "Project.RoadNetwork",
                    "Project.Configuration",
                    "Project.Geometry.Core",
                    "Project.Geometry.Unity",
                    "Project.Traffic",
                    "Project.TrafficAI",
                    "Project.Visualization",
                    "BrainFramework",
                    "Unity.Collections",
                    "Unity.Mathematics"
                },
                ["Project.Geometry.Editor"] = new[]
                {
                    "Project.Foundation",
                    "Project.Map",
                    "Project.RoadNetwork",
                    "Project.Import.Osm",
                    "Project.Configuration",
                    "Project.Geometry.Core",
                    "Project.Geometry.Unity",
                    "Project.Traffic",
                    "Project.Visualization",
                    "Project.Bootstrap",
                    "OSM2Unity",
                    "OSM2Unity.Editor",
                    "Unity.AI.Navigation",
                    "Unity.AI.Navigation.Editor",
                    "Unity.RenderPipelines.Universal.Runtime",
                    "Unity.RenderPipelines.Core.Runtime",
                    "Unity.Mathematics",
                    "Unity.Collections"
                },
                ["Project.Diagnostics.Editor"] = new[]
                {
                    "Project.Foundation",
                    "Project.Map",
                    "Project.RoadNetwork",
                    "Project.Import.Osm",
                    "Project.Configuration",
                    "Project.Geometry.Core",
                    "Project.Geometry.Unity",
                    "Project.Geometry.Editor",
                    "Project.Traffic",
                    "Project.TrafficAI",
                    "Project.Visualization",
                    "Project.Bootstrap",
                    "BrainFramework",
                    "Unity.Collections",
                    "Unity.Mathematics",
                    "Unity.RenderPipelines.Universal.Runtime",
                    "Unity.AI.Navigation"
                },
                ["Project.Tests.EditMode"] = new[]
                {
                    "Project.Foundation",
                    "Project.Map",
                    "Project.RoadNetwork",
                    "Project.Import.Osm",
                    "Project.Configuration",
                    "Project.Geometry.Core",
                    "Project.Geometry.Unity",
                    "Project.Geometry.Editor",
                    "Project.Traffic",
                    "Project.TrafficAI",
                    "Project.Visualization",
                    "Project.Bootstrap",
                    "Project.Diagnostics.Editor",
                    "BrainFramework",
                    "OSM2Unity",
                    "OSM2Unity.Editor",
                    "Unity.Burst",
                    "Unity.Collections",
                    "Unity.Mathematics",
                    "Unity.AI.Navigation"
                },
                ["Project.Tests.PlayMode"] = new[]
                {
                    "Project.Foundation",
                    "Project.Map",
                    "Project.RoadNetwork",
                    "Project.Import.Osm",
                    "Project.Configuration",
                    "Project.Geometry.Core",
                    "Project.Geometry.Unity",
                    "Project.Traffic",
                    "Project.TrafficAI",
                    "Project.Visualization",
                    "Project.Bootstrap",
                    "BrainFramework",
                    "Unity.Burst",
                    "Unity.Collections",
                    "Unity.Mathematics",
                    "UnityEngine.UI"
                }
            };

        private static readonly Dictionary<string, string[]> InternalsVisibleToAllowlist =
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["Project.Geometry.Core"] = new[] { "Project.Geometry.Unity", "Project.Geometry.Editor", "Project.Tests.EditMode" },
                ["Project.Geometry.Unity"] = new[] { "Project.Geometry.Editor", "Project.Tests.EditMode" },
                ["Project.Geometry.Editor"] = new[] { "Project.Tests.EditMode" },
                ["Project.Traffic"] = new[] { "Project.Tests.EditMode", "Project.Tests.PlayMode" },
                ["Project.TrafficAI"] = new[] { "Project.Tests.EditMode", "Project.Tests.PlayMode" }
            };

        [Serializable]
        private class AsmdefData
        {
            public string name;
            public string rootNamespace;
            public string[] references;
            public string[] includePlatforms;
            public bool allowUnsafeCode;
        }

        private sealed class AsmdefInfo
        {
            public string FilePath;
            public string DirectoryPath;
            public AsmdefData Data;
        }

        private static string ProjectAssetsRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "Project"));

        private static Dictionary<string, AsmdefInfo> LoadAllProjectAsmdefs()
        {
            string root = ProjectAssetsRoot;
            string[] files = Directory.GetFiles(root, "*.asmdef", SearchOption.AllDirectories);
            var map = new Dictionary<string, AsmdefInfo>(StringComparer.Ordinal);

            foreach (string file in files)
            {
                string json = File.ReadAllText(file);
                AsmdefData data = JsonUtility.FromJson<AsmdefData>(json);
                Assert.IsNotNull(data, $"Failed to parse asmdef JSON at {file}");
                Assert.IsFalse(string.IsNullOrWhiteSpace(data.name), $"Asmdef missing name at {file}");
                Assert.IsFalse(map.ContainsKey(data.name), $"Duplicate asmdef name '{data.name}' at {file}");

                map[data.name] = new AsmdefInfo
                {
                    FilePath = file,
                    DirectoryPath = Path.GetFullPath(Path.GetDirectoryName(file)),
                    Data = data
                };
            }

            return map;
        }

        [Test]
        public void AsmdefGraph_HasZeroCircularDependencies_AndMatchesModularMonolithLayout()
        {
            Dictionary<string, AsmdefInfo> asmdefs = LoadAllProjectAsmdefs();

            foreach (string expected in ExpectedProjectModules)
            {
                Assert.IsTrue(asmdefs.ContainsKey(expected), $"Expected module asmdef '{expected}' was not found under Assets/Project.");
            }

            foreach (string obsolete in ObsoleteModules)
            {
                Assert.IsFalse(asmdefs.ContainsKey(obsolete), $"Obsolete legacy asmdef '{obsolete}' must be removed.");
            }

            // Kahn's algorithm topological sort across all Assets/Project/**/*.asmdef
            var inDegree = new Dictionary<string, int>(StringComparer.Ordinal);
            var dependents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string name in asmdefs.Keys)
            {
                inDegree[name] = 0;
                dependents[name] = new List<string>();
            }

            foreach (var kv in asmdefs)
            {
                string consumer = kv.Key;
                string[] refs = kv.Value.Data.references;
                if (refs == null) continue;

                var seenRefs = new HashSet<string>(StringComparer.Ordinal);
                foreach (string r in refs)
                {
                    if (string.IsNullOrEmpty(r) || !seenRefs.Add(r)) continue;
                    if (!asmdefs.ContainsKey(r)) continue;

                    Assert.AreNotEqual(consumer, r, $"Self-referential asmdef detected: '{consumer}'");
                    dependents[r].Add(consumer);
                    inDegree[consumer]++;
                }
            }

            var queue = new Queue<string>();
            foreach (var kv in inDegree)
            {
                if (kv.Value == 0) queue.Enqueue(kv.Key);
            }

            int visited = 0;
            while (queue.Count > 0)
            {
                string cur = queue.Dequeue();
                visited++;
                foreach (string dep in dependents[cur])
                {
                    inDegree[dep]--;
                    if (inDegree[dep] == 0) queue.Enqueue(dep);
                }
            }

            if (visited != asmdefs.Count)
            {
                var cycleNodes = inDegree.Where(kv => kv.Value > 0).Select(kv => kv.Key).OrderBy(n => n);
                Assert.Fail($"Circular .asmdef dependency detected involving: {string.Join(", ", cycleNodes)}");
            }
        }

        [Test]
        public void RuntimeModules_HaveZeroUnityEditorReferences()
        {
            Dictionary<string, AsmdefInfo> asmdefs = LoadAllProjectAsmdefs();
            List<string> allAsmdefDirs = asmdefs.Values
                .Select(a => NormalizeDir(a.DirectoryPath))
                .OrderByDescending(d => d.Length)
                .ToList();

            var violations = new List<string>();

            foreach (string moduleName in RuntimeModules)
            {
                Assert.IsTrue(asmdefs.TryGetValue(moduleName, out AsmdefInfo info), $"Missing runtime module '{moduleName}'.");

                if (info.Data.includePlatforms != null &&
                    info.Data.includePlatforms.Any(p => string.Equals(p, "Editor", StringComparison.OrdinalIgnoreCase)))
                {
                    violations.Add($"{moduleName}: runtime asmdef has includePlatforms=['Editor']");
                }

                if (info.Data.references != null)
                {
                    foreach (string r in info.Data.references)
                    {
                        if (string.IsNullOrEmpty(r)) continue;
                        if (r.EndsWith(".Editor", StringComparison.OrdinalIgnoreCase) ||
                            r.IndexOf("UnityEditor", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            violations.Add($"{moduleName}: runtime asmdef references Editor assembly '{r}'");
                        }
                    }
                }

                string moduleDirNorm = NormalizeDir(info.DirectoryPath);
                string[] csFiles = Directory.GetFiles(info.DirectoryPath, "*.cs", SearchOption.AllDirectories);

                foreach (string csFile in csFiles)
                {
                    // Ensure nested asmdef subdirectories (if any) belong to their closest asmdef
                    string fileDirNorm = NormalizeDir(Path.GetDirectoryName(csFile));
                    string owningDir = allAsmdefDirs.FirstOrDefault(d => fileDirNorm.StartsWith(d, StringComparison.OrdinalIgnoreCase));
                    if (!string.Equals(owningDir, moduleDirNorm, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string raw = File.ReadAllText(csFile);
                    string stripped = StripComments(raw);
                    if (Regex.IsMatch(stripped, @"\busing\s+UnityEditor\b") ||
                        Regex.IsMatch(stripped, @"\bUnityEditor\s*\."))
                    {
                        string relPath = csFile.Replace('\\', '/');
                        violations.Add($"{moduleName}: UnityEditor reference found in {relPath}");
                    }
                }
            }

            Assert.IsEmpty(violations, "Runtime modules must not reference UnityEditor:\n" + string.Join("\n", violations));
        }

        [Test]
        public void GeometryCore_IsIsolatedFromOsm2UnityPoly2TriAndConfiguration()
        {
            Dictionary<string, AsmdefInfo> asmdefs = LoadAllProjectAsmdefs();
            Assert.IsTrue(asmdefs.TryGetValue("Project.Geometry.Core", out AsmdefInfo coreInfo), "Missing Project.Geometry.Core.");

            string[] refs = coreInfo.Data.references ?? Array.Empty<string>();
            foreach (string forbidden in new[] { "OSM2Unity", "OSM2Unity.Editor", "Project.Configuration", "BrainFramework" })
            {
                Assert.IsFalse(
                    refs.Contains(forbidden, StringComparer.OrdinalIgnoreCase),
                    $"Project.Geometry.Core must not reference '{forbidden}'.");
            }

            var violations = new List<string>();
            foreach (string csFile in Directory.GetFiles(coreInfo.DirectoryPath, "*.cs", SearchOption.AllDirectories))
            {
                string stripped = StripComments(File.ReadAllText(csFile));
                if (Regex.IsMatch(stripped, @"\busing\s+(Poly2Tri|OSM2Unity)\b"))
                {
                    violations.Add(csFile.Replace('\\', '/'));
                }
            }

            Assert.IsEmpty(violations, "Project.Geometry.Core files must not import Poly2Tri or OSM2Unity:\n" + string.Join("\n", violations));
        }

        [Test]
        public void GeometryUnity_IsIsolatedFromConfigurationAndHanoiTypes()
        {
            AssertModuleIsolation(
                moduleName: "Project.Geometry.Unity",
                forbiddenAsmdefRefs: new[]
                {
                    "Project.Configuration",
                    "OSM2Unity",
                    "OSM2Unity.Editor",
                    "BrainFramework"
                },
                forbiddenSourcePatterns: new[]
                {
                    @"\busing\s+Project\.Configuration\b",
                    @"\bProject\.Configuration\b",
                    @"\bIHanoiMaterialProvider\b",
                    @"\bHanoiMaterialCatalog\b",
                    @"\bHanoiLightingPreset\b",
                    @"\bHanoiLightingConfig\b",
                    @"\bHanoiTrimRegions\b",
                    @"\bHanoiTrimAtlasAdapter\b",
                    @"\bHanoiAssetPaths\b",
                    @"\bBuildingVariant\b",
                    @"\bGameObject\s*\.\s*Find\b",
                    @"\btransform\s*\.\s*Find\s*\("
                });
        }

        [Test]
        public void AsmdefDependencies_StrictlyMatchPerModuleAllowlist()
        {
            Dictionary<string, AsmdefInfo> asmdefs = LoadAllProjectAsmdefs();
            var violations = new List<string>();

            foreach (var kv in asmdefs)
            {
                string moduleName = kv.Key;
                if (!ModuleReferenceAllowlist.TryGetValue(moduleName, out string[] allowedArray))
                {
                    violations.Add($"Unexpected .asmdef not present in ModuleReferenceAllowlist: '{moduleName}' ({kv.Value.FilePath})");
                    continue;
                }

                var allowed = new HashSet<string>(allowedArray, StringComparer.Ordinal);
                string[] actualRefs = kv.Value.Data.references ?? Array.Empty<string>();
                foreach (string r in actualRefs)
                {
                    if (string.IsNullOrEmpty(r)) continue;
                    if (!allowed.Contains(r))
                    {
                        violations.Add($"{moduleName}: forbidden .asmdef reference '{r}'");
                    }
                }
            }

            foreach (string expectedModule in ModuleReferenceAllowlist.Keys)
            {
                if (!asmdefs.ContainsKey(expectedModule))
                {
                    violations.Add($"Expected allowlisted .asmdef missing from Assets/Project: '{expectedModule}'");
                }
            }

            Assert.IsEmpty(violations, "Per-module .asmdef allowlist violations:\n" + string.Join("\n", violations));
        }

        [Test]
        public void TrafficModule_IsIsolatedFromAiVisualizationBootstrapAndUi()
        {
            AssertModuleIsolation(
                moduleName: "Project.Traffic",
                forbiddenAsmdefRefs: new[] { "BrainFramework", "Project.TrafficAI", "Project.Visualization", "Project.Bootstrap", "UnityEngine.UI" },
                forbiddenSourcePatterns: new[]
                {
                    @"\busing\s+BrainFramework\b",
                    @"\bBrainFramework\s*\.",
                    @"\busing\s+Project\.TrafficAI\b",
                    @"\busing\s+Project\.Visualization\b",
                    @"\busing\s+Project\.Bootstrap\b",
                    @"\busing\s+UnityEngine\.UI\b"
                });
        }

        [Test]
        public void TrafficAiModule_IsIsolatedFromVisualizationAndBootstrap()
        {
            AssertModuleIsolation(
                moduleName: "Project.TrafficAI",
                forbiddenAsmdefRefs: new[] { "Project.Visualization", "Project.Bootstrap", "UnityEngine.UI", "Project.Geometry.Core", "Project.Geometry.Unity", "Project.Geometry.Editor" },
                forbiddenSourcePatterns: new[]
                {
                    @"\busing\s+Project\.Visualization\b",
                    @"\busing\s+Project\.Bootstrap\b",
                    @"\busing\s+UnityEngine\.UI\b",
                    @"\busing\s+Project\.Geometry\b"
                });
        }

        [Test]
        public void VisualizationModule_IsIsolatedFromTrafficAiBrainBootstrapAndGeometry()
        {
            AssertModuleIsolation(
                moduleName: "Project.Visualization",
                forbiddenAsmdefRefs: new[]
                {
                    "Project.TrafficAI",
                    "BrainFramework",
                    "Project.Bootstrap",
                    "Project.Geometry.Core",
                    "Project.Geometry.Unity",
                    "Project.Geometry.Editor",
                    "Project.Configuration"
                },
                forbiddenSourcePatterns: new[]
                {
                    @"\busing\s+Project\.TrafficAI\b",
                    @"\busing\s+BrainFramework\b",
                    @"\bBrainFramework\s*\.",
                    @"\busing\s+Project\.Bootstrap\b",
                    @"\busing\s+Project\.Geometry\b",
                    @"\busing\s+Project\.Configuration\b"
                });
        }

        [Test]
        public void InternalsVisibleTo_Declarations_MatchExplicitModuleAllowlist()
        {
            Dictionary<string, AsmdefInfo> asmdefs = LoadAllProjectAsmdefs();
            List<(string Name, string DirNorm)> sortedDirs = asmdefs
                .Select(kv => (Name: kv.Key, DirNorm: NormalizeDir(kv.Value.DirectoryPath)))
                .OrderByDescending(x => x.DirNorm.Length)
                .ToList();

            var violations = new List<string>();
            var ivtRegex = new Regex(@"\[\s*assembly\s*:\s*(?:System\.Runtime\.CompilerServices\.)?InternalsVisibleTo\s*\(\s*""([^""]+)""\s*\)\s*\]", RegexOptions.Compiled);

            foreach (string csFile in Directory.GetFiles(ProjectAssetsRoot, "*.cs", SearchOption.AllDirectories))
            {
                string stripped = StripComments(File.ReadAllText(csFile));
                MatchCollection matches = ivtRegex.Matches(stripped);
                if (matches.Count == 0) continue;

                string fileDirNorm = NormalizeDir(Path.GetDirectoryName(csFile));
                string owningModule = sortedDirs.FirstOrDefault(x => fileDirNorm.StartsWith(x.DirNorm, StringComparison.OrdinalIgnoreCase)).Name;
                if (string.IsNullOrEmpty(owningModule))
                {
                    violations.Add($"InternalsVisibleTo found outside any module asmdef: {csFile.Replace('\\', '/')}");
                    continue;
                }

                InternalsVisibleToAllowlist.TryGetValue(owningModule, out string[] allowedFriends);
                var allowedSet = allowedFriends != null
                    ? new HashSet<string>(allowedFriends, StringComparer.Ordinal)
                    : new HashSet<string>(StringComparer.Ordinal);

                foreach (Match m in matches)
                {
                    string friend = m.Groups[1].Value;
                    if (!allowedSet.Contains(friend))
                    {
                        violations.Add($"{owningModule}: unauthorized InternalsVisibleTo(\"{friend}\") in {csFile.Replace('\\', '/')}");
                    }
                }
            }

            Assert.IsEmpty(violations, "InternalsVisibleTo audit violations:\n" + string.Join("\n", violations));
        }

        private static void AssertModuleIsolation(string moduleName, string[] forbiddenAsmdefRefs, string[] forbiddenSourcePatterns)
        {
            Dictionary<string, AsmdefInfo> asmdefs = LoadAllProjectAsmdefs();
            Assert.IsTrue(asmdefs.TryGetValue(moduleName, out AsmdefInfo info), $"Missing module '{moduleName}'.");

            var violations = new List<string>();
            string[] actualRefs = info.Data.references ?? Array.Empty<string>();
            foreach (string forbidden in forbiddenAsmdefRefs)
            {
                if (actualRefs.Contains(forbidden, StringComparer.OrdinalIgnoreCase))
                {
                    violations.Add($"{moduleName}: forbidden .asmdef reference '{forbidden}'");
                }
            }

            List<string> allAsmdefDirs = asmdefs.Values
                .Select(a => NormalizeDir(a.DirectoryPath))
                .OrderByDescending(d => d.Length)
                .ToList();
            string moduleDirNorm = NormalizeDir(info.DirectoryPath);

            foreach (string csFile in Directory.GetFiles(info.DirectoryPath, "*.cs", SearchOption.AllDirectories))
            {
                string fileDirNorm = NormalizeDir(Path.GetDirectoryName(csFile));
                string owningDir = allAsmdefDirs.FirstOrDefault(d => fileDirNorm.StartsWith(d, StringComparison.OrdinalIgnoreCase));
                if (!string.Equals(owningDir, moduleDirNorm, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string stripped = StripComments(File.ReadAllText(csFile));
                foreach (string pattern in forbiddenSourcePatterns)
                {
                    if (Regex.IsMatch(stripped, pattern, RegexOptions.IgnoreCase))
                    {
                        violations.Add($"{moduleName}: forbidden source match '{pattern}' in {csFile.Replace('\\', '/')}");
                    }
                }
            }

            Assert.IsEmpty(violations, $"{moduleName} isolation violations:\n" + string.Join("\n", violations));
        }

        [Test]
        public void AuditedScenes_HaveZeroMissingScripts()
        {
            var missingScriptErrors = new List<string>();

            try
            {
                foreach (string scenePath in AuditedScenes)
                {
                    string fullPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", scenePath));
                    Assert.IsTrue(File.Exists(fullPath), $"Required scene does not exist: {scenePath}");

                    Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                    Assert.IsTrue(scene.IsValid() && scene.isLoaded, $"Failed to open scene: {scenePath}");

                    GameObject[] roots = scene.GetRootGameObjects();
                    foreach (GameObject root in roots)
                    {
                        Transform[] transforms = root.GetComponentsInChildren<Transform>(includeInactive: true);
                        foreach (Transform t in transforms)
                        {
                            Component[] components = t.gameObject.GetComponents<Component>();
                            for (int i = 0; i < components.Length; i++)
                            {
                                if (components[i] == null)
                                {
                                    missingScriptErrors.Add($"{scenePath} :: {GetHierarchyPath(t)} (component index {i})");
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }

            Assert.IsEmpty(
                missingScriptErrors,
                $"Found {missingScriptErrors.Count} Missing Script component(s) in audited scenes:\n" +
                string.Join("\n", missingScriptErrors.Take(50)));
        }

        [Test]
        public void HanoiBuildingPrefabs_HaveZeroMissingScripts()
        {
            const string prefabsAssetDir = "Assets/Project/Hanoi/Library/Prefabs";
            string prefabsDiskDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", prefabsAssetDir));
            if (!Directory.Exists(prefabsDiskDir))
            {
                Assert.Ignore($"Prefabs directory not found: {prefabsAssetDir}");
            }

            string[] prefabFiles = Directory.GetFiles(prefabsDiskDir, "*.prefab", SearchOption.AllDirectories);
            Assert.Greater(prefabFiles.Length, 0, $"Expected building prefabs under {prefabsAssetDir}.");

            var missing = new List<string>();
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

            foreach (string fullFile in prefabFiles)
            {
                string relAssetPath = fullFile.Substring(projectRoot.Length + 1).Replace('\\', '/');
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(relAssetPath);
                if (prefab == null)
                {
                    missing.Add($"{relAssetPath} :: failed to load prefab");
                    continue;
                }

                Transform[] transforms = prefab.GetComponentsInChildren<Transform>(includeInactive: true);
                foreach (Transform t in transforms)
                {
                    Component[] comps = t.gameObject.GetComponents<Component>();
                    for (int i = 0; i < comps.Length; i++)
                    {
                        if (comps[i] == null)
                        {
                            missing.Add($"{relAssetPath} :: {GetHierarchyPath(t)} (component index {i})");
                        }
                    }
                }
            }

            Assert.IsEmpty(
                missing,
                $"Found {missing.Count} Missing Script component(s) in Hanoi building prefabs:\n" +
                string.Join("\n", missing.Take(50)));
        }

        private static string NormalizeDir(string dir)
        {
            string full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full + Path.DirectorySeparatorChar;
        }

        private static string StripComments(string source)
        {
            // Remove /* ... */ block comments and // ... line comments
            string noBlock = Regex.Replace(source, @"/\*[\s\S]*?\*/", string.Empty);
            return Regex.Replace(noBlock, @"//[^\r\n]*", string.Empty);
        }

        private static string GetHierarchyPath(Transform t)
        {
            var parts = new Stack<string>();
            Transform cur = t;
            while (cur != null)
            {
                parts.Push(cur.name);
                cur = cur.parent;
            }
            return string.Join("/", parts);
        }
    }
}
