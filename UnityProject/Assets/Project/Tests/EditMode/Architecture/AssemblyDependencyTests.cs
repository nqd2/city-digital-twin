using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;

namespace Project.Tests.EditMode.Architecture
{
    [TestFixture, Category("Architecture")]
    public class AssemblyDependencyTests
    {
        [Test]
        public void AsmdefDependencies_StrictlyMatchPerModuleAllowlist()
        {
            var policy = ArchitectureProject.Policy.modules.ToDictionary(m => m.name);
            var actual = ArchitectureProject.Assemblies().Values;
            Assert.AreEqual(14, policy.Keys.Count(name => !name.StartsWith("Project.Tests.", StringComparison.Ordinal)));
            CollectionAssert.AreEquivalent(policy.Keys, actual.Select(m => m.name), "Missing, duplicate or obsolete asmdef");
            foreach (var module in actual)
            {
                CollectionAssert.IsSubsetOf(module.references, policy[module.name].references, module.name);
                if (module.name.EndsWith(".Editor", StringComparison.Ordinal))
                    CollectionAssert.AreEqual(new[] { "Editor" }, module.includePlatforms, module.name);
            }
        }

        internal static void AssertAcyclicGraph()
        {
            var modules = ArchitectureProject.Assemblies().Values.ToDictionary(m => m.name);
            var dependents = modules.Keys.ToDictionary(name => name, _ => new List<string>());
            var degree = modules.Keys.ToDictionary(name => name, _ => 0);
            foreach (var module in modules.Values)
            {
                foreach (string dependency in module.references.Where(modules.ContainsKey))
                {
                    dependents[dependency].Add(module.name);
                    degree[module.name]++;
                }
            }

            var ready = new Queue<string>(degree.Keys.Where(name => degree[name] == 0));
            while (ready.Count > 0)
            {
                foreach (string name in dependents[ready.Dequeue()])
                    if (--degree[name] == 0) ready.Enqueue(name);
            }
            CollectionAssert.IsEmpty(degree.Keys.Where(name => degree[name] > 0), "Dependency cycle");
        }

        [Test]
        public void InternalsVisibleTo_Declarations_MatchExplicitModuleAllowlist()
        {
            foreach (var module in ArchitectureProject.Policy.modules)
            {
                var friends = Assembly.Load(module.name).GetCustomAttributes<InternalsVisibleToAttribute>()
                    .Select(attribute => attribute.AssemblyName).ToArray();
                if (module.name == "Project.Import.Osm") Assert.IsEmpty(friends, module.name);
                CollectionAssert.IsSubsetOf(friends, module.friends, module.name);
            }
        }
    }
}
