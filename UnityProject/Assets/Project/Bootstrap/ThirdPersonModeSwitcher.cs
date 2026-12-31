using Project.Configuration.Hanoi;
using Project.Visualization.Camera;
using Project.Visualization.Player;
using UnityEngine;

namespace Project.Bootstrap
{
    /// <summary>
    /// PlayMode mode switcher allowing seamless toggling (default hotkey: <c>V</c>) between
    /// <see cref="MinecraftViewerController"/> free-fly spectator mode and a physics-backed
    /// <see cref="ThirdPersonWalkerController"/> + <see cref="ThirdPersonOrbitCamera"/> protagonist
    /// walking on streamed colliders with full static + vehicle hitboxes.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ThirdPersonModeSwitcher : MonoBehaviour
    {
        [Header("Scene Hosts")]
        public WorldStreamingManager StreamingManager;
        public TrafficSimulationManager TrafficManager;
        public MinecraftViewerController FreeFlyController;
        public Camera PrimaryCamera;
        public HanoiMaterialCatalog MaterialCatalog;
        public GameObject ProtagonistPrefabOverride;

        [Header("Toggle Settings")]
        public KeyCode ToggleKey = KeyCode.V;
        public bool StartInThirdPerson = false;
        public float SpawnRaycastHeight = 60f;
        public float SpawnRaycastMaxDistance = 240f;

        private GameObject _protagonistInstance;
        private ThirdPersonWalkerController _walker;
        private ThirdPersonOrbitCamera _orbitCam;
        private Transform _savedStreamingAnchor;
        private bool _isThirdPerson;
        private bool _pendingGroundSnap;

        public bool IsThirdPersonActive => _isThirdPerson;
        public ThirdPersonWalkerController ActiveWalker => _walker;
        public ThirdPersonOrbitCamera ActiveOrbitCamera => _orbitCam;

        private void Start()
        {
            ResolveReferences();
            if (StartInThirdPerson)
            {
                EnterThirdPerson();
            }
        }

        private void Update()
        {
            if (_isThirdPerson && _pendingGroundSnap && _walker != null &&
                StreamingManager != null && StreamingManager.IsRunning && !StreamingManager.IsWaitingForSimulationData)
            {
                Physics.SyncTransforms();
                Vector3 pos = _protagonistInstance.transform.position;
                Vector3 snapped = FindGroundSpawnBelow(pos);
                _walker.TeleportTo(snapped, _protagonistInstance.transform.rotation);
                _pendingGroundSnap = false;
            }

            if (Input.GetKeyDown(ToggleKey))
            {
                if (_isThirdPerson) ExitThirdPerson();
                else EnterThirdPerson();
            }
        }

        private void OnDestroy()
        {
            if (_protagonistInstance != null)
            {
                Destroy(_protagonistInstance);
                _protagonistInstance = null;
            }
        }

        public void EnterThirdPerson()
        {
            if (_isThirdPerson) return;
            ResolveReferences();
            if (PrimaryCamera == null) return;

            if (StreamingManager != null)
            {
                StreamingManager.GenerateColliders = true;
                if (StreamingManager.Controller != null)
                {
                    StreamingManager.Controller.GenerateColliders = true;
                }
            }

            Vector3 spawnPos = FindGroundSpawnBelow(PrimaryCamera.transform.position);
            Vector3 flatFwd = PrimaryCamera.transform.forward;
            flatFwd.y = 0f;
            if (flatFwd.sqrMagnitude < 1e-4f) flatFwd = Vector3.forward;
            Quaternion spawnRot = Quaternion.LookRotation(flatFwd.normalized, Vector3.up);

            EnsureProtagonist(spawnPos, spawnRot);

            if (FreeFlyController != null)
            {
                FreeFlyController.enabled = false;
            }

            _orbitCam = PrimaryCamera.GetComponent<ThirdPersonOrbitCamera>()
                        ?? PrimaryCamera.gameObject.AddComponent<ThirdPersonOrbitCamera>();
            _orbitCam.Target = _protagonistInstance.transform;
            _orbitCam.UseManualStepping = false;
            _orbitCam.enabled = true;
            _orbitCam.SnapBehindTarget(pitchDegrees: 11f, distanceMeters: 3.20f);

            _walker.CameraTransform = PrimaryCamera.transform;
            _walker.TrafficManager = TrafficManager;
            _walker.UseManualStepping = false;
            _walker.enabled = true;
            _protagonistInstance.SetActive(true);

            if (StreamingManager != null)
            {
                _savedStreamingAnchor = StreamingManager.AnchorTransform;
                StreamingManager.AnchorTransform = _protagonistInstance.transform;
                _pendingGroundSnap = !StreamingManager.IsRunning || StreamingManager.IsWaitingForSimulationData;
            }

            _isThirdPerson = true;
        }

        public void ExitThirdPerson()
        {
            if (!_isThirdPerson) return;

            if (_orbitCam != null) _orbitCam.enabled = false;
            if (_walker != null) _walker.enabled = false;
            if (_protagonistInstance != null) _protagonistInstance.SetActive(false);

            if (StreamingManager != null && StreamingManager.AnchorTransform == _protagonistInstance?.transform)
            {
                StreamingManager.AnchorTransform = _savedStreamingAnchor != null
                    ? _savedStreamingAnchor
                    : (PrimaryCamera != null ? PrimaryCamera.transform : null);
            }

            if (FreeFlyController != null)
            {
                FreeFlyController.enabled = true;
            }

            _isThirdPerson = false;
            _pendingGroundSnap = false;
        }

        private void EnsureProtagonist(Vector3 spawnPos, Quaternion spawnRot)
        {
            if (_protagonistInstance == null)
            {
                GameObject prefab = ProtagonistPrefabOverride != null
                    ? ProtagonistPrefabOverride
                    : (MaterialCatalog != null ? MaterialCatalog.ProtagonistPrefab : null);

                if (prefab != null)
                {
                    _protagonistInstance = Instantiate(prefab, spawnPos, spawnRot);
                    _protagonistInstance.name = "Protagonist_HUST_Player";
                }
                else
                {
                    _protagonistInstance = new GameObject("Protagonist_HUST_Player");
                    _protagonistInstance.transform.SetPositionAndRotation(spawnPos, spawnRot);
                }

                _walker = _protagonistInstance.GetComponent<ThirdPersonWalkerController>()
                          ?? _protagonistInstance.AddComponent<ThirdPersonWalkerController>();
                _walker.ConfigureCharacterController();
            }

            _walker.TeleportTo(spawnPos, spawnRot);
        }

        private Vector3 FindGroundSpawnBelow(Vector3 referencePos)
        {
            Vector3 rayOrigin = new Vector3(referencePos.x, Mathf.Max(referencePos.y + 4f, SpawnRaycastHeight), referencePos.z);
            if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, SpawnRaycastMaxDistance, ~0, QueryTriggerInteraction.Ignore))
            {
                return hit.point + Vector3.up * 0.05f;
            }
            return new Vector3(referencePos.x, 0.25f, referencePos.z);
        }

        private void ResolveReferences()
        {
            if (StreamingManager == null) StreamingManager = GetComponent<WorldStreamingManager>() ?? FindObjectOfType<WorldStreamingManager>();
            if (TrafficManager == null) TrafficManager = GetComponent<TrafficSimulationManager>() ?? FindObjectOfType<TrafficSimulationManager>();
            if (PrimaryCamera == null)
            {
                PrimaryCamera = StreamingManager != null && StreamingManager.PrimaryCamera != null
                    ? StreamingManager.PrimaryCamera
                    : Camera.main;
            }
            if (FreeFlyController == null && PrimaryCamera != null)
            {
                FreeFlyController = PrimaryCamera.GetComponent<MinecraftViewerController>();
            }
            if (MaterialCatalog == null && StreamingManager != null)
            {
                MaterialCatalog = StreamingManager.MaterialCatalog;
            }
        }
    }
}
