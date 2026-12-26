using System;
using System.Collections.Generic;
using Project.Geometry.Unity.Resources;
using Project.WorldStreaming.Scheduling;
using Project.WorldStreaming.Spatial;
using UnityEngine;

namespace Project.WorldStreaming.Geometry
{
    /// <summary>
    /// Self-contained <see cref="IGeometryInstance"/> owning all Unity scene objects, generated meshes,
    /// and child geometry instances for a single streamed chunk at a specific <see cref="ChunkLodLevel"/>.
    /// </summary>
    public sealed class ChunkGeometryInstance : IGeometryInstance
    {
        private readonly GeometryResourceOwner _owner;
        private readonly List<IGeometryInstance> _childInstances = new List<IGeometryInstance>();
        private bool _disposed;

        public ChunkCoord Coord { get; }
        public ChunkLodLevel LodLevel { get; }
        public long EstimatedMemoryBytes { get; internal set; }
        public GameObject Root { get; }
        public bool IsDisposed => _disposed;

        internal GeometryResourceOwner ResourceOwner => _owner;
        public int OwnedMeshCount => _owner.OwnedMeshCount;
        public int OwnedMaterialCount => _owner.OwnedMaterialCount;

        internal ChunkGeometryInstance(
            ChunkCoord coord,
            ChunkLodLevel lodLevel,
            GameObject root,
            GeometryResourceOwner owner,
            long estimatedMemoryBytes)
        {
            Coord = coord;
            LodLevel = lodLevel;
            Root = root;
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            EstimatedMemoryBytes = estimatedMemoryBytes;
        }

        internal void AddChildInstance(IGeometryInstance child)
        {
            if (child != null)
            {
                _childInstances.Add(child);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            for (int i = _childInstances.Count - 1; i >= 0; i--)
            {
                _childInstances[i]?.Dispose();
            }
            _childInstances.Clear();

            _owner.Dispose();
        }
    }
}
