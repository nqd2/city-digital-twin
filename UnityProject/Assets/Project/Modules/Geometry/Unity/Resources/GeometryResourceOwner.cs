using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Geometry.Unity.Resources
{
    /// <summary>
    /// Explicit 4-category Unity resource ownership classification.
    /// </summary>
    public enum ResourceOwnershipKind
    {
        /// <summary>Created for and owned by this geometry instance; destroyed once when unreferenced or disposed.</summary>
        Owned = 0,

        /// <summary>Shared runtime/catalog asset; never destroyed by this geometry instance.</summary>
        Shared = 1,

        /// <summary>Secondary consumer binding (e.g. MeshCollider sharing MeshFilter's mesh); detached before release.</summary>
        Borrowed = 2,

        /// <summary>Persistent disk asset (identified via isPersistentAsset); never destroyed.</summary>
        Persistent = 3
    }

    /// <summary>
    /// Tracks explicit 4-category ownership (Owned / Shared / Borrowed / Persistent) and consumer
    /// ref-counting for procedural Unity <see cref="Mesh"/>, <see cref="Material"/>, and <see cref="GameObject"/>
    /// instances with PlayMode deferred <c>Destroy</c> vs EditMode <c>DestroyImmediate</c> safety.
    /// </summary>
    public sealed class GeometryResourceOwner : IDisposable
    {
        private readonly Func<UnityEngine.Object, bool> _isPersistentAsset;
        private readonly MeshConsumerTracker _meshTracker;
        private readonly Dictionary<Material, ResourceOwnershipKind> _materialOwnership = new Dictionary<Material, ResourceOwnershipKind>();
        private readonly HashSet<GameObject> _ownedGameObjects = new HashSet<GameObject>();
        private readonly HashSet<int> _destroyedInstanceIds = new HashSet<int>();

        private GameObject _root;
        private bool _disposed;

        public GeometryResourceOwner(Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            _isPersistentAsset = isPersistentAsset;
            _meshTracker = new MeshConsumerTracker(IsPersistent, DestroySafeOnce);
        }

        public GameObject Root => _root;
        public bool IsDisposed => _disposed;
        public int DestroyedObjectCount => _destroyedInstanceIds.Count;
        public int OwnedMeshCount => _meshTracker.OwnedMeshCount;

        public int OwnedMaterialCount
        {
            get
            {
                int count = 0;
                foreach (var kv in _materialOwnership)
                {
                    if (kv.Value == ResourceOwnershipKind.Owned) count++;
                }
                return count;
            }
        }

        public void SetRoot(GameObject root)
        {
            ThrowIfDisposed();
            _root = root;
            if (root != null)
            {
                _ownedGameObjects.Add(root);
            }
        }

        public void TrackOwnedGameObject(GameObject go)
        {
            ThrowIfDisposed();
            if (go != null)
            {
                _ownedGameObjects.Add(go);
            }
        }

        public ResourceOwnershipKind RegisterOwnedMesh(Mesh mesh)
        {
            ThrowIfDisposed();
            if (mesh == null) return ResourceOwnershipKind.Shared;
            return _meshTracker.RegisterMesh(mesh, ResourceOwnershipKind.Owned);
        }

        public ResourceOwnershipKind RegisterSharedMesh(Mesh mesh)
        {
            ThrowIfDisposed();
            if (mesh == null) return ResourceOwnershipKind.Shared;
            return _meshTracker.RegisterMesh(mesh, ResourceOwnershipKind.Shared);
        }

        public ResourceOwnershipKind RegisterOwnedMaterial(Material material)
        {
            ThrowIfDisposed();
            if (material == null) return ResourceOwnershipKind.Shared;
            return RegisterMaterialInternal(material, ResourceOwnershipKind.Owned);
        }

        public ResourceOwnershipKind RegisterSharedMaterial(Material material)
        {
            ThrowIfDisposed();
            if (material == null) return ResourceOwnershipKind.Shared;
            return RegisterMaterialInternal(material, ResourceOwnershipKind.Shared);
        }

        public ResourceOwnershipKind RegisterSharedMaterialIfUntracked(Material material)
        {
            ThrowIfDisposed();
            if (material == null) return ResourceOwnershipKind.Shared;
            if (_materialOwnership.TryGetValue(material, out var existing))
            {
                return existing;
            }
            return RegisterMaterialInternal(material, ResourceOwnershipKind.Shared);
        }

        public ResourceOwnershipKind GetMeshOwnership(Mesh mesh)
        {
            return _meshTracker.GetMeshOwnership(mesh);
        }

        public ResourceOwnershipKind GetMaterialOwnership(Material material)
        {
            if (material == null) return ResourceOwnershipKind.Shared;
            if (_materialOwnership.TryGetValue(material, out var kind))
            {
                return kind;
            }
            return IsPersistent(material) ? ResourceOwnershipKind.Persistent : ResourceOwnershipKind.Shared;
        }

        public ResourceOwnershipKind GetConsumerBindingKind(UnityEngine.Object consumer)
        {
            return _meshTracker.GetConsumerBindingKind(consumer);
        }

        public int GetMeshReferenceCount(Mesh mesh)
        {
            return _meshTracker.GetMeshReferenceCount(mesh);
        }

        /// <summary>
        /// Binds a consumer (e.g. MeshFilter, MeshCollider, or explicit owner token) to a tracked mesh.
        /// While any consumer remains bound, the mesh stays alive and will not be destroyed by another consumer's release.
        /// </summary>
        public void BindMeshConsumer(UnityEngine.Object consumer, Mesh mesh, bool ownsMesh, bool isBorrowedBinding = false)
        {
            ThrowIfDisposed();
            _meshTracker.BindConsumer(consumer, mesh, ownsMesh, isBorrowedBinding);
        }

        /// <summary>
        /// Unbinds a consumer from its currently tracked mesh. Destroys the mesh once iff it is Owned,
        /// non-persistent, and has zero remaining consumers.
        /// </summary>
        public void UnbindMeshConsumer(UnityEngine.Object consumer, bool destroyIfUnreferenced = true)
        {
            if (_disposed) return;
            _meshTracker.UnbindConsumer(consumer, destroyIfUnreferenced);
        }

        /// <summary>
        /// Attaches <paramref name="mesh"/> to <paramref name="meshFilter"/> (primary) and/or
        /// <paramref name="meshCollider"/> (Borrowed binding when sharing <paramref name="meshFilter"/>'s mesh).
        /// </summary>
        public void AttachMesh(MeshFilter meshFilter, MeshCollider meshCollider, Mesh mesh, bool ownsMesh)
        {
            ReplaceMesh(meshFilter, meshCollider, mesh, ownsMesh);
        }

        /// <summary>
        /// Safely replaces the mesh on <paramref name="meshFilter"/> and/or <paramref name="meshCollider"/>.
        /// Detaches old references from both components first, binds the new mesh, and destroys any replaced
        /// Owned non-persistent mesh once iff zero remaining consumers still reference it.
        /// </summary>
        public void ReplaceMesh(MeshFilter meshFilter, MeshCollider meshCollider, Mesh newMesh, bool ownsNewMesh)
        {
            ThrowIfDisposed();
            _meshTracker.ReplaceMesh(meshFilter, meshCollider, newMesh, ownsNewMesh);
        }

        /// <summary>
        /// Safely detaches and releases all tracked meshes under <paramref name="branchRoot"/>,
        /// destroying owned meshes only when unreferenced elsewhere, then destroys <paramref name="branchRoot"/>.
        /// </summary>
        public void DestroyTrackedBranch(GameObject branchRoot)
        {
            if (_disposed || branchRoot == null) return;

            _meshTracker.DetachAndReleaseBranchMeshes(branchRoot);

            _ownedGameObjects.Remove(branchRoot);
            if (ReferenceEquals(_root, branchRoot))
            {
                _root = null;
            }

            DestroySafeOnce(branchRoot);
        }

        /// <summary>
        /// Registers all meshes on an instantiated prefab hierarchy as <see cref="ResourceOwnershipKind.Shared"/>
        /// (or <see cref="ResourceOwnershipKind.Persistent"/>) so disposing the scene instance destroys the
        /// instantiated <see cref="GameObject"/> without ever destroying prefab assets.
        /// </summary>
        public void RegisterSharedHierarchyAssets(GameObject instanceRoot)
        {
            ThrowIfDisposed();
            if (instanceRoot == null) return;

            _meshTracker.RegisterSharedHierarchyMeshes(instanceRoot);

            var renderers = instanceRoot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                var mats = r.sharedMaterials;
                if (mats == null) continue;
                for (int m = 0; m < mats.Length; m++)
                {
                    if (mats[m] != null)
                    {
                        RegisterSharedMaterialIfUntracked(mats[m]);
                    }
                }
            }
        }

        /// <summary>
        /// Idempotently detaches component bindings and destroys all Owned, non-persistent Meshes,
        /// Materials, and tracked GameObjects exactly once. Never destroys Shared or Persistent resources.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 1-2. Detach component mesh references and destroy each Owned non-persistent Mesh once
            _meshTracker.DetachAllAndDestroyOwnedMeshes(_ownedGameObjects);

            // 3. Destroy each Owned non-persistent Material once
            foreach (var kv in _materialOwnership)
            {
                if (kv.Value == ResourceOwnershipKind.Owned && kv.Key != null && !IsPersistent(kv.Key))
                {
                    DestroySafeOnce(kv.Key);
                }
            }

            // 4. Destroy root & any owned standalone GameObjects once
            if (_root != null)
            {
                DestroySafeOnce(_root);
            }
            foreach (var go in _ownedGameObjects)
            {
                if (go != null && !ReferenceEquals(go, _root))
                {
                    DestroySafeOnce(go);
                }
            }

            _root = null;
            _materialOwnership.Clear();
            _ownedGameObjects.Clear();
        }

        /// <summary>
        /// Safe deduplicated hierarchy cleanup for legacy callers that do not hold an <see cref="IGeometryInstance"/>.
        /// Detaches both MeshFilter and MeshCollider references before destroying each unique non-persistent mesh once.
        /// </summary>
        public static void ClearHierarchy(GameObject root, Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            if (root == null) return;

            var uniqueMeshes = new HashSet<Mesh>();

            var meshFilters = root.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < meshFilters.Length; i++)
            {
                var mf = meshFilters[i];
                if (mf == null) continue;
                if (mf.sharedMesh != null)
                {
                    uniqueMeshes.Add(mf.sharedMesh);
                    mf.sharedMesh = null;
                }
            }

            var colliders = root.GetComponentsInChildren<MeshCollider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                var col = colliders[i];
                if (col == null) continue;
                if (col.sharedMesh != null)
                {
                    uniqueMeshes.Add(col.sharedMesh);
                    col.sharedMesh = null;
                }
            }

            foreach (var mesh in uniqueMeshes)
            {
                if (mesh != null && (isPersistentAsset == null || !isPersistentAsset(mesh)))
                {
                    DestroySafe(mesh);
                }
            }

            DestroySafe(root);
        }

        private ResourceOwnershipKind RegisterMaterialInternal(Material material, ResourceOwnershipKind requested)
        {
            if (IsPersistent(material))
            {
                requested = ResourceOwnershipKind.Persistent;
            }

            if (_materialOwnership.TryGetValue(material, out var existing))
            {
                if (existing == ResourceOwnershipKind.Owned &&
                    (requested == ResourceOwnershipKind.Shared || requested == ResourceOwnershipKind.Persistent))
                {
                    _materialOwnership[material] = requested;
                    return requested;
                }
                return existing;
            }

            _materialOwnership[material] = requested;
            return requested;
        }

        private bool IsPersistent(UnityEngine.Object obj)
        {
            return obj != null && _isPersistentAsset != null && _isPersistentAsset(obj);
        }

        private void DestroySafeOnce(UnityEngine.Object obj)
        {
            if (obj == null) return;
            int id = obj.GetInstanceID();
            if (!_destroyedInstanceIds.Add(id)) return;
            DestroySafe(obj);
        }

        public static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(GeometryResourceOwner));
            }
        }
    }

    /// <summary>
    /// Generic <see cref="IGeometryInstance"/> backed by a <see cref="GeometryResourceOwner"/>.
    /// </summary>
    public class GeometryInstance : IGeometryInstance
    {
        private readonly GeometryResourceOwner _owner;

        public GeometryInstance(GameObject root, GeometryResourceOwner owner)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            if (root != null && _owner.Root == null)
            {
                _owner.SetRoot(root);
            }
        }

        public GameObject Root => _owner.IsDisposed ? null : _owner.Root;
        public bool IsDisposed => _owner.IsDisposed;
        internal GeometryResourceOwner ResourceOwner => _owner;

        public void Dispose()
        {
            _owner.Dispose();
        }
    }
}
