using NUnit.Framework;
using Project.Configuration.Hanoi;
using Project.Geometry.Unity.Materials;

namespace Project.Tests.EditMode.Architecture
{
    [TestFixture, Category("Architecture")]
    public class RegionalConfigurationTests
    {
        [Test]
        public void HanoiCatalog_ImplementsConsumerOwnedContracts()
        {
            var contracts = new[]
            {
                typeof(IRoadMaterialProvider), typeof(IEnvironmentMaterialProvider),
                typeof(IBuildingMaterialProvider), typeof(IBuildingPrefabProvider),
                typeof(IBuildingVariantCatalog), typeof(IBuildingVariantMeshProvider)
            };
            Assert.AreEqual("Project.Configuration", typeof(HanoiMaterialCatalog).Assembly.GetName().Name);
            foreach (var contract in contracts)
            {
                Assert.AreEqual("Project.Geometry.Unity", contract.Assembly.GetName().Name, contract.Name);
                Assert.IsTrue(contract.IsAssignableFrom(typeof(IHanoiMaterialProvider)), contract.Name);
                Assert.IsTrue(contract.IsAssignableFrom(typeof(HanoiMaterialCatalog)), contract.Name);
            }
        }

        [Test]
        public void GenericModules_DoNotImportRegionalConfiguration()
        {
            // The two BuildingStyleMode values belong to Geometry.Core, not Configuration.
            foreach (string name in ArchitectureProject.GenericModules)
                ArchitectureProject.AssertNoReferences(name,
                    @"\bProject\s*\.\s*Configuration\b|\bI?Hanoi(?!Hybrid\b|ProceduralOnly\b)\w*");
        }
    }
}
