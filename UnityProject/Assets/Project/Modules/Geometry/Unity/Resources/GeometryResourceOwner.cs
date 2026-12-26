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
        private sealed class MeshEntry
        {
            public ResourceOwnershipKind Ownership;
            public readonly HashSet<UnityEngine.Object> Consumers = new HashSet<UnityEngine.Object>();
            public readonly HashSet<UnityEngine.Object> BorrowedConsumers = new HashSet<UnityEngine.Object>();
        }

        private readonly Func<UnityEngine.Object, bool> _isPersistentAsset;
        private readonly Dictionary<Mesh, MeshEntry> _meshEntries = new Dictionary<Mesh, MeshEntry>();
        private readonly Dictionary<UnityEngine.Object, Mesh> _consumerToMesh = new Dictionary<UnityEngine.Object, Mesh>();
        private readonly Dictionary<Material, ResourceOwnershipKind> _materialOwnership = new Dictionary<Material, ResourceOwnershipKind>();
        private readonly HashSet<GameObject> _ownedGameObjects = new HashSet<GameObject>();
        private readonly HashSet<int> _destroyedInstanceIds = new HashSet<int>();

        private GameObject _root;
        private bool _disposed;

        public GeometryResourceOwner(Func<UnityEngine.Object, bool> isPersistentAsset = null)
        {
            _isPersistentAsset = isPersistentAsset;
        }

        public GameObject Root => _root;
        public bool IsDisposed => _disposed;
        public int DestroyedObjectCount => _destroyedInstanceIds.Count;

        public int OwnedMeshCount
        {
            get
            {
                int count = 0;
                foreach (var kv in _meshEntries)
                {
                    if (kv.Value.Ownership == ResourceOwnershipKind.Owned) count++;
                }
                return count;
            }
        }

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
            return RegisterMeshInternal(mesh, ResourceOwnershipKind.Owned);
        }

        public ResourceOwnershipKind RegisterSharedMesh(Mesh mesh)
        {
            ThrowIfDisposed();
            if (mesh == null) return ResourceOwnershipKind.Shared;
            return RegisterMeshInternal(mesh, ResourceOwnershipKind.Shared);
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
            if (mesh == null) return ResourceOwnershipKind.Shared;
            if (_meshEntries.TryGetValue(mesh, out var entry))
            {
                return entry.Ownership;
            }
            return IsPersistent(mesh) ? ResourceOwnershipKind.Persistent : ResourceOwnershipKind.Shared;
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
            if (consumer == null || !_consumerToMesh.TryGetValue(consumer, out var mesh))
            {
                return ResourceOwnershipKind.Shared;
            }
            if (_meshEntries.TryGetValue(mesh, out var entry))
            {
                if (entry.BorrowedConsumers.Contains(consumer))
                {
                    return ResourceOwnershipKind.Borrowed;
                }
                return entry.Ownership;
            }
            return ResourceOwnershipKind.Shared;
        }

        public int GetMeshReferenceCount(Mesh mesh)
        {
            if (mesh == null || !_meshEntries.TryGetValue(mesh, out var entry))
            {
                return 0;
            }
            return entry.Consumers.Count;
        }

        /// <summary>
        /// Binds a consumer (e.g. MeshFilter, MeshCollider, or explicit owner token) to a tracked mesh.
        /// While any consumer remains bound, the mesh stays alive and will not be destroyed by another consumer's release.
        /// </summary>
        public void BindMeshConsumer(UnityEngine.Object consumer, Mesh mesh, bool ownsMesh, bool isBorrowedBinding = false)
        {
            ThrowIfDisposed();
            if (consumer == null) return;

            if (_consumerToMesh.TryGetValue(consumer, out var previous) && !ReferenceEquals(previous, mesh))
            {
                DetachConsumerFromMesh(consumer, previous, destroyIfUnreferenced: true);
            }

            if (mesh == null)
            {
                _consumerToMesh.Remove(consumer);
                return;
            }

            var requested = ownsMesh ? ResourceOwnershipKind.Owned : ResourceOwnershipKind.Shared;
            RegisterMeshInternal(mesh, requested);

            var entry = _meshEntries[mesh];
            entry.Consumers.Add(consumer);
            if (isBorrowedBinding)
            {
                entry.BorrowedConsumers.Add(consumer);
            }
            else
            {
                entry.BorrowedConsumers.Remove(consumer);
            }

            _consumerToMesh[consumer] = mesh;
        }

        /// <summary>
        /// Unbinds a consumer from its currently tracked mesh. Destroys the mesh once iff it is Owned,
        /// non-persistent, and has zero remaining consumers.
        /// </summary>
        public void UnbindMeshConsumer(UnityEngine.Object consumer, bool destroyIfUnreferenced = true)
        {
            if (_disposed || consumer == null) return;
            if (_consumerToMesh.TryGetValue(consumer, out var mesh))
            {
                _consumerToMesh.Remove(consumer);
                DetachConsumerFromMesh(consumer, mesh, destroyIfUnreferenced);
            }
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

            Mesh oldFilterMesh = meshFilter != null ? meshFilter.sharedMesh : null;
            Mesh oldColliderMesh = meshCollider != null ? meshCollider.sharedMesh : null;

            if (meshFilter != null && _consumerToMesh.TryGetValue(meshFilter, out var trackedFilterMesh))
            {
                if (oldFilterMesh == null) oldFilterMesh = trackedFilterMesh;
                _consumerToMesh.Remove(meshFilter);
                RemoveConsumerOnly(meshFilter, trackedFilterMesh);
            }

            if (meshCollider != null && _consumerToMesh.TryGetValue(meshCollider, out var trackedColliderMesh))
            {
                if (oldColliderMesh == null) oldColliderMesh = trackedColliderMesh;
                _consumerToMesh.Remove(meshCollider);
                RemoveConsumerOnly(meshCollider, trackedColliderMesh);
            }

            if (meshFilter != null)
            {
                meshFilter.sharedMesh = newMesh;
            }
            if (meshCollider != null)
            {
                meshCollider.sharedMesh = newMesh;
            }

            if (newMesh != null)
            {
                var requested = ownsNewMesh ? ResourceOwnershipKind.Owned : ResourceOwnershipKind.Shared;
                RegisterMeshInternal(newMesh, requested);
                var entry = _meshEntries[newMesh];

                if (meshFilter != null)
                {
                    entry.Consumers.Add(meshFilter);
                    entry.BorrowedConsumers.Remove(meshFilter);
                    _consumerToMesh[meshFilter] = newMesh;
                }

                if (meshCollider != null)
                {
                    entry.Consumers.Add(meshCollider);
                    if (meshFilter != null)
                    {
                        entry.BorrowedConsumers.Add(meshCollider);
                    }
                    else
                    {
                        entry.BorrowedConsumers.Remove(meshCollider);
                    }
                    _consumerToMesh[meshCollider] = newMesh;
                }
            }

            if (oldFilterMesh != null && !ReferenceEquals(oldFilterMesh, newMesh))
            {
                TryDestroyUnreferencedOwnedMesh(oldFilterMesh);
            }
            if (oldColliderMesh != null &&
                !ReferenceEquals(oldColliderMesh, newMesh) &&
                !ReferenceEquals(oldColliderMesh, oldFilterMesh))
            {
                TryDestroyUnreferencedOwnedMesh(oldColliderMesh);
            }
        }

        /// <summary>
        /// Safely detaches and releases all tracked meshes under <paramref name="branchRoot"/>,
        /// destroying owned meshes only when unreferenced elsewhere, then destroys <paramref name="branchRoot"/>.
        /// </summary>
        public void DestroyTrackedBranch(GameObject branchRoot)
        {
            if (_disposed || branchRoot == null) return;

            var detachedMeshes = new HashSet<Mesh>();

            var filters = branchRoot.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                var mf = filters[i];
                if (mf == null) continue;
                Mesh m = mf.sharedMesh;
                if (_consumerToMesh.TryGetValue(mf, out var tracked))
                {
                    if (m == null) m = tracked;
                    _consumerToMesh.Remove(mf);
                    RemoveConsumerOnly(mf, tracked);
                }
                if (m != null)
                {
                    detachedMeshes.Add(m);
                    RemoveConsumerOnly(mf, m);
                }
                mf.sharedMesh = null;
            }

            var colliders = branchRoot.GetComponentsInChildren<MeshCollider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                var mc = colliders[i];
                if (mc == null) continue;
                Mesh m = mc.sharedMesh;
                if (_consumerToMesh.TryGetValue(mc, out var tracked))
                {
                    if (m == null) m = tracked;
                    _consumerToMesh.Remove(mc);
                    RemoveConsumerOnly(mc, tracked);
                }
                if (m != null)
                {
                    detachedMeshes.Add(m);
                    RemoveConsumerOnly(mc, m);
                }
                mc.sharedMesh = null;
            }

            foreach (var mesh in detachedMeshes)
            {
                TryDestroyUnreferencedOwnedMesh(mesh);
            }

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

            var filters = instanceRoot.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                var mf = filters[i];
                if (mf != null && mf.sharedMesh != null)
                {
                    RegisterSharedMesh(mf.sharedMesh);
                }
            }

            var colliders = instanceRoot.GetComponentsInChildren<MeshCollider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                var mc = colliders[i];
                if (mc != null && mc.sharedMesh != null)
                {
                    RegisterSharedMesh(mc.sharedMesh);
                }
            }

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

            // 1. Detach component mesh references first (prevents dangling refs under PlayMode deferred Destroy)
            foreach (var consumer in _consumerToMesh.Keys)
            {
                if (consumer is MeshFilter mf && mf != null)
                {
                    mf.sharedMesh = null;
                }
                else if (consumer is MeshCollider mc && mc != null)
                {
                    mc.sharedMesh = null;
                }
            }

            foreach (var go in _ownedGameObjects)
            {
                if (go == null) continue;
                var filters = go.GetComponentsInChildren<MeshFilter>(true);
                for (int i = 0; i < filters.Length; i++)
                {
                    if (filters[i] != null && filters[i].sharedMesh != null && IsOwnedMesh(filters[i].sharedMesh))
                    {
                        filters[i].sharedMesh = null;
                    }
                }
                var colliders = go.GetComponentsInChildren<MeshCollider>(true);
                for (int i = 0; i < colliders.Length; i++)
                {
                    if (colliders[i] != null && colliders[i].sharedMesh != null && IsOwnedMesh(colliders[i].sharedMesh))
                    {
                        colliders[i].sharedMesh = null;
                    }
                }
            }

            // 2. Destroy each Owned non-persistent Mesh once
            foreach (var kv in _meshEntries)
            {
                if (kv.Value.Ownership == ResourceOwnershipKind.Owned && kv.Key != null && !IsPersistent(kv.Key))
                {
                    DestroySafeOnce(kv.Key);
                }
            }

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
            _meshEntries.Clear();
            _consumerToMesh.Clear();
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

        private ResourceOwnershipKind RegisterMeshInternal(Mesh mesh, ResourceOwnershipKind requested)
        {
            if (IsPersistent(mesh))
            {
                requested = ResourceOwnershipKind.Persistent;
            }

            if (_meshEntries.TryGetValue(mesh, out var existing))
            {
                // Never downgrade Shared or Persistent to Owned; allow upgrading Owned -> Shared/Persistent
                if (existing.Ownership == ResourceOwnershipKind.Owned &&
                    (requested == ResourceOwnershipKind.Shared || requested == ResourceOwnershipKind.Persistent))
                {
                    existing.Ownership = requested;
                }
                return existing.Ownership;
            }

            _meshEntries[mesh] = new MeshEntry { Ownership = requested };
            return requested;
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

        private bool IsOwnedMesh(Mesh mesh)
        {
            return mesh != null &&
                   _meshEntries.TryGetValue(mesh, out var entry) &&
                   entry.Ownership == ResourceOwnershipKind.Owned &&
                   !IsPersistent(mesh);
        }

        private bool IsPersistent(UnityEngine.Object obj)
        {
            return obj != null && _isPersistentAsset != null && _isPersistentAsset(obj);
        }

        private void RemoveConsumerOnly(UnityEngine.Object consumer, Mesh mesh)
        {
            if (mesh != null && _meshEntries.TryGetValue(mesh, out var entry))
            {
                entry.Consumers.Remove(consumer);
                entry.BorrowedConsumers.Remove(consumer);
            }
        }

        private void DetachConsumerFromMesh(UnityEngine.Object consumer, Mesh mesh, bool destroyIfUnreferenced)
        {
            if (mesh == null) return;
            RemoveConsumerOnly(consumer, mesh);
            if (destroyIfUnreferenced)
            {
                TryDestroyUnreferencedOwnedMesh(mesh);
            }
        }

        private void TryDestroyUnreferencedOwnedMesh(Mesh mesh)
        {
            if (mesh == null || !_meshEntries.TryGetValue(mesh, out var entry)) return;
            if (entry.Ownership != ResourceOwnershipKind.Owned || IsPersistent(mesh)) return;

            // Prune any already-destroyed Unity consumer objects before checking active consumer count
            entry.Consumers.RemoveWhere(c => c == null);
            entry.BorrowedConsumers.RemoveWhere(c => c == null);

            if (entry.Consumers.Count > 0) return;

            _meshEntries.Remove(mesh);
            DestroySafeOnce(mesh);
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
