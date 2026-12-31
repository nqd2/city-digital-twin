using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Geometry.Unity.Resources
{
    /// <summary>
    /// Tracks mesh ownership, consumer ref-counting, borrowed bindings, replacement, and
    /// branch-level mesh detachment for <see cref="GeometryResourceOwner"/>.
    /// </summary>
    internal sealed class MeshConsumerTracker
    {
        private sealed class MeshEntry
        {
            public ResourceOwnershipKind Ownership;
            public readonly HashSet<UnityEngine.Object> Consumers = new HashSet<UnityEngine.Object>();
            public readonly HashSet<UnityEngine.Object> BorrowedConsumers = new HashSet<UnityEngine.Object>();
        }

        private readonly Func<UnityEngine.Object, bool> _isPersistent;
        private readonly Action<UnityEngine.Object> _destroySafeOnce;
        private readonly Dictionary<Mesh, MeshEntry> _meshEntries = new Dictionary<Mesh, MeshEntry>();
        private readonly Dictionary<UnityEngine.Object, Mesh> _consumerToMesh = new Dictionary<UnityEngine.Object, Mesh>();

        public MeshConsumerTracker(
            Func<UnityEngine.Object, bool> isPersistent,
            Action<UnityEngine.Object> destroySafeOnce)
        {
            _isPersistent = isPersistent ?? throw new ArgumentNullException(nameof(isPersistent));
            _destroySafeOnce = destroySafeOnce ?? throw new ArgumentNullException(nameof(destroySafeOnce));
        }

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

        public ResourceOwnershipKind RegisterMesh(Mesh mesh, ResourceOwnershipKind requested)
        {
            if (_isPersistent(mesh))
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

        public ResourceOwnershipKind GetMeshOwnership(Mesh mesh)
        {
            if (mesh == null) return ResourceOwnershipKind.Shared;
            if (_meshEntries.TryGetValue(mesh, out var entry))
            {
                return entry.Ownership;
            }
            return _isPersistent(mesh) ? ResourceOwnershipKind.Persistent : ResourceOwnershipKind.Shared;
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

        public bool IsOwnedMesh(Mesh mesh)
        {
            return mesh != null &&
                   _meshEntries.TryGetValue(mesh, out var entry) &&
                   entry.Ownership == ResourceOwnershipKind.Owned &&
                   !_isPersistent(mesh);
        }

        public void BindConsumer(UnityEngine.Object consumer, Mesh mesh, bool ownsMesh, bool isBorrowedBinding)
        {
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
            RegisterMesh(mesh, requested);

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

        public void UnbindConsumer(UnityEngine.Object consumer, bool destroyIfUnreferenced)
        {
            if (consumer == null) return;
            if (_consumerToMesh.TryGetValue(consumer, out var mesh))
            {
                _consumerToMesh.Remove(consumer);
                DetachConsumerFromMesh(consumer, mesh, destroyIfUnreferenced);
            }
        }

        public void ReplaceMesh(MeshFilter meshFilter, MeshCollider meshCollider, Mesh newMesh, bool ownsNewMesh)
        {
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
                RegisterMesh(newMesh, requested);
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

        public void DetachAndReleaseBranchMeshes(GameObject branchRoot)
        {
            if (branchRoot == null) return;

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
        }

        public void RegisterSharedHierarchyMeshes(GameObject instanceRoot)
        {
            if (instanceRoot == null) return;

            var filters = instanceRoot.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                var mf = filters[i];
                if (mf != null && mf.sharedMesh != null)
                {
                    RegisterMesh(mf.sharedMesh, ResourceOwnershipKind.Shared);
                }
            }

            var colliders = instanceRoot.GetComponentsInChildren<MeshCollider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                var mc = colliders[i];
                if (mc != null && mc.sharedMesh != null)
                {
                    RegisterMesh(mc.sharedMesh, ResourceOwnershipKind.Shared);
                }
            }
        }

        public void DetachAllAndDestroyOwnedMeshes(HashSet<GameObject> ownedGameObjects)
        {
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

            foreach (var go in ownedGameObjects)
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
                if (kv.Value.Ownership == ResourceOwnershipKind.Owned && kv.Key != null && !_isPersistent(kv.Key))
                {
                    _destroySafeOnce(kv.Key);
                }
            }

            _meshEntries.Clear();
            _consumerToMesh.Clear();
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
            if (entry.Ownership != ResourceOwnershipKind.Owned || _isPersistent(mesh)) return;

            // Prune any already-destroyed Unity consumer objects before checking active consumer count
            entry.Consumers.RemoveWhere(c => c == null);
            entry.BorrowedConsumers.RemoveWhere(c => c == null);

            if (entry.Consumers.Count > 0) return;

            _meshEntries.Remove(mesh);
            _destroySafeOnce(mesh);
        }
    }
}
