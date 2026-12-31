using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Project.Tests.EditMode.Architecture
{
    [TestFixture, Category("Architecture")]
    public class RuntimeIsolationTests
    {
        internal static void AssertRuntimeIsolation()
        {
            foreach (var module in ArchitectureProject.Assemblies().Values.Where(m => ArchitectureProject.IsRuntime(m.name)))
            {
                CollectionAssert.DoesNotContain(module.includePlatforms, "Editor", module.name);
                Assert.IsFalse(module.references.Any(r => r.EndsWith(".Editor", StringComparison.Ordinal)), module.name);
                ArchitectureProject.AssertNoReferences(module.name, @"\bUnityEditor\b");
            }
        }

        [Test]
        public void ProjectAssets_HaveNoPersonalPaths()
        {
            var personalPath = new Regex(@"(?i)c:[\\/]+users[\\/]+");
            foreach (string path in Directory.EnumerateFiles(ArchitectureProject.Root, "*", SearchOption.AllDirectories))
            {
                // Skip binary assets, including the optional local model library.
                using var file = new StreamReader(path);
                var buffer = new char[8192];
                int length = file.ReadBlock(buffer, 0, buffer.Length);
                if (Array.IndexOf(buffer, '\0', 0, length) >= 0) continue;
                string overlap = "";
                while (length > 0)
                {
                    string chunk = overlap + new string(buffer, 0, length);
                    Assert.IsFalse(personalPath.IsMatch(chunk), path);
                    overlap = chunk.Substring(Math.Max(0, chunk.Length - 16));
                    length = file.ReadBlock(buffer, 0, buffer.Length);
                }
            }
        }
    }
}
