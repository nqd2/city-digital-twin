using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;

namespace Project.Tests.EditMode.Architecture
{
    internal static class ArchitectureProject
    {
        // Both the offline guard and these tests read the same checked-in contract.
        [Serializable]
        internal class ArchitecturePolicy
        {
            public Module[] modules = Array.Empty<Module>();
            public Script[] scripts = Array.Empty<Script>();
        }

        [Serializable]
        internal class Script
        {
            public string path = "";
            public string guid = "";
        }

        [Serializable]
        internal class Module
        {
            public string name = "";
            public string[] references = Array.Empty<string>();
            public string[] includePlatforms = Array.Empty<string>();
            public string[] friends = Array.Empty<string>();
        }

        internal static string Root => Path.GetFullPath(Path.Combine(Application.dataPath, "Project"));
        internal static ArchitecturePolicy Policy => JsonUtility.FromJson<ArchitecturePolicy>(File.ReadAllText(
            Path.Combine(Application.dataPath, "..", "..", "scripts", "architecture-policy.json")));

        internal static Dictionary<string, Module> Assemblies() =>
            Directory.GetFiles(Root, "*.asmdef", SearchOption.AllDirectories)
                .ToDictionary(path => Path.GetDirectoryName(path), path =>
                {
                    string text = File.ReadAllText(path);
                    var module = JsonUtility.FromJson<Module>(text);
                    if (IsRuntime(module.name)) StringAssert.DoesNotContain("UnityEditor", text, path);
                    return module;
                });

        internal static IEnumerable<string> GenericModules => Policy.modules.Select(m => m.name)
            .Where(name => IsRuntime(name) && name != "Project.Configuration" && name != "Project.Bootstrap");

        internal static bool IsRuntime(string name) => !name.EndsWith(".Editor", StringComparison.Ordinal)
            && !name.StartsWith("Project.Tests.", StringComparison.Ordinal);

        internal static void AssertNoReferences(string name, string pattern)
        {
            var assemblies = Assemblies();
            var module = assemblies.Single(pair => pair.Value.name == name);
            var forbidden = new Regex(pattern);
            foreach (string reference in module.Value.references)
                Assert.IsFalse(forbidden.IsMatch(reference), $"{name} references {reference}");

            foreach (string path in Directory.EnumerateFiles(module.Key, "*.cs", SearchOption.AllDirectories))
            {
                string owner = Path.GetDirectoryName(path);
                while (!assemblies.ContainsKey(owner)) owner = Path.GetDirectoryName(owner);
                if (owner != module.Key) continue;

                string code = Regex.Replace(File.ReadAllText(path), @"/\*[\s\S]*?\*/|//[^\r\n]*", " ");
                Match match = forbidden.Match(code);
                Assert.IsFalse(match.Success, $"{name}: forbidden '{match.Value}' in {path}");
            }
        }
    }
}
