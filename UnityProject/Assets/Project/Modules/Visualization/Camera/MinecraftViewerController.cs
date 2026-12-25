using Project.RoadNetwork;
using Project.Traffic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Scripting.APIUpdating;

namespace Project.Visualization.Camera
{
    public enum ViewerPreset
    {
        StreetLevel = 1,
        Overview = 2,
        TopDown = 3
    }

    /// <summary>
    /// Minecraft Creative/Spectator-style free-fly camera controller:
    /// - WASD: strictly horizontal movement on the XZ plane (never dives when looking down)
    /// - Space / Left Shift: straight vertical up / down (clamped above MinAltitude)
    /// - Left Ctrl: sprint speed multiplier
    /// - Mouse Scroll: exponential fly speed adjustment (Spectator style)
    /// - Dual mouse look: click 3D viewport to lock cursor (Tab/Esc to unlock), OR hold RMB while unlocked
    /// - Runs on unscaledDeltaTime so you can fly freely even while the simulation is paused
    /// - View presets: 1 (Street), 2 / R (Overview), 3 (Top-Down)
    /// </summary>
    [DisallowMultipleComponent]
    [MovedFrom(true, "Project.Runtime.Traffic", "Project.Runtime.Traffic", "MinecraftViewerController")]
    public class MinecraftViewerController : MonoBehaviour
    {
        [Header("References")]
        public TrafficSimulationHostBehaviour TrafficManager;

        [Header("Minecraft Fly Movement")]
        [Range(4f, 180f)] public float FlySpeed = 24f;
        public float MinFlySpeed = 4f;
        public float MaxFlySpeed = 180f;
        public float SprintMultiplier = 2.5f;
        public float ScrollSpeedStep = 1.18f;
        public float Acceleration = 18f;
        public float Damping = 14f;
        public float MinAltitude = 1.2f;

        [Header("Mouse Look")]
        public float MouseSensitivity = 2.2f;
        public float MaxPitchDegrees = 89f;

        [Header("Auto-Framing & Hotkeys")]
        public bool AutoFrameOnStart = true;
        public bool EnableHotkeys = true;

        private Vector3 _velocity;
        private float _yaw;
        private float _pitch;
        private bool _isCursorLocked;
        private bool _isRmbLooking;
        private bool _hasFramedInitially;
        private ViewerPreset _activePreset = ViewerPreset.Overview;

        public bool IsCursorLocked => _isCursorLocked;
        public bool IsLooking => _isCursorLocked || _isRmbLooking;
        public float Yaw => _yaw;
        public float Pitch => _pitch;
        public ViewerPreset ActivePreset => _activePreset;
        public Vector3 CurrentVelocity => _velocity;

        private void Awake()
        {
            SyncAnglesFromTransform();
        }

        private void Start()
        {
            if (TrafficManager == null)
            {
                TrafficManager = FindObjectOfType<TrafficSimulationHostBehaviour>();
            }

            if (AutoFrameOnStart && !_hasFramedInitially)
            {
                ApplyPreset(ViewerPreset.Overview);
                _hasFramedInitially = true;
            }
        }

        private void OnDisable()
        {
            SetCursorLocked(false);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus)
            {
                SetCursorLocked(false);
            }
        }

        private void Update()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            if (dt <= 0f) return;

            if (TrafficManager == null)
            {
                TrafficManager = FindObjectOfType<TrafficSimulationHostBehaviour>();
            }

            HandleCursorLocking();
            HandleMouseLook();
            HandleScrollSpeed();
            HandleHotkeys();

