using System;
using Project.Geometry.Core.Environment;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Frame-budgeted runtime uploader for chunk-owned Vietnamese street dressing
    /// (urban trees, streetlamp/utility poles, overhead catenary powerlines, and sidewalk clutter).
    /// Disposing before Finish() cleanly destroys any partially created objects.
    /// </summary>
    public sealed class StreetDressingBuildCursor : IDisposable
    {
        private readonly StreetDressingPlan _plan;
        private readonly IStreetDressingProvider _provider;
        private readonly GameObject _root;
        private readonly GeometryResourceOwner _owner;
        private readonly bool _generateColliders;

        private int _index;
        private int _pedIndex;
        private bool _powerlinesUploaded;
        private bool _finished;
        private bool _disposed;

        public bool IsComplete =>
            _powerlinesUploaded &&
            (_plan == null || (_index >= _plan.Items.Count && _pedIndex >= _plan.Pedestrians.Count));

        public StreetDressingBuildCursor(
            StreetDressingPlan plan,
            IStreetDressingProvider provider,
            Transform parent,
            Func<UnityEngine.Object, bool> isPersistentAsset = null,
            bool generateColliders = false)
        {
            _plan = plan;
            _provider = provider;
            _generateColliders = generateColliders;
            _owner = new GeometryResourceOwner(isPersistentAsset);
            _root = new GameObject("StreetDressing");
            if (parent != null) _root.transform.SetParent(parent, false);
            _owner.SetRoot(_root);
        }

        public bool Step(int maxPropsPerStep = 6)
        {
            if (_disposed || _finished) return true;

            if (!_powerlinesUploaded)
            {
                _powerlinesUploaded = true;
                if (_plan?.Powerlines != null && !_plan.Powerlines.IsEmpty)
                {
                    Material wireMat = _provider?.GetPowerlineMaterial();
                    if (wireMat == null)
                    {
                        var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                        wireMat = new Material(shader) { name = "Fallback_Powerline", color = new Color(0.08f, 0.08f, 0.09f, 1f) };
                        _owner.RegisterOwnedMaterial(wireMat);
                    }
                    else
                    {
                        _owner.RegisterSharedMaterialIfUntracked(wireMat);
                    }
                    UnityMeshFactory.CreateMeshObject(
                        "Powerlines", _root.transform, _plan.Powerlines, wireMat,
                        addCollider: false, castShadows: false, receiveShadows: false, owner: _owner);
                }
                if (_plan == null || _plan.Items.Count == 0) return true;
                return false;
            }

            if (_plan == null || _provider == null) return true;

            int budget = Math.Max(1, maxPropsPerStep);
            int spawned = 0;

            for (; _index < _plan.Items.Count && spawned < budget; _index++, spawned++)
            {
                var item = _plan.Items[_index];
                GameObject prefab = ResolvePrefab(item.Kind, item.VariantIndex);
                if (prefab == null) continue;

                GameObject inst = UnityEngine.Object.Instantiate(prefab, _root.transform);
                inst.name = $"{item.Kind}_{_index:D2}";
                Vector3 fwd = item.Forward.sqrMagnitude > 1e-4f ? item.Forward.normalized : Vector3.forward;
                inst.transform.SetPositionAndRotation(item.Position, Quaternion.LookRotation(fwd, Vector3.up));
                if (Mathf.Abs(item.Scale - 1.0f) > 0.005f)
                {
                    inst.transform.localScale = Vector3.one * item.Scale;
                }
                if (item.Kind != StreetDressingKind.Tree &&
                    item.Kind != StreetDressingKind.ArterialPole &&
                    item.Kind != StreetDressingKind.AlleyPole &&
                    item.Kind != StreetDressingKind.UmbrellaStall)
                {
                    foreach (Renderer r in inst.GetComponentsInChildren<Renderer>(true))
                    {
                        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    }
                }
                if (_generateColliders)
                {
                    AttachPropCollider(inst, item.Kind);
                }
                _owner.TrackOwnedGameObject(inst);
            }

            // Spawn rigged PS2 pedestrians, tea-stall sitters, and junction traffic police
            for (; _pedIndex < _plan.Pedestrians.Count && spawned < budget; _pedIndex++, spawned++)
            {
                var ped = _plan.Pedestrians[_pedIndex];
                GameObject charPrefab = ResolveCharacterPrefab(ped.Role, ped.CharacterIndex);
                if (charPrefab == null) continue;

                GameObject inst = UnityEngine.Object.Instantiate(charPrefab, _root.transform);
                inst.name = $"PS2_{ped.Role}_{_pedIndex:D2}";
                Vector3 fwd = ped.Forward.sqrMagnitude > 1e-4f ? ped.Forward.normalized : Vector3.forward;
                inst.transform.SetPositionAndRotation(ped.Position, Quaternion.LookRotation(fwd, Vector3.up));

                var actor = inst.GetComponent<Ps2PedestrianActor>();
                if (actor != null)
                {
                    actor.ConfigureRole(
                        (Ps2PedestrianRole)ped.Role,
                        ped.Position,
                        ped.WalkEnd,
                        ped.WalkSpeed,
                        ped.InitialPhaseSeconds);
                }
                if (_generateColliders && inst.GetComponent<Collider>() == null)
                {
                    var cap = inst.AddComponent<CapsuleCollider>();
                    cap.center = new Vector3(0f, 0.84f, 0f);
                    cap.radius = 0.26f;
                    cap.height = 1.68f;
                }
                _owner.TrackOwnedGameObject(inst);
            }

            return _index >= _plan.Items.Count && _pedIndex >= _plan.Pedestrians.Count;
        }

        public IEnvironmentGeometryInstance Finish()
        {
            if (_finished) return null;
            _finished = true;
            var refs = new EnvironmentSceneReferences { Root = _root };
            return new EnvironmentGeometryInstance(_root, refs, _owner);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_finished)
            {
                _owner?.Dispose();
            }
        }

        private GameObject ResolveCharacterPrefab(PedestrianPlacementRole role, int charIndex)
        {
            if (role == PedestrianPlacementRole.TrafficPolice)
            {
                return _provider.GetTrafficPolicePrefab();
            }
            var chars = _provider.GetCharacterPrefabs();
            if (chars == null || chars.Count == 0) return null;
            int idx = ((charIndex % chars.Count) + chars.Count) % chars.Count;
            return chars[idx];
        }

        private static void AttachPropCollider(GameObject go, StreetDressingKind kind)
        {
            if (go == null || go.GetComponent<Collider>() != null) return;
            switch (kind)
            {
                case StreetDressingKind.Tree:
                {
                    // Trunk-only capsule so characters collide with trunks while walking beneath leaf canopies
                    var cap = go.AddComponent<CapsuleCollider>();
                    cap.center = new Vector3(0f, 1.40f, 0f);
                    cap.radius = 0.24f;
                    cap.height = 2.80f;
                    break;
                }
                case StreetDressingKind.ArterialPole:
                case StreetDressingKind.AlleyPole:
                case StreetDressingKind.TrafficSign:
                {
                    var cap = go.AddComponent<CapsuleCollider>();
                    cap.center = new Vector3(0f, 1.50f, 0f);
                    cap.radius = 0.12f;
                    cap.height = 3.00f;
                    break;
                }
                case StreetDressingKind.PlanterBox:
                {
                    var box = go.AddComponent<BoxCollider>();
                    box.center = new Vector3(0f, 0.36f, 0f);
                    box.size = new Vector3(1.10f, 0.72f, 1.10f);
                    break;
                }
                case StreetDressingKind.ScooterA:
                case StreetDressingKind.ScooterB:
                {
                    var box = go.AddComponent<BoxCollider>();
                    box.center = new Vector3(0f, 0.52f, 0f);
                    box.size = new Vector3(0.68f, 1.04f, 1.72f);
                    break;
                }
                case StreetDressingKind.UmbrellaStall:
                {
                    var cap = go.AddComponent<CapsuleCollider>();
                    cap.center = new Vector3(0f, 1.05f, 0f);
                    cap.radius = 0.22f;
                    cap.height = 2.10f;
                    break;
                }
                case StreetDressingKind.PlasticStools:
                {
                    var box = go.AddComponent<BoxCollider>();
                    box.center = new Vector3(0f, 0.30f, 0f);
                    box.size = new Vector3(0.95f, 0.60f, 0.95f);
                    break;
                }
                case StreetDressingKind.TrashBin:
                {
                    var box = go.AddComponent<BoxCollider>();
                    box.center = new Vector3(0f, 0.45f, 0f);
                    box.size = new Vector3(0.50f, 0.90f, 0.50f);
                    break;
                }
            }
        }

        private GameObject ResolvePrefab(StreetDressingKind kind, int variantIndex)
        {
            switch (kind)
            {
                case StreetDressingKind.Tree:
                {
                    var trees = _provider.GetTreePrefabs();
                    if (trees == null || trees.Count == 0) return null;
                    int idx = ((variantIndex % trees.Count) + trees.Count) % trees.Count;
                    return trees[idx];
                }
                case StreetDressingKind.ArterialPole:
                    return _provider.GetArterialPolePrefab();
                case StreetDressingKind.AlleyPole:
                    return _provider.GetAlleyPolePrefab() ?? _provider.GetArterialPolePrefab();
                case StreetDressingKind.PlanterBox:
                    return _provider.GetPlanterBoxPrefab();
                case StreetDressingKind.ScooterA:
                    return _provider.GetScooterPrefab(0);
                case StreetDressingKind.ScooterB:
                    return _provider.GetScooterPrefab(1);
                default:
                {
                    var clutter = _provider.GetSidewalkClutterPrefabs();
                    if (clutter == null || clutter.Count == 0) return null;
                    int offset = kind switch
                    {
                        StreetDressingKind.UmbrellaStall => 0,
                        StreetDressingKind.PlasticStools => 1,
                        StreetDressingKind.TrashBin => 2,
                        StreetDressingKind.TrafficSign => 3,
                        _ => variantIndex
                    };
                    return clutter[((offset % clutter.Count) + clutter.Count) % clutter.Count];
                }
            }
        }
    }
}
