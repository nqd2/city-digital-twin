using NUnit.Framework;

namespace Project.Tests.EditMode.Architecture
{
    [TestFixture, Category("Architecture")]
    public class TrafficBoundaryTests
    {
        [Test]
        public void TrafficModule_IsIsolatedFromAiVisualizationBootstrapAndUi() =>
            ArchitectureProject.AssertNoReferences("Project.Traffic",
                @"\b(BrainFramework|Project\s*\.\s*(TrafficAI|Visualization|Bootstrap)|UnityEngine\s*\.\s*UI)\b");

        [Test]
        public void TrafficAiModule_DoesNotAccessRenderingOrInstanceColors() =>
            ArchitectureProject.AssertNoReferences("Project.TrafficAI",
                @"\b(InstanceColors|Project\s*\.\s*(Visualization|Bootstrap|Geometry)|UnityEngine\s*\.\s*UI)\b");

        [Test]
        public void VisualizationModule_IsIsolatedFromTrafficAiBrainBootstrapAndGeometry() =>
            ArchitectureProject.AssertNoReferences("Project.Visualization",
                @"\b(BrainFramework|Project\s*\.\s*(TrafficAI|Bootstrap|Geometry))\b");
    }
}