            Vector3 moveAxes = ReadMovementAxes();
            bool sprint = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            StepMovement(moveAxes, sprint, dt);
        }

        /// <summary>
        /// Deterministic movement integration step (exposed for EditMode unit tests).
        /// inputAxes: x = strafe (-1..1), y = vertical (-1..1), z = forward (-1..1).
        /// </summary>
        public void StepMovement(Vector3 inputAxes, bool sprint, float dt)
        {
            // Compute strictly horizontal forward/right vectors from yaw (Minecraft Creative fly)
            Quaternion yawRot = Quaternion.Euler(0f, _yaw, 0f);
            Vector3 flatFwd = yawRot * Vector3.forward;
            Vector3 flatRight = yawRot * Vector3.right;

            Vector3 horizontal = flatFwd * inputAxes.z + flatRight * inputAxes.x;
            if (horizontal.sqrMagnitude > 1f)
            {
                horizontal.Normalize();
            }

            Vector3 desiredDir = horizontal + Vector3.up * Mathf.Clamp(inputAxes.y, -1f, 1f);
            float targetSpeed = FlySpeed * (sprint ? SprintMultiplier : 1f);
            Vector3 desiredVel = desiredDir * targetSpeed;

            float rate = desiredDir.sqrMagnitude > 0.001f ? Acceleration : Damping;
            float blend = 1f - Mathf.Exp(-rate * Mathf.Max(0f, dt));
            _velocity = Vector3.Lerp(_velocity, desiredVel, blend);

            Vector3 pos = transform.position + _velocity * dt;
            if (pos.y < MinAltitude)
            {
                pos.y = MinAltitude;
                if (_velocity.y < 0f) _velocity.y = 0f;
            }

            transform.position = pos;
        }

        /// <summary>
        /// Applies raw mouse delta to yaw/pitch and updates camera rotation (exposed for unit tests).
        /// </summary>
        public void ApplyLookDelta(float mouseX, float mouseY)
        {
            _yaw = Mathf.Repeat(_yaw + mouseX * MouseSensitivity, 360f);
            _pitch = Mathf.Clamp(_pitch - mouseY * MouseSensitivity, -MaxPitchDegrees, MaxPitchDegrees);
            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
        }

        /// <summary>
        /// Adjusts FlySpeed exponentially like Minecraft Spectator scroll wheel (exposed for unit tests).
        /// </summary>
        public void ApplyScrollSpeed(float scrollDelta)
        {
            if (Mathf.Abs(scrollDelta) < 0.001f) return;
            float factor = Mathf.Pow(ScrollSpeedStep, scrollDelta * 10f);
            FlySpeed = Mathf.Clamp(FlySpeed * factor, MinFlySpeed, MaxFlySpeed);
        }

        public void SetFlySpeed(float speed)
        {
            FlySpeed = Mathf.Clamp(speed, MinFlySpeed, MaxFlySpeed);
        }

        public void SetCursorLocked(bool locked)
        {
            _isCursorLocked = locked;
            if (!locked) _isRmbLooking = false;
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }

        public void ApplyPreset(ViewerPreset preset)
        {
            _activePreset = preset;
            _velocity = Vector3.zero;

            RoadNetworkData data = TrafficManager != null && TrafficManager.NetworkAsset != null
                ? TrafficManager.NetworkAsset.Data
                : null;

            ComputeFocusBounds(data, out Vector3 center, out float radius);
            ApplyPresetToBounds(preset, center, radius, data);
        }

        /// <summary>
        /// Frames the camera onto a given RoadNetworkData (also callable from Editor scripts).
        /// </summary>
        public void FrameNetworkData(RoadNetworkData data, ViewerPreset preset = ViewerPreset.Overview)
        {
            _activePreset = preset;
            _velocity = Vector3.zero;
            ComputeFocusBounds(data, out Vector3 center, out float radius);
            ApplyPresetToBounds(preset, center, radius, data);
            _hasFramedInitially = true;
        }

        public string GetCardinalDirection()
        {
            float y = Mathf.Repeat(_yaw, 360f);
            if (y >= 337.5f || y < 22.5f) return "N (+Z)";
            if (y < 67.5f) return "NE";
            if (y < 112.5f) return "E (+X)";
            if (y < 157.5f) return "SE";
            if (y < 202.5f) return "S (-Z)";
            if (y < 247.5f) return "SW";
            if (y < 292.5f) return "W (-X)";
            return "NW";
        }

        private void ApplyPresetToBounds(ViewerPreset preset, Vector3 center, float radius, RoadNetworkData data)
        {
            float clampedR = Mathf.Clamp(radius, 35f, 320f);

            switch (preset)
            {
                case ViewerPreset.StreetLevel:
                {
                    Vector3 pos = new Vector3(center.x, 2.2f, center.z);
                    Vector3 fwd = Vector3.forward;

                    if (data != null && data.Lanes != null && data.Lanes.Count > 0)
                    {
                        // Pick the lane closest to the robust focus center (avoid far-away Overpass outlier ways)
                        CanonicalLane bestLane = null;
                        float bestDistSq = float.MaxValue;
                        for (int i = 0; i < data.Lanes.Count; i++)
                        {
                            var lane = data.Lanes[i];
                            if (lane == null || lane.Centerline == null || lane.Centerline.Length < 2) continue;
                            Vector3 mid = (lane.EntryPosition + lane.ExitPosition) * 0.5f;
                            float dSq = (mid.x - center.x) * (mid.x - center.x) + (mid.z - center.z) * (mid.z - center.z);
                            if (dSq < bestDistSq)
                            {
                                bestDistSq = dSq;
                                bestLane = lane;
                            }
                        }

                        if (bestLane != null)
                        {
                            pos = bestLane.EntryPosition + new Vector3(0f, 2.2f, 0f);
                            fwd = bestLane.EntryForward;
                            if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
                        }
                    }

                    transform.position = pos;
                    transform.rotation = Quaternion.LookRotation(fwd.normalized, Vector3.up);
                    SyncAnglesFromTransform();
                    _pitch = Mathf.Clamp(_pitch, -10f, 10f);
                    transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
                    break;
                }

                case ViewerPreset.TopDown:
                {
                    float height = Mathf.Clamp(clampedR * 1.15f, 95f, 260f);
                    transform.position = new Vector3(center.x, height, center.z - height * 0.08f);
                    _yaw = 0f;
                    _pitch = 85f;
                    transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
                    break;
                }

                case ViewerPreset.Overview:
                default:
                {
                    float height = Mathf.Clamp(clampedR * 0.42f, 40f, 95f);
                    float backDist = height * 1.35f;
                    transform.position = new Vector3(center.x, height, center.z - backDist);
                    Vector3 lookDir = (center - transform.position).normalized;
                    transform.rotation = Quaternion.LookRotation(lookDir, Vector3.up);
                    SyncAnglesFromTransform();
                    break;
                }
            }
        }

        private void ComputeFocusBounds(RoadNetworkData data, out Vector3 center, out float radius)
        {
            // 1. If RoadNetworkData has a known GPS request radius, focus around local origin (0,0,0)
            //    using only lanes inside the requested area so 6km+ Overpass outlier ways never skew the camera.
            if (data != null && data.Lanes != null && data.Lanes.Count > 0)
            {
                float reqRadius = data.Metadata != null ? data.Metadata.RadiusMeters : 0f;
                if (reqRadius > 1f)
                {
                    float maxR = reqRadius * 1.15f;
                    float maxRSq = maxR * maxR;
                    Vector3 sum = Vector3.zero;
                    int count = 0;

                    for (int i = 0; i < data.Lanes.Count; i++)
                    {
                        var l = data.Lanes[i];
                        if (l == null) continue;
                        Vector3 mid = (l.EntryPosition + l.ExitPosition) * 0.5f;
                        if (mid.x * mid.x + mid.z * mid.z <= maxRSq)
                        {
                            sum += mid;
                            count++;
                        }
                    }

                    center = count > 0 ? new Vector3(sum.x / count, 0f, sum.z / count) : Vector3.zero;
                    radius = Mathf.Clamp(reqRadius, 35f, 250f);
                    return;
                }

                // 2. No request radius (e.g. synthetic fixture): compute median X/Z (outlier-resistant)
                int n = data.Lanes.Count;
                float[] xs = new float[n];
                float[] zs = new float[n];
                for (int i = 0; i < n; i++)
                {
                    var l = data.Lanes[i];
                    Vector3 mid = l != null ? (l.EntryPosition + l.ExitPosition) * 0.5f : Vector3.zero;
                    xs[i] = mid.x;
                    zs[i] = mid.z;
                }
                System.Array.Sort(xs);
                System.Array.Sort(zs);

                int midIdx = n / 2;
                center = new Vector3(xs[midIdx], 0f, zs[midIdx]);

                // Use 10th-90th percentile span as robust radius (ignores extreme outlier ways)
                int p10 = Mathf.Clamp((int)(n * 0.1f), 0, n - 1);
                int p90 = Mathf.Clamp((int)(n * 0.9f), 0, n - 1);
                float spanX = xs[p90] - xs[p10];
                float spanZ = zs[p90] - zs[p10];
                float robustRadius = Mathf.Max(spanX, spanZ) * 0.5f;
                if (robustRadius < 20f && data.Metadata != null && data.Metadata.BoundingBoxLocal.size.sqrMagnitude > 4f)
                {
                    var size = data.Metadata.BoundingBoxLocal.size;
                    robustRadius = Mathf.Max(size.x, size.z) * 0.5f;
                }
                radius = Mathf.Clamp(robustRadius, 35f, 250f);
                return;
            }

            if (TrafficManager != null && TrafficManager.IsInitialized && TrafficManager.Engine?.Graph != null)
            {
                var g = TrafficManager.Engine.Graph;
                if (g.Lanes.Length > 0)
                {
                    int n = g.Lanes.Length;
                    float[] xs = new float[n];
                    float[] zs = new float[n];
                    for (int i = 0; i < n; i++)
                    {
                        var l = g.Lanes[i];
                        xs[i] = (l.EntryPosition.x + l.ExitPosition.x) * 0.5f;
                        zs[i] = (l.EntryPosition.z + l.ExitPosition.z) * 0.5f;
                    }
                    System.Array.Sort(xs);
                    System.Array.Sort(zs);
                    center = new Vector3(xs[n / 2], 0f, zs[n / 2]);
                    int p10 = Mathf.Clamp((int)(n * 0.1f), 0, n - 1);
                    int p90 = Mathf.Clamp((int)(n * 0.9f), 0, n - 1);
                    radius = Mathf.Clamp(Mathf.Max(xs[p90] - xs[p10], zs[p90] - zs[p10]) * 0.5f, 35f, 250f);
                    return;
                }
            }

            center = Vector3.zero;
            radius = 80f;
        }

        private void HandleCursorLocking()
        {
            if (_isCursorLocked)
            {
                if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Tab))
                {
                    SetCursorLocked(false);
                }
                return;
            }

            // Unlocked state: Tab toggles lock on, or Left Click on 3D viewport locks cursor
            if (Input.GetKeyDown(KeyCode.Tab))
            {
                SetCursorLocked(true);
                return;
            }

            if (Input.GetMouseButtonDown(0) && !IsPointerOverUi())
            {
                SetCursorLocked(true);
                return;
            }

            // Quick-look with Right Mouse Button while unlocked
            if (Input.GetMouseButtonDown(1) && !IsPointerOverUi())
            {
                _isRmbLooking = true;
            }
            if (Input.GetMouseButtonUp(1) || !Input.GetMouseButton(1))
            {
                _isRmbLooking = false;
            }
        }

        private void HandleMouseLook()
        {
            if (!_isCursorLocked && !_isRmbLooking) return;

            float mx = Input.GetAxisRaw("Mouse X");
            float my = Input.GetAxisRaw("Mouse Y");
            if (Mathf.Abs(mx) > 0.0001f || Mathf.Abs(my) > 0.0001f)
            {
                ApplyLookDelta(mx, my);
            }
        }

        private void HandleScrollSpeed()
        {
            // Do not steal scroll wheel when user is scrolling the HUD drawer
            if (!_isCursorLocked && IsPointerOverUi()) return;

            float scroll = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(scroll) > 0.001f)
            {
                ApplyScrollSpeed(scroll);
            }
        }

        private void HandleHotkeys()
        {
            if (!EnableHotkeys) return;

            if (Input.GetKeyDown(KeyCode.R))
            {
                ApplyPreset(ViewerPreset.Overview);
            }
            else if (Input.GetKeyDown(KeyCode.Alpha1))
            {
                ApplyPreset(ViewerPreset.StreetLevel);
            }
            else if (Input.GetKeyDown(KeyCode.Alpha2))
            {
                ApplyPreset(ViewerPreset.Overview);
            }
            else if (Input.GetKeyDown(KeyCode.Alpha3))
            {
                ApplyPreset(ViewerPreset.TopDown);
            }
            else if (Input.GetKeyDown(KeyCode.P) && TrafficManager != null)
            {
                TrafficManager.TogglePause();
            }
        }

        private static Vector3 ReadMovementAxes()
        {
            float strafe = 0f;
            if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) strafe += 1f;
            if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) strafe -= 1f;

            float forward = 0f;
            if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) forward += 1f;
            if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) forward -= 1f;

            float vertical = 0f;
            if (Input.GetKey(KeyCode.Space)) vertical += 1f;
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) vertical -= 1f;

            return new Vector3(strafe, vertical, forward);
        }

        private void SyncAnglesFromTransform()
        {
            Vector3 e = transform.eulerAngles;
            _yaw = e.y;
            float rawPitch = e.x;
            if (rawPitch > 180f) rawPitch -= 360f;
            _pitch = Mathf.Clamp(rawPitch, -MaxPitchDegrees, MaxPitchDegrees);
        }

        public static bool IsPointerOverUi()
        {
            return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        }
    }
}
