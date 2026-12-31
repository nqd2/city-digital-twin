using System;
using UnityEngine;

namespace Project.Geometry.Unity.Resources
{
    /// <summary>
    /// Generic lifecycle handle for a built runtime geometry hierarchy and its owned Unity resources.
    /// Domain-specific scene references live on derived interfaces (e.g. <see cref="IRoadGeometryInstance"/>,
    /// <see cref="IBuildingGeometryInstance"/>, <see cref="IEnvironmentGeometryInstance"/>).
    /// </summary>
    public interface IGeometryInstance : IDisposable
    {
        GameObject Root { get; }
        bool IsDisposed { get; }
    }

    /// <summary>
    /// Optional lifecycle contract for geometry instances holding GPU indirect registrations that
    /// must detach immediately on chunk deactivation before deferred scene/mesh disposal runs.
    /// </summary>
    public interface IIndirectRenderResourceOwner
    {
        void ReleaseIndirectResources();
    }
}
