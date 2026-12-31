using UnityEngine;

namespace Project.Visualization.Player
{
    /// <summary>
    /// GTA-style over-the-shoulder third-person orbit camera with zero-GC Spring-Arm
    /// <see cref="Physics.SphereCastNonAlloc"/> anti-clipping so the camera smoothly pulls in
    /// when passing walls, shophouse awnings, or sidewalk tree trunks without ever clipping inside geometry.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ThirdPersonOrbitCamera : MonoBehaviour
    {
        [Header("Target & Framing")]
        public Transform Target;
        public Vector3 PivotOffset = new Vector3(0f, 1.48f, 0f);
        [Tooltip("Lateral over-the-shoulder offset in meters (negative = left / road-side on right-hand sidewalk).")]
        public float ShoulderOffsetMeters = -0.45f;
        public float DefaultDistance = 3.20f;
        public float MinDistance = 1.80f;
        public float MaxDistance = 6.50f;
        public float LookAheadMeters = 8.0f;

        [Header("Orbit Input")]
        public float MouseSensitivity = 2.4f;
        public float ZoomScrollSensitivity = 1.6f;
        public float MinPitchDegrees = -22f;
        public float MaxPitchDegrees = 62f;

        [Header("Spring-Arm Anti-Clip")]
        public float ProbeRadius = 0.22f;
        public float WallPaddingMeters = 0.14f;
        public float PullInSharpness = 24f;
        public float RelaxOutSharpness = 7f;
        public LayerMask CollisionMask = ~0;

        public bool UseManualStepping { get; set; }

        private float _yaw;
        private float _pitch = 11f;
        private float _desiredDistance;
        private float _currentDistance;
        private bool _isCursorLocked;
        private bool _wasObstructed;
        private readonly RaycastHit[] _hitBuffer = new RaycastHit[16];

        public float Yaw => _yaw;
        public float Pitch => _pitch;
        public float CurrentDistance => _currentDistance;
        public bool IsSpringArmCompressed => _wasObstructed;
        public int SpringArmCompressionFrames { get; private set; }

        private void Awake()
        {
            _desiredDistance = Mathf.Clamp(DefaultDistance, MinDistance, MaxDistance);
            _currentDistance = _desiredDistance;
        }

        public void SnapBehindTarget(float pitchDegrees = 11f, float distanceMeters = -1f)
        {
            if (Target == null) return;
            _yaw = Target.eulerAngles.y;
            _pitch = Mathf.Clamp(pitchDegrees, MinPitchDegrees, MaxPitchDegrees);
            _desiredDistance = distanceMeters > 0f
                ? Mathf.Clamp(distanceMeters, MinDistance, MaxDistance)
                : Mathf.Clamp(DefaultDistance, MinDistance, MaxDistance);
            _currentDistance = _desiredDistance;
            EvaluateRig(dt: 0f, snap: true);
        }

        public void SetAngles(float yawDegrees, float pitchDegrees, float distanceMeters = -1f)
        {
            _yaw = yawDegrees;
            _pitch = Mathf.Clamp(pitchDegrees, MinPitchDegrees, MaxPitchDegrees);
            if (distanceMeters > 0f)
            {
                _desiredDistance = Mathf.Clamp(distanceMeters, MinDistance, MaxDistance);
            }
        }

        private void OnDisable()
        {
            SetCursorLocked(false);
        }

        private void LateUpdate()
        {
            if (UseManualStepping || Target == null) return;

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            HandlePlayModeInput();
            EvaluateRig(dt, snap: false);
        }

        /// <summary>
        /// Deterministically steps camera orbit smoothing and SphereCast spring-arm collision
        /// (used for batchmode capture as well as PlayMode LateUpdate).
        /// </summary>
        public void StepManual(float dt, float targetYawDegrees, float targetPitchDegrees, float yawFollowSharpness = 4.5f)
        {
            if (Target == null) return;
            float alpha = dt > 0f ? 1f - Mathf.Exp(-yawFollowSharpness * dt) : 1f;
            _yaw = Mathf.LerpAngle(_yaw, targetYawDegrees, alpha);
            _pitch = Mathf.Lerp(_pitch, Mathf.Clamp(targetPitchDegrees, MinPitchDegrees, MaxPitchDegrees), alpha);
            EvaluateRig(dt, snap: false);
        }

        private void HandlePlayModeInput()
        {
            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Tab))
            {
                SetCursorLocked(false);
            }
            else if (Input.GetMouseButtonDown(0))
            {
                SetCursorLocked(true);
            }

