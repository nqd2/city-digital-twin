using Project.Traffic;
using UnityEngine;

namespace Project.Visualization.Player
{
    /// <summary>
    /// Physics-backed third-person pedestrian controller using Unity <see cref="CharacterController"/>
    /// (real capsule hitbox, gravity, 0.22 m kerb step-up via <c>stepOffset</c>, static building/prop/NPC
    /// collision, and zero-GC analytic OBB vehicle collision with knockback/stumble).
    /// Supports both interactive PlayMode controls (WASD, Shift jog/sprint, Space jump) and
    /// deterministic external steering via <see cref="StepManual"/> for batchmode capture.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CharacterController))]
    public sealed class ThirdPersonWalkerController : MonoBehaviour
    {
        [Header("References")]
        public TrafficSimulationHostBehaviour TrafficManager;
        public Transform CameraTransform;
        public ThirdPersonLocomotionAnimator LocomotionAnimator;

        [Header("Character Capsule Hitbox")]
        public float CapsuleRadius = 0.30f;
        public float CapsuleHeight = 1.72f;
        public float StepOffsetMeters = 0.30f;
        public float SlopeLimitDegrees = 48f;

        [Header("Locomotion Tuning")]
        public float WalkSpeedMps = 1.65f;
        public float SprintSpeedMps = 4.20f;
        public float GroundAcceleration = 18f;
        public float AirAcceleration = 6f;
        public float TurnSpeedDegreesPerSec = 540f;
        public float GravityMps2 = -19.6f;
        public float JumpHeightMeters = 1.05f;
        public float KnockbackDamping = 6.5f;
        public float VehicleStumbleCooldownSeconds = 1.1f;

        public bool UseManualStepping { get; set; }

        private CharacterController _cc;
        private TrafficSimulationEngine _explicitEngine;
        private Vector3 _horizontalVel;
        private Vector3 _knockbackVel;
        private float _verticalVel;
        private float _stumbleCooldown;
        private float _prevGroundY;
        private bool _hasPrevGroundY;
        private bool _isJumping;
        private float _actualHorizontalSpeedMps;
        private readonly Collider[] _sideOverlapScratch = new Collider[8];

        public CharacterController Controller => _cc;
        public Vector3 HorizontalVelocity => _horizontalVel;
        public float HorizontalSpeedMps => _actualHorizontalSpeedMps;
        public float IntendedHorizontalSpeedMps => new Vector2(_horizontalVel.x, _horizontalVel.z).magnitude;
        public bool IsGrounded => _cc != null && _cc.isGrounded;
        public float CurrentElevationY => transform.position.y;
        public int StaticSideCollisionCount { get; private set; }
        public int KerbStepUpCount { get; private set; }
        public int KerbStepDownCount { get; private set; }
        public int VehicleHitCount { get; private set; }
        public string LastStaticColliderName { get; private set; } = "None";
        public ThirdPersonAnimState ActiveAnimState =>
            LocomotionAnimator != null ? LocomotionAnimator.ActiveState : ThirdPersonAnimState.Idle;

        public void SetTrafficEngine(TrafficSimulationEngine engine)
        {
            _explicitEngine = engine;
        }

        public void ConfigureCharacterController()
        {
            if (_cc == null) _cc = GetComponent<CharacterController>();
            if (_cc == null) _cc = gameObject.AddComponent<CharacterController>();

            _cc.radius = CapsuleRadius;
            _cc.height = CapsuleHeight;
            _cc.center = new Vector3(0f, CapsuleHeight * 0.5f, 0f);
            _cc.stepOffset = StepOffsetMeters;
            _cc.slopeLimit = SlopeLimitDegrees;
            _cc.skinWidth = 0.03f;
            _cc.minMoveDistance = 0.0005f;

            if (LocomotionAnimator == null)
            {
                LocomotionAnimator = GetComponentInChildren<ThirdPersonLocomotionAnimator>(true);
            }
        }

