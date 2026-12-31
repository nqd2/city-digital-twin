using System.Collections.Generic;
using Project.Foundation.Rendering;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace Project.Geometry.Unity
{
    public enum Ps2PedestrianRole
    {
        Idle = 0,
        WalkSidewalk = 1,
        SitTeaStall = 2,
        StandTalk = 3,
        TrafficPolice = 4
    }

    /// <summary>
    /// Lightweight runtime animated actor for rigged PS2 low-poly pedestrians, seated tea-stall patrons,
    /// and intersection traffic police. Drives Generic-rig Mixamo clips directly via Unity PlayableGraph
    /// (zero AnimatorController assets, deterministic stepping in both PlayMode and batchmode capture,
    /// and clean PlayableGraph teardown on chunk eviction).
    /// </summary>
    // Edit-mode captures need the same enable/disable and graph disposal callbacks as Play Mode.
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class Ps2PedestrianActor : MonoBehaviour
    {
        private static readonly List<Ps2PedestrianActor> ActiveActors = new List<Ps2PedestrianActor>(128);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            UseManualStepping = false;
            ActiveActors.Clear();
            _sharedPropBlock = null;
        }
        public static bool UseManualStepping { get; set; }

        [Header("Baked Mixamo Generic Clips")]
        public AnimationClip IdleClip;
        public AnimationClip WalkClip;
        public AnimationClip SitIdleClip;
        public AnimationClip TalkClip;

        private Ps2PedestrianRole _role = Ps2PedestrianRole.Idle;
        private Vector3 _walkStart;
        private Vector3 _walkEnd;
        private float _walkSpeed = 1.25f;
        private float _walkPhase;
        private float _walkTotalLen;
        private bool _configured;
        private float _clipTime;
        private float _clipLength = 1f;

        private PlayableGraph _graph;
        private AnimationClipPlayable _clipPlayable;
        private bool _graphInitialized;
        private bool _outfitApplied;
        private bool _culledByCamera;
        private Renderer[] _cachedRenderers;
        private static MaterialPropertyBlock _sharedPropBlock;
        private static readonly int ShirtColorId = Shader.PropertyToID("_ShirtColor");
        private static readonly int PantsColorId = Shader.PropertyToID("_PantsColor");
        private static readonly int FootYId = Shader.PropertyToID("_FootY");
        private static readonly int WaistYId = Shader.PropertyToID("_WaistY");
        private static readonly int NeckYId = Shader.PropertyToID("_NeckY");

        public Ps2PedestrianRole Role => _role;

        public void ConfigureRole(
            Ps2PedestrianRole role,
            Vector3 walkStart,
            Vector3 walkEnd,
            float walkSpeed = 1.25f,
            float initialPhaseSeconds = 0f)
        {
            _role = role;
            _walkStart = walkStart;
            _walkEnd = walkEnd;
            _walkSpeed = Mathf.Max(0.4f, walkSpeed);
            _walkTotalLen = Vector3.Distance(walkStart, walkEnd);
            _configured = true;
            if (isActiveAndEnabled) Register();
            _walkPhase = 0f;
            AdvanceWalk(Mathf.Abs(initialPhaseSeconds));

            RebuildGraph(initialPhaseSeconds);
            ApplyDeterministicOutfit(walkStart);
        }

        private void Start()
        {
            if (Application.IsPlaying(gameObject) && !_outfitApplied)
            {
                ApplyDeterministicOutfit(transform.position);
            }
        }

        private void ApplyDeterministicOutfit(Vector3 seedPos)
        {
            _outfitApplied = true;
            if (_role == Ps2PedestrianRole.TrafficPolice) return;

            uint seed = PedestrianOutfitPalette.ComputeSeed(seedPos, (int)_role, gameObject.name);
            PedestrianOutfitPalette.ResolveOutfit(seed, out Color shirt, out Color pants);

            float footY = transform.position.y;
            bool isSeated = _role == Ps2PedestrianRole.SitTeaStall;
            float waistY = isSeated ? 0.52f : 0.90f;
            float neckY = isSeated ? 1.08f : 1.40f;

            _sharedPropBlock ??= new MaterialPropertyBlock();
            var renderers = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                var mats = r.sharedMaterials;
                if (mats == null) continue;
                for (int m = 0; m < mats.Length; m++)
                {
                    var sharedMat = mats[m];
                    if (sharedMat == null || !sharedMat.HasProperty(ShirtColorId))
                        continue;

                    r.GetPropertyBlock(_sharedPropBlock, m);
                    _sharedPropBlock.SetColor(ShirtColorId, shirt);
                    _sharedPropBlock.SetColor(PantsColorId, pants);
                    _sharedPropBlock.SetFloat(FootYId, footY);
                    _sharedPropBlock.SetFloat(WaistYId, waistY);
                    _sharedPropBlock.SetFloat(NeckYId, neckY);
                    r.SetPropertyBlock(_sharedPropBlock, m);
                }
            }
        }

        private void OnEnable()
        {
            if (_configured || Application.IsPlaying(gameObject)) Register();
        }

        private void Register()
        {
            if (!ActiveActors.Contains(this))
                ActiveActors.Add(this);
        }

        private void OnDisable()
        {
            ActiveActors.Remove(this);
            DestroyGraph();
        }

        private void OnDestroy()
        {
            ActiveActors.Remove(this);
            DestroyGraph();
        }

        private void Update()
        {
            if (UseManualStepping || !Application.IsPlaying(gameObject)) return;
            if (_culledByCamera)
            {
                // Advance cheap walk position phase without running PlayableGraph skinning
                if (_role == Ps2PedestrianRole.WalkSidewalk && _walkTotalLen > 0.5f)
                {
                    float cycle = 2f * _walkTotalLen;
                    _walkPhase = Mathf.Repeat(_walkPhase + _walkSpeed * Time.deltaTime, cycle);
                }
                return;
            }
            StepDeterministic(Time.deltaTime);
        }

        /// <summary>
        /// Frustum + spherical distance culling for all active rigged pedestrians.
        /// Disables both PlayableGraph animation evaluation and renderers outside FOV or maxDistance.
        /// </summary>
        public static void UpdateAllCulling(CameraCullingContext ctx, float maxDistance = 105f)
        {
            int total = 0;
            int active = 0;
            float maxDistSq = maxDistance * maxDistance;
            bool hasCtx = ctx != null && ctx.IsValid;

            for (int i = ActiveActors.Count - 1; i >= 0; i--)
            {
                var actor = ActiveActors[i];
                if (actor == null)
                {
                    ActiveActors.RemoveAt(i);
                    continue;
                }

                total++;
                bool visible = true;
                if (hasCtx && !UseManualStepping)
                {
                    Vector3 p = actor.GetCurrentLogicalPosition();
                    Vector3 delta = p - ctx.CameraPosition;
                    if (delta.sqrMagnitude > maxDistSq || !ctx.TestSphereInCameraFrustum(p + Vector3.up * 0.9f, 1.8f))
                    {
                        visible = false;
                    }
                }

                actor.ApplyCameraVisibility(visible);
                if (visible) active++;
            }

            if (ctx != null)
            {
                ctx.Telemetry.PedestriansActive = active;
                ctx.Telemetry.PedestriansTotal = total;
            }
        }

        private Vector3 GetCurrentLogicalPosition()
        {
            if (_role != Ps2PedestrianRole.WalkSidewalk || _walkTotalLen <= 0.5f)
                return transform.position;
            float distance = _walkPhase < _walkTotalLen ? _walkPhase : (2f * _walkTotalLen) - _walkPhase;
            return Vector3.Lerp(_walkStart, _walkEnd, distance / _walkTotalLen);
        }

        private void ApplyCameraVisibility(bool visible)
        {
            bool culled = !visible;
            if (_culledByCamera == culled && _cachedRenderers != null) return;
            _culledByCamera = culled;

            if (_cachedRenderers == null)
            {
                _cachedRenderers = GetComponentsInChildren<Renderer>(true);
            }
            for (int i = 0; i < _cachedRenderers.Length; i++)
            {
                if (_cachedRenderers[i] != null)
                {
                    _cachedRenderers[i].enabled = visible;
                }
            }

            if (visible && _role == Ps2PedestrianRole.WalkSidewalk && _walkTotalLen > 0.5f)
            {
                // Sync transform immediately to accumulated walk phase on re-entry into FOV
                AdvanceWalk(0f);
            }
        }

        public static void StepAllDeterministic(float dt)
        {
            for (int i = ActiveActors.Count - 1; i >= 0; i--)
            {
                var actor = ActiveActors[i];
                if (actor == null)
                {
                    ActiveActors.RemoveAt(i);
                    continue;
                }
                actor.StepDeterministic(dt);
            }
        }

        public void StepDeterministic(float dt)
        {
            if (dt < 0f) return;

            AdvanceWalk(dt);

            if (!_graphInitialized)
            {
                RebuildGraph(0f);
            }
            if (_graphInitialized && _graph.IsValid())
            {
                _clipTime += dt;
                if (_clipLength > 0.05f)
                {
                    _clipTime %= _clipLength;
                }
                _clipPlayable.SetTime(_clipTime);
                _graph.Evaluate(0f);
            }
        }

        private void AdvanceWalk(float seconds)
        {
            if (_role != Ps2PedestrianRole.WalkSidewalk || _walkTotalLen <= 0.5f) return;

            // Retain the distance beyond each turn, even when one step spans multiple legs.
            float cycle = 2f * _walkTotalLen;
            _walkPhase = Mathf.Repeat(_walkPhase + _walkSpeed * seconds, cycle);
            bool outbound = _walkPhase < _walkTotalLen;
            float distance = outbound ? _walkPhase : cycle - _walkPhase;
            Vector3 pos = Vector3.Lerp(_walkStart, _walkEnd, distance / _walkTotalLen);
            Vector3 dir = outbound ? _walkEnd - _walkStart : _walkStart - _walkEnd;
            dir.y = 0f;
            if (dir.sqrMagnitude > 1e-5f)
            {
                transform.SetPositionAndRotation(pos, Quaternion.LookRotation(dir.normalized, Vector3.up));
            }
            else
            {
                transform.position = pos;
            }
        }

        private AnimationClip SelectClipForRole()
        {
            switch (_role)
            {
                case Ps2PedestrianRole.WalkSidewalk:
                    return WalkClip != null ? WalkClip : IdleClip;
                case Ps2PedestrianRole.SitTeaStall:
                    return SitIdleClip != null ? SitIdleClip : IdleClip;
                case Ps2PedestrianRole.StandTalk:
                case Ps2PedestrianRole.TrafficPolice:
                    return TalkClip != null ? TalkClip : IdleClip;
                default:
                    return IdleClip != null ? IdleClip : WalkClip;
            }
        }

        private void RebuildGraph(float phaseSeconds)
        {
            DestroyGraph();
            AnimationClip clip = SelectClipForRole();
            if (clip == null) return;

            var animator = GetComponent<Animator>() ?? GetComponentInChildren<Animator>(true);
            if (animator == null)
            {
                animator = gameObject.AddComponent<Animator>();
            }
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.applyRootMotion = false;

            _graph = PlayableGraph.Create($"PS2_{name}");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var output = AnimationPlayableOutput.Create(_graph, "Anim", animator);
            _clipPlayable = AnimationClipPlayable.Create(_graph, clip);
            _clipPlayable.SetApplyFootIK(false);
            _clipPlayable.SetApplyPlayableIK(false);
            output.SetSourcePlayable(_clipPlayable);

            _clipLength = Mathf.Max(0.1f, clip.length);
            _clipTime = Mathf.Repeat(Mathf.Abs(phaseSeconds), _clipLength);
            _clipPlayable.SetTime(_clipTime);
            _graph.Play();
            _graph.Evaluate(0f);
            _graphInitialized = true;
        }

        private void DestroyGraph()
        {
            if (_graphInitialized && _graph.IsValid())
            {
                _graph.Destroy();
            }
            _graphInitialized = false;
        }
    }
}
