using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Playback camera modes supported by the replay theater (R6.4).
    /// </summary>
    public enum ReplayCameraMode
    {
        Original = 0,
        FreeOrbit = 1,
        Freecam = 2
    }

    /// <summary>
    /// Drives <c>CameraController3</c> during playback across Original, Free Orbit,
    /// and 6-DOF Freecam modes while keeping <c>RagdollTransparency</c> and
    /// <c>Listener</c> synchronized (R6.4).
    /// </summary>
    public sealed class ReplayCameraController
    {
        private const float MinOrbitDistance = 1.5f;
        private const float MaxOrbitDistance = 30f;
        private const float MinPitch = -85f;
        private const float MaxPitch = 85f;
        private const float FreecamBoostMultiplier = 2.5f;
        private const float FreecamLookSensitivityScale = 1.2f;

        private CameraController3 _camController;
        private bool _attached;
        private bool _savedEnabled;
        private float _savedFov = 70f;
        private float _savedNearClip = 0.1f;
        private CameraMode _savedMode = CameraMode.Far;

        private ReplayCameraMode _mode = ReplayCameraMode.Original;

        // Free Orbit state
        private float _orbitYaw;
        private float _orbitPitch = 15f;
        private float _orbitDistance = 6f;

        // Freecam state
        private Vector3 _freecamPos;
        private float _freecamYaw;
        private float _freecamPitch;
        private float _freecamSpeed = 12f;

        private bool _isCapturingMouseLook;

        public ReplayCameraMode Mode
        {
            get { return _mode; }
        }

        public bool IsAttached
        {
            get { return _attached && _camController != null; }
        }

        /// <summary>
        /// True while the viewer is actively dragging orbit or freecam mouse look.
        /// Used by <c>MenuSystem.BindCursor</c> patch to lock/hide the cursor cleanly.
        /// </summary>
        public bool IsCapturingMouseLook
        {
            get { return _isCapturingMouseLook; }
        }

        /// <summary>
        /// Current live freecam fly speed (adjusted by scroll wheel during Freecam mode).
        /// </summary>
        public float FreecamSpeed
        {
            get { return _freecamSpeed; }
        }

        /// <summary>
        /// Attaches to the local player's <see cref="CameraController3"/> and disables
        /// its vanilla update logic for the duration of playback.
        /// </summary>
        public void Attach(CameraController3 camController)
        {
            if (camController == null)
                return;

            // Preserve saved pre-playback settings if already attached to the same controller.
            if (_attached && _camController == camController)
            {
                camController.enabled = false;
                ApplyListenerOverride();
                return;
            }

            if (_attached && _camController != camController)
                Detach();

            _camController = camController;
            _savedEnabled = camController.enabled;
            _savedMode = camController.mode;
            if (camController.gameCam != null)
            {
                _savedFov = camController.gameCam.fieldOfView;
                _savedNearClip = camController.gameCam.nearClipPlane;
            }

            camController.enabled = false;
            _attached = true;
            _isCapturingMouseLook = false;

            if (ConfigService.Instance != null)
                _freecamSpeed = ConfigService.Instance.Settings.FreecamSpeed;

            ApplyListenerOverride();
        }

        /// <summary>
        /// Restores <see cref="CameraController3"/> and <see cref="Listener"/> to their
        /// pre-playback state.
        /// </summary>
        public void Detach()
        {
            _isCapturingMouseLook = false;
            ClearListenerOverride();

            if (_attached && _camController != null)
            {
                _camController.mode = _savedMode;
                if (_camController.gameCam != null)
                {
                    _camController.gameCam.fieldOfView = _savedFov;
                    _camController.gameCam.nearClipPlane = _savedNearClip;
                }
                _camController.enabled = _savedEnabled;
            }

            _camController = null;
            _attached = false;
        }

        /// <summary>
        /// Switches camera mode, smoothly seeding orientation/position from the current view.
        /// </summary>
        public void SetMode(ReplayCameraMode mode, Human human)
        {
            if (_mode == mode)
                return;

            if (_camController != null)
            {
                Transform camTransform = _camController.transform;
                Vector3 euler = camTransform.rotation.eulerAngles;
                float pitch = NormalizePitch(euler.x);
                float yaw = euler.y;

                if (mode == ReplayCameraMode.FreeOrbit)
                {
                    Vector3 target = RagdollPoseUtil.GetFollowTargetPosition(human);
                    Vector3 toCam = camTransform.position - target;
                    float dist = toCam.magnitude;
                    _orbitDistance = Mathf.Clamp(dist > 0.5f ? dist : 6f, MinOrbitDistance, MaxOrbitDistance);
                    _orbitYaw = yaw;
                    _orbitPitch = Mathf.Clamp(pitch, MinPitch, MaxPitch);
                }
                else if (mode == ReplayCameraMode.Freecam)
                {
                    _freecamPos = camTransform.position;
                    _freecamYaw = yaw;
                    _freecamPitch = Mathf.Clamp(pitch, MinPitch, MaxPitch);
                    if (ConfigService.Instance != null)
                        _freecamSpeed = Mathf.Clamp(ConfigService.Instance.Settings.FreecamSpeed,
                            SettingsModel.MinFreecamSpeed, SettingsModel.MaxFreecamSpeed);
                }
            }

            _mode = mode;
            _isCapturingMouseLook = false;
            ApplyListenerOverride();
        }

        /// <summary>
        /// Resets mode to Original without touching attached state.
        /// </summary>
        public void ResetMode()
        {
            _mode = ReplayCameraMode.Original;
            _isCapturingMouseLook = false;
            ClearListenerOverride();
        }

        /// <summary>
        /// Applies the active camera mode after <c>NetScope.Apply()</c> and pose updates.
        /// </summary>
        public void UpdateCamera(
            Human human,
            RunnerCameraSnapshot cam0,
            RunnerCameraSnapshot cam1,
            float mix,
            bool pointerOverHud,
            bool modalOpen)
        {
            if (!_attached || _camController == null)
                return;

            _isCapturingMouseLook = false;

            switch (_mode)
            {
                case ReplayCameraMode.Original:
                    UpdateOriginalCamera(human, cam0, cam1, mix);
                    break;
                case ReplayCameraMode.FreeOrbit:
                    UpdateOrbitCamera(human, pointerOverHud, modalOpen);
                    break;
                case ReplayCameraMode.Freecam:
                    UpdateFreecam(pointerOverHud, modalOpen);
                    break;
            }
        }

        private void UpdateOriginalCamera(Human human, RunnerCameraSnapshot cam0, RunnerCameraSnapshot cam1, float mix)
        {
            RunnerCameraSnapshot src0 = cam0 ?? cam1;
            RunnerCameraSnapshot src1 = cam1 ?? cam0;
            if (src0 == null)
                return;
            if (src1 == null)
                src1 = src0;

            float t = Mathf.Clamp01(mix);
            Vector3 pos = Vector3.Lerp(src0.Position, src1.Position, t);
            Quaternion rot = Quaternion.Slerp(src0.Rotation, src1.Rotation, t);
            float fov = Mathf.Lerp(src0.FieldOfView, src1.FieldOfView, t);
            if (fov < 10f || fov > 150f || float.IsNaN(fov))
                fov = 70f;

            _camController.transform.position = pos;
            _camController.transform.rotation = rot;
            if (_camController.gameCam != null)
                _camController.gameCam.fieldOfView = fov;

            byte recordedMode = t < 0.5f ? src0.CameraMode : src1.CameraMode;
            _camController.mode = recordedMode == (byte)CameraMode.FirstPerson
                ? CameraMode.FirstPerson
                : CameraMode.Far;

            if (human != null && human.ragdoll != null && human.ragdoll.partHead != null && human.ragdoll.partHead.transform != null)
            {
                _camController.offset = Vector3.Distance(pos, human.ragdoll.partHead.transform.position);
            }
            else
            {
                _camController.offset = Mathf.Lerp(src0.Offset, src1.Offset, t);
            }
        }

        private void UpdateOrbitCamera(Human human, bool pointerOverHud, bool modalOpen)
        {
            float sensitivity = ConfigService.Instance != null ? ConfigService.Instance.Settings.OrbitSensitivity : 2.5f;

            if (!modalOpen)
            {
                bool rmb = Input.GetMouseButton(1);
                bool lmb = Input.GetMouseButton(0) && !pointerOverHud;
                if (rmb || lmb)
                {
                    _isCapturingMouseLook = true;
                    float mx = Input.GetAxisRaw("Mouse X");
                    float my = Input.GetAxisRaw("Mouse Y");
                    _orbitYaw += mx * sensitivity;
                    _orbitPitch = Mathf.Clamp(_orbitPitch - my * sensitivity, MinPitch, MaxPitch);
                }

                if (!pointerOverHud)
                {
                    float scroll = Input.mouseScrollDelta.y;
                    if (Mathf.Abs(scroll) > 0.001f)
                    {
                        _orbitDistance = Mathf.Clamp(_orbitDistance * Mathf.Pow(0.9f, scroll), MinOrbitDistance, MaxOrbitDistance);
                    }
                }
            }

            Vector3 target = RagdollPoseUtil.GetFollowTargetPosition(human);
            Quaternion rot = Quaternion.Euler(_orbitPitch, _orbitYaw, 0f);
            Vector3 pos = target - rot * Vector3.forward * _orbitDistance;

            _camController.transform.position = pos;
            _camController.transform.rotation = rot;
            _camController.mode = CameraMode.Far;
            _camController.offset = _orbitDistance;
        }

        private void UpdateFreecam(bool pointerOverHud, bool modalOpen)
        {
            float dt = Time.unscaledDeltaTime;
            float sensitivity = ConfigService.Instance != null ? ConfigService.Instance.Settings.OrbitSensitivity : 2.5f;

            if (!modalOpen)
            {
                if (Input.GetMouseButton(1))
                {
                    _isCapturingMouseLook = true;
                    float mx = Input.GetAxisRaw("Mouse X");
                    float my = Input.GetAxisRaw("Mouse Y");
                    _freecamYaw += mx * sensitivity * FreecamLookSensitivityScale;
                    _freecamPitch = Mathf.Clamp(_freecamPitch - my * sensitivity * FreecamLookSensitivityScale, MinPitch, MaxPitch);
                }

                if (!pointerOverHud)
                {
                    float scroll = Input.mouseScrollDelta.y;
                    if (Mathf.Abs(scroll) > 0.001f)
                    {
                        _freecamSpeed = Mathf.Clamp(_freecamSpeed * Mathf.Pow(1.15f, scroll),
                            SettingsModel.MinFreecamSpeed, SettingsModel.MaxFreecamSpeed);
                    }
                }
            }

            Quaternion rot = Quaternion.Euler(_freecamPitch, _freecamYaw, 0f);

            if (!modalOpen && MenuSystem.keyboardState == KeyboardState.None)
            {
                Vector3 move = Vector3.zero;
                if (Input.GetKey(KeyCode.W)) move += rot * Vector3.forward;
                if (Input.GetKey(KeyCode.S)) move -= rot * Vector3.forward;
                if (Input.GetKey(KeyCode.D)) move += rot * Vector3.right;
                if (Input.GetKey(KeyCode.A)) move -= rot * Vector3.right;
                if (Input.GetKey(KeyCode.Q)) move += Vector3.up;
                if (Input.GetKey(KeyCode.Z)) move -= Vector3.up;

                if (move.sqrMagnitude > 1f)
                    move.Normalize();

                float speed = _freecamSpeed;
                if (Input.GetKey(KeyCode.LeftShift))
                    speed *= FreecamBoostMultiplier;

                _freecamPos += move * speed * dt;
            }

            _camController.transform.position = _freecamPos;
            _camController.transform.rotation = rot;
            _camController.mode = CameraMode.Far;
            // Keep ragdoll visible from any freecam distance.
            _camController.offset = 10f;
        }

        private void ApplyListenerOverride()
        {
            if (Listener.instance == null)
                return;

            if (_mode == ReplayCameraMode.Freecam && _camController != null)
            {
                Transform target = _camController.gameCam != null
                    ? _camController.gameCam.transform
                    : _camController.transform;
                Listener.instance.OverrideTransform(target);
            }
            else
            {
                Listener.instance.EndTransfromOverride();
            }
        }

        private static void ClearListenerOverride()
        {
            if (Listener.instance != null)
                Listener.instance.EndTransfromOverride();
        }

        private static float NormalizePitch(float x)
        {
            while (x > 180f) x -= 360f;
            while (x < -180f) x += 360f;
            return x;
        }
    }
}