        public void TeleportTo(Vector3 footPosition, Quaternion rotation)
        {
            ConfigureCharacterController();
            bool wasEnabled = _cc.enabled;
            _cc.enabled = false;
            transform.SetPositionAndRotation(footPosition, rotation);
            _cc.enabled = wasEnabled;

            _horizontalVel = Vector3.zero;
            _knockbackVel = Vector3.zero;
            _verticalVel = -1.5f;
            _prevGroundY = footPosition.y;
            _hasPrevGroundY = true;
            _isJumping = false;
        }

        private void Awake()
        {
            ConfigureCharacterController();
        }

        private void Start()
        {
            if (TrafficManager == null)
            {
                TrafficManager = FindObjectOfType<TrafficSimulationHostBehaviour>();
            }
            if (CameraTransform == null && UnityEngine.Camera.main != null)
            {
                CameraTransform = UnityEngine.Camera.main.transform;
            }
        }

        private bool _prevSpaceHeld;

        private void OnEnable()
        {
            if (!UseManualStepping) Input.imeCompositionMode = IMECompositionMode.Off;
        }

        private void OnDisable()
        {
            if (!UseManualStepping) Input.imeCompositionMode = IMECompositionMode.Auto;
        }

        private void Update()
        {
            if (UseManualStepping) return;

            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            if (dt <= 0f) return;

            RawMovementInput.ReadHorizontalVertical(out float inputH, out float inputV);

            Vector3 moveDir = Vector3.zero;
            if (Mathf.Abs(inputH) > 1e-3f || Mathf.Abs(inputV) > 1e-3f)
            {
                Vector3 camFwd = CameraTransform != null ? CameraTransform.forward : transform.forward;
                Vector3 camRight = CameraTransform != null ? CameraTransform.right : transform.right;
                camFwd.y = 0f;
                camRight.y = 0f;
                if (camFwd.sqrMagnitude > 1e-4f) camFwd.Normalize();
                if (camRight.sqrMagnitude > 1e-4f) camRight.Normalize();
                moveDir = (camFwd * inputV + camRight * inputH).normalized;
            }

            bool sprintHeld = RawMovementInput.IsKeyHeld(KeyCode.LeftShift) || RawMovementInput.IsKeyHeld(KeyCode.RightShift);
            float targetSpeed = sprintHeld ? SprintSpeedMps : WalkSpeedMps;
            bool spaceHeld = RawMovementInput.IsKeyHeld(KeyCode.Space);
            bool jumpPressed = (spaceHeld && !_prevSpaceHeld) || Input.GetKeyDown(KeyCode.Space);
            _prevSpaceHeld = spaceHeld;
            StepManual(dt, moveDir * targetSpeed, jumpPressed);
        }

