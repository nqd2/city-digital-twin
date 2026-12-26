using NUnit.Framework;
using Project.Tests.EditMode.Architecture;

namespace Project.Tests.EditMode
{
    // The baseline gate keys passed, ignored and failing tests by full NUnit name.
    // Keep these entry points while the focused suites own the checks.
    [TestFixture, Category("Architecture")]
    public class ArchitectureBoundaryTests
    {
        [Test]
        public void AsmdefGraph_HasZeroCircularDependencies_AndMatchesModularMonolithLayout() =>
            AssemblyDependencyTests.AssertAcyclicGraph();

        [Test]
        public void RuntimeModules_HaveZeroUnityEditorReferences() =>
            RuntimeIsolationTests.AssertRuntimeIsolation();

        [Test]
        public void GeometryCore_IsIsolatedFromOsm2UnityPoly2TriAndConfiguration() =>
            GeometryBoundaryTests.AssertCoreIsolation();

        [Test]
        public void AuditedScenes_HaveZeroMissingScripts() =>
            SceneReferenceTests.AuditedScenes_HaveZeroMissingScripts();

        [Test]
        public void HanoiBuildingPrefabs_HaveZeroMissingScripts() =>
            SceneReferenceTests.HanoiBuildingPrefabs_HaveZeroMissingScripts();
    }
}
