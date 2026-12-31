using UnityEngine;

namespace Project.Geometry.Unity.Materials
{
    /// <summary>
    /// Consumer-owned contract for acquiring scaled two-submesh building variant meshes
    /// with explicit caller-owned vs provider-shared mesh semantics.
    /// </summary>
    public interface IBuildingVariantMeshProvider
    {
        /// <summary>
        /// Returns a scaled two-submesh mesh for the variant at <paramref name="libraryIndex"/>.
        /// Sets <paramref name="callerOwnsMesh"/> to <c>true</c> if the returned mesh is a fresh
        /// caller-owned instance, or <c>false</c> if it is shared by the provider.
        /// </summary>
        Mesh AcquireTwoSubmeshVariantMesh(int libraryIndex, float scaleX, float scaleZ, out bool callerOwnsMesh);
    }
}
