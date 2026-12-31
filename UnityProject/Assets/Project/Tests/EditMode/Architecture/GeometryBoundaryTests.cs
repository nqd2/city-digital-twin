using NUnit.Framework;

namespace Project.Tests.EditMode.Architecture
{
    [TestFixture, Category("Architecture")]
    public class GeometryBoundaryTests
    {
        internal static void AssertCoreIsolation() =>
            ArchitectureProject.AssertNoReferences("Project.Geometry.Core",
                @"\b(OSM2Unity|Poly2Tri|Project\s*\.\s*Configuration|BrainFramework)\b");

        [Test]
        public void GeometryUnity_UsesExplicitSceneReferencesAndGenericProviders() =>
            ArchitectureProject.AssertNoReferences("Project.Geometry.Unity",
                @"\b(OSM2Unity|BrainFramework|BuildingVariant)\b|\b(GameObject|transform)\s*\??\.\s*Find\b");

        [Test]
        public void MapAndRoadNetwork_StayIndependentOfEachOtherAndImport()
        {
            ArchitectureProject.AssertNoReferences("Project.RoadNetwork", @"\bProject\s*\.\s*(Map|Import)\b");
            ArchitectureProject.AssertNoReferences("Project.Map", @"\bProject\s*\.\s*(RoadNetwork|Import)\b");
        }
    }
}