            bool orbiting = _isCursorLocked || Input.GetMouseButton(1);
            if (orbiting)
            {
                _yaw += Input.GetAxisRaw("Mouse X") * MouseSensitivity;
                _pitch = Mathf.Clamp(_pitch - Input.GetAxisRaw("Mouse Y") * MouseSensitivity, MinPitchDegrees, MaxPitchDegrees);
            }

            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.001f)
            {
                _desiredDistance = Mathf.Clamp(_desiredDistance - scroll * ZoomScrollSensitivity, MinDistance, MaxDistance);
            }
        }

        private void EvaluateRig(float dt, bool snap)
        {
            if (Target == null) return;

            Vector3 pivot = Target.position + PivotOffset;
            Quaternion orbitRot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 backDir = orbitRot * Vector3.back;
            Vector3 rightDir = orbitRot * Vector3.right;

            // Step 1: check lateral shoulder clearance from head pivot so camera never starts inside a wall
            Vector3 shoulderPivot = pivot;
            if (Mathf.Abs(ShoulderOffsetMeters) > 0.01f)
            {
                Vector3 sideDir = rightDir * Mathf.Sign(ShoulderOffsetMeters);
                float sideDist = Mathf.Abs(ShoulderOffsetMeters);
                float safeSide = QuerySpringArmDistance(pivot, sideDir, sideDist);
                shoulderPivot = pivot + sideDir * safeSide;
            }

            // Step 2: Spring-Arm SphereCast backward from shoulder pivot
            float clearDist = QuerySpringArmDistance(shoulderPivot, backDir, _desiredDistance);
            _wasObstructed = clearDist < _desiredDistance - 0.05f;
            if (_wasObstructed) SpringArmCompressionFrames++;

            if (snap || dt <= 0f)
            {
                _currentDistance = clearDist;
            }
            else
            {
                float sharpness = clearDist < _currentDistance ? PullInSharpness : RelaxOutSharpness;
                _currentDistance = Mathf.Lerp(_currentDistance, clearDist, 1f - Mathf.Exp(-sharpness * dt));
            }

            Vector3 camPos = shoulderPivot + backDir * _currentDistance;
            // Safety floor clamp so camera never dips beneath ground
            float minCamY = Target.position.y + 0.35f;
            if (camPos.y < minCamY) camPos.y = minCamY;

            Vector3 lookTarget = shoulderPivot + (orbitRot * Vector3.forward) * LookAheadMeters;
            transform.position = camPos;
            transform.LookAt(lookTarget, Vector3.up);
        }

        private float QuerySpringArmDistance(Vector3 origin, Vector3 direction, float maxDist)
        {
            int count = Physics.SphereCastNonAlloc(
                origin,
                ProbeRadius,
                direction,
                _hitBuffer,
                maxDist,
                CollisionMask,
                QueryTriggerInteraction.Ignore);

            float closest = maxDist;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = _hitBuffer[i];
                if (hit.collider == null) continue;
                if (Target != null && hit.collider.transform.IsChildOf(Target)) continue;

                float candidate = Mathf.Max(0.35f, hit.distance - WallPaddingMeters);
                if (candidate < closest) closest = candidate;
            }
            return closest;
        }

        private void SetCursorLocked(bool locked)
        {
            _isCursorLocked = locked;
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }
    }
}