        /// <summary>
        /// Advances one physics + hitbox + animation tick deterministically using real
        /// <see cref="CharacterController.Move"/>, static collider hits, kerb step-up, and vehicle OBB hitboxes.
        /// </summary>
        public void StepManual(float dt, Vector3 desiredHorizontalVelocityWorld, bool jumpRequested)
        {
            if (dt <= 0f) return;
            ConfigureCharacterController();

            if (_stumbleCooldown > 0f)
            {
                _stumbleCooldown = Mathf.Max(0f, _stumbleCooldown - dt);
            }

            desiredHorizontalVelocityWorld.y = 0f;
            float accel = _cc.isGrounded ? GroundAcceleration : AirAcceleration;
            _horizontalVel = Vector3.MoveTowards(_horizontalVel, desiredHorizontalVelocityWorld, accel * dt);

            if (_cc.isGrounded)
            {
                _isJumping = false;
                if (_verticalVel < -2.0f) _verticalVel = -2.0f;
                if (jumpRequested)
                {
                    _verticalVel = Mathf.Sqrt(2f * Mathf.Abs(GravityMps2) * Mathf.Max(0.1f, JumpHeightMeters));
                    _isJumping = true;
                }
            }
            else
            {
                _verticalVel += GravityMps2 * dt;
            }

            // Decay active knockback impulse smoothly
            if (_knockbackVel.sqrMagnitude > 1e-4f)
            {
                _knockbackVel = Vector3.Lerp(_knockbackVel, Vector3.zero, 1f - Mathf.Exp(-KnockbackDamping * dt));
            }
            else
            {
                _knockbackVel = Vector3.zero;
            }

            Vector3 posBeforeMove = transform.position;
            Vector3 totalMove = (_horizontalVel + _knockbackVel + Vector3.up * _verticalVel) * dt;
            CollisionFlags flags = _cc.Move(totalMove);

            Vector3 movedXz = transform.position - posBeforeMove;
            movedXz.y = 0f;
            _actualHorizontalSpeedMps = dt > 1e-5f ? movedXz.magnitude / dt : 0f;

            if ((flags & CollisionFlags.Sides) != 0)
            {
                StaticSideCollisionCount++;
                if (UseManualStepping)
                {
                    RecordNearestSideCollider();
                }
            }

            // Detect real kerb step-up / step-down elevation changes (~0.22 m)
            if (_cc.isGrounded)
            {
                float curY = transform.position.y;
                if (_hasPrevGroundY)
                {
                    float dy = curY - _prevGroundY;
                    if (dy >= 0.12f && dy <= 0.35f) KerbStepUpCount++;
                    else if (dy <= -0.12f && dy >= -0.35f) KerbStepDownCount++;
                }
                _prevGroundY = curY;
                _hasPrevGroundY = true;
            }

            // Resolve zero-GC dynamic vehicle OBB hitbox collision
            TrafficSimulationEngine activeEngine = _explicitEngine ?? (TrafficManager != null ? TrafficManager.Engine : null);
            if (activeEngine != null)
            {
                VehicleHitboxResult hit = ThirdPersonVehicleHitbox.ResolveCollision(
                    activeEngine,
                    transform.position,
                    CapsuleRadius,
                    CapsuleHeight);

                if (hit.Collided)
                {
                    if (hit.SeparationDelta.sqrMagnitude > 1e-6f)
                    {
                        _cc.Move(hit.SeparationDelta);
                    }
                    if (hit.TriggerStumble && _stumbleCooldown <= 0f)
                    {
                        VehicleHitCount++;
                        _stumbleCooldown = VehicleStumbleCooldownSeconds;
                        _knockbackVel = hit.KnockbackVelocity;
                        LocomotionAnimator?.TriggerHitStumble(0.65f);
                    }
                }
            }

            // Smoothly orient protagonist toward intended horizontal walking direction
            Vector3 faceDir = desiredHorizontalVelocityWorld.sqrMagnitude > 0.04f
                ? desiredHorizontalVelocityWorld
                : _horizontalVel;
            faceDir.y = 0f;
            if (faceDir.sqrMagnitude > 0.02f)
            {
                Quaternion targetRot = Quaternion.LookRotation(faceDir.normalized, Vector3.up);
                transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRot, TurnSpeedDegreesPerSec * dt);
            }

            // Step PlayableGraph animation mixer
            if (LocomotionAnimator != null)
            {
                LocomotionAnimator.UseManualStepping = true;
                float actualSpeed = HorizontalSpeedMps;
                LocomotionAnimator.StepDeterministic(dt, actualSpeed, _cc.isGrounded, _isJumping);
            }
        }

        private void RecordNearestSideCollider()
        {
            Vector3 p0 = transform.position + Vector3.up * (CapsuleRadius + 0.12f);
            Vector3 p1 = transform.position + Vector3.up * (CapsuleHeight - CapsuleRadius);
            int count = Physics.OverlapCapsuleNonAlloc(p0, p1, CapsuleRadius + 0.14f, _sideOverlapScratch, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider col = _sideOverlapScratch[i];
                if (col == null || col == _cc || col.transform.IsChildOf(transform)) continue;
                string n = col.gameObject.name;
                if (n == "GroundPlane" || n == "StreamingHorizonBackdrop" || n == "Roads_Asphalt") continue;
                LastStaticColliderName = n;
                return;
            }
        }

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            if (hit.collider == null) return;
            // Record side obstacle hits (trees, poles, shophouses, NPCs) distinct from floor surfaces
            if (hit.normal.y < 0.55f)
            {
                LastStaticColliderName = hit.collider.gameObject.name;
            }
        }
    }
}
