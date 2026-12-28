using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace Project.Visualization.Player
{
    public enum ThirdPersonAnimState
    {
        Idle = 0,
        Walk = 1,
        Run = 2,
        Jump = 3,
        HitStumble = 4
    }

    /// <summary>
    /// PlayableGraph-driven 5-clip locomotion mixer (Idle, Walk, Run, Jump, HitStumble)
    /// for a rigged Generic humanoid protagonist. Supports both PlayMode Update() and
    /// frame-exact deterministic manual stepping for batchmode video capture.
    /// </summary>
    // Manual editor captures also need OnDisable to release their PlayableGraph.
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class ThirdPersonLocomotionAnimator : MonoBehaviour
    {
        [Header("Baked Generic Clips")]
        public AnimationClip IdleClip;
        public AnimationClip WalkClip;
        public AnimationClip RunClip;
        public AnimationClip JumpClip;
        public AnimationClip HitStumbleClip;

        [Header("Blend Thresholds")]
        public float WalkReferenceSpeedMps = 1.65f;
        public float RunReferenceSpeedMps = 4.00f;
        public float BlendSharpness = 10f;

        public bool UseManualStepping { get; set; }
        public ThirdPersonAnimState ActiveState { get; private set; } = ThirdPersonAnimState.Idle;

        private PlayableGraph _graph;
        private AnimationPlayableOutput _output;
        private AnimationMixerPlayable _mixer;
        private Animator _boundAnimator;
        private readonly AnimationClipPlayable[] _clips = new AnimationClipPlayable[5];
        private readonly float[] _weights = new float[5];
        private readonly float[] _times = new float[5];
        private readonly float[] _lengths = new float[5];
        private bool _initialized;
        private int _activeDirectIdx = -1;
        private float _stumbleRemaining;
        private float _jumpElapsed;
        private bool _wasAirborne;

        private void OnEnable()
        {
            if (Application.IsPlaying(gameObject)) EnsureGraph();
        }

        private void OnDisable()
        {
            DestroyGraph();
        }

        private void OnDestroy()
        {
            DestroyGraph();
        }

        public void TriggerHitStumble(float durationSeconds = 0.70f)
        {
            _stumbleRemaining = Mathf.Max(_stumbleRemaining, durationSeconds);
            _times[4] = 0f;
            if (_initialized && _clips[4].IsValid())
            {
                _clips[4].SetTime(0.0);
            }
        }

        public void StepDeterministic(float dt, float horizontalSpeedMps, bool isGrounded, bool isJumping)
        {
            if (dt < 0f) return;
            EnsureGraph();
            if (!_initialized || !_graph.IsValid()) return;

            if (_stumbleRemaining > 0f)
            {
                _stumbleRemaining = Mathf.Max(0f, _stumbleRemaining - dt);
            }

            bool airborne = !isGrounded || isJumping;
            if (airborne && !_wasAirborne)
            {
                _jumpElapsed = 0f;
                _times[3] = 0f;
                if (_clips[3].IsValid()) _clips[3].SetTime(0.0);
            }
            _wasAirborne = airborne;
            if (airborne) _jumpElapsed += dt;

            // Compute target blend weights across [0:Idle, 1:Walk, 2:Run, 3:Jump, 4:HitStumble]
            float wIdle = 0f, wWalk = 0f, wRun = 0f, wJump = 0f, wStumble = 0f;
            if (_stumbleRemaining > 0.01f && HitStumbleClip != null)
            {
                wStumble = 1f;
                ActiveState = ThirdPersonAnimState.HitStumble;
            }
            else if (airborne && JumpClip != null)
            {
                wJump = 1f;
                ActiveState = ThirdPersonAnimState.Jump;
            }
            else if (horizontalSpeedMps < 0.15f)
            {
                wIdle = 1f;
                ActiveState = ThirdPersonAnimState.Idle;
            }
            else if (horizontalSpeedMps < 2.25f)
            {
                float walkFactor = Mathf.InverseLerp(0.10f, 0.90f, horizontalSpeedMps);
                wWalk = walkFactor;
                wIdle = 1f - walkFactor;
                ActiveState = ThirdPersonAnimState.Walk;
            }
            else
            {
                float runFactor = Mathf.InverseLerp(2.10f, 3.30f, horizontalSpeedMps);
                wRun = runFactor;
                wWalk = 1f - runFactor;
                ActiveState = runFactor >= 0.5f ? ThirdPersonAnimState.Run : ThirdPersonAnimState.Walk;
            }

            float alpha = dt > 0f ? 1f - Mathf.Exp(-BlendSharpness * dt) : 1f;
            _weights[0] = Mathf.Lerp(_weights[0], wIdle, alpha);
            _weights[1] = Mathf.Lerp(_weights[1], wWalk, alpha);
            _weights[2] = Mathf.Lerp(_weights[2], wRun, alpha);
            _weights[3] = Mathf.Lerp(_weights[3], wJump, alpha);
            _weights[4] = Mathf.Lerp(_weights[4], wStumble, alpha);

            float sumW = _weights[0] + _weights[1] + _weights[2] + _weights[3] + _weights[4];
            if (sumW < 1e-4f)
            {
                _weights[0] = 1f;
                sumW = 1f;
            }

            float walkRate = Mathf.Clamp(horizontalSpeedMps / Mathf.Max(0.4f, WalkReferenceSpeedMps), 0.75f, 1.55f);
            float runRate = Mathf.Clamp(horizontalSpeedMps / Mathf.Max(1.0f, RunReferenceSpeedMps), 0.80f, 1.45f);

            AdvanceClip(0, dt, loop: true);
            AdvanceClip(1, dt * walkRate, loop: true);
            AdvanceClip(2, dt * runRate, loop: true);
            AdvanceClip(3, dt, loop: false);
            AdvanceClip(4, dt, loop: false);

            // In EditMode batchmode (!Application.isPlaying), connect the dominant AnimationClipPlayable
            // directly to AnimationPlayableOutput (matching proven Ps2PedestrianActor behavior) so every
            // clip (Idle, Walk, Run, Jump, HitStumble) evaluates frame-accurately without mixer freeze.
            if (!Application.isPlaying)
            {
                int dominantIdx = 0;
                float bestW = _weights[0];
                for (int i = 1; i < 5; i++)
                {
                    if (_weights[i] > bestW)
                    {
                        bestW = _weights[i];
                        dominantIdx = i;
                    }
                }
                if (_activeDirectIdx != dominantIdx)
                {
                    _output.SetSourcePlayable(_clips[dominantIdx]);
                    _activeDirectIdx = dominantIdx;
                }
                _clips[dominantIdx].SetTime(_times[dominantIdx]);
                _graph.Evaluate(0f);
                return;
            }

            if (_clips[0].IsValid()) _clips[0].SetSpeed(1.0);
            if (_clips[1].IsValid()) _clips[1].SetSpeed(walkRate);
            if (_clips[2].IsValid()) _clips[2].SetSpeed(runRate);
            if (_clips[3].IsValid()) _clips[3].SetSpeed(1.0);
            if (_clips[4].IsValid()) _clips[4].SetSpeed(1.0);

            for (int i = 0; i < 5; i++)
            {
                _mixer.SetInputWeight(i, _weights[i] / sumW);
            }

            _graph.Evaluate(dt > 0f ? dt : 1e-4f);
        }

        private AnimationClip ResolveClipByIndex(int idx)
        {
            AnimationClip fallback = IdleClip ?? WalkClip ?? RunClip;
            switch (idx)
            {
                case 0: return IdleClip ?? fallback;
                case 1: return WalkClip ?? fallback;
                case 2: return RunClip ?? WalkClip ?? fallback;
                case 3: return JumpClip ?? IdleClip ?? fallback;
                case 4: return HitStumbleClip ?? IdleClip ?? fallback;
                default: return fallback;
            }
        }

        private void AdvanceClip(int idx, float delta, bool loop)
        {
            if (!_clips[idx].IsValid()) return;
            float len = _lengths[idx];
            if (len <= 0.05f) return;

            _times[idx] += delta;
            if (loop)
            {
                _times[idx] %= len;
                if (_times[idx] < 0f) _times[idx] += len;
            }
            else
            {
                _times[idx] = Mathf.Clamp(_times[idx], 0f, len - 0.001f);
            }
        }

        public void EnsureGraph()
        {
            if (_initialized && _graph.IsValid()) return;
            DestroyGraph();

            AnimationClip fallback = IdleClip ?? WalkClip ?? RunClip;
            if (fallback == null) return;

            var animator = GetComponent<Animator>() ?? GetComponentInChildren<Animator>(true);
            if (animator == null)
            {
                animator = gameObject.AddComponent<Animator>();
            }
            _boundAnimator = animator;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.applyRootMotion = false;

            // Ensure SkinnedMeshRenderers recompute bone skinning matrices on every camera render
            // (required in EditMode batchmode offscreen captures where PlayerLoop skinning is inactive).
            var smrs = GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < smrs.Length; i++)
            {
                if (smrs[i] == null) continue;
                smrs[i].updateWhenOffscreen = true;
                smrs[i].forceMatrixRecalculationPerRender = true;
            }

            _graph = PlayableGraph.Create($"TPV_{name}");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            _output = AnimationPlayableOutput.Create(_graph, "Locomotion", animator);

            AnimationClip[] sources =
            {
                IdleClip ?? fallback,
                WalkClip ?? fallback,
                RunClip ?? WalkClip ?? fallback,
                JumpClip ?? IdleClip ?? fallback,
                HitStumbleClip ?? IdleClip ?? fallback
            };

            if (Application.isPlaying)
            {
                _mixer = AnimationMixerPlayable.Create(_graph, 5);
                _output.SetSourcePlayable(_mixer);
            }

            for (int i = 0; i < 5; i++)
            {
                _clips[i] = AnimationClipPlayable.Create(_graph, sources[i]);
                _clips[i].SetApplyFootIK(false);
                _clips[i].SetApplyPlayableIK(false);
                _lengths[i] = Mathf.Max(0.1f, sources[i].length);
                _times[i] = 0f;
                _weights[i] = i == 0 ? 1f : 0f;
                if (Application.isPlaying)
                {
                    _graph.Connect(_clips[i], 0, _mixer, i);
                    _mixer.SetInputWeight(i, _weights[i]);
                }
            }

            if (!Application.isPlaying)
            {
                _output.SetSourcePlayable(_clips[0]);
                _activeDirectIdx = 0;
            }

            _graph.Play();
            _graph.Evaluate(0f);
            _initialized = true;
        }

        private void DestroyGraph()
        {
            if (_graph.IsValid())
            {
                _graph.Destroy();
            }
            _initialized = false;
            _activeDirectIdx = -1;
        }
    }
}
