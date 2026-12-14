using UnityEngine;

/// <summary>
/// Viewer camera:
/// - Orbit (default): LMB/RMB orbit, MMB pan, wheel zoom
/// - Free fly (Tab): WASD + QE move, hold RMB look, wheel speed nudge
/// FocusBounds still used after character load to frame the model.
/// </summary>
[DefaultExecutionOrder(9300)] // Read SOS cut anchors after the animation and bone followers.
public sealed class OrbitCamera : MonoBehaviour
{
    public const float DefaultModelYaw = 18f;
    public const float DefaultModelPitch = 8f;
    // Character viewers need a long lens.  The previous 42-degree camera had
    // to sit very close to the model, so pitching around it visibly enlarged
    // whichever body part was nearest the camera.  A 20-degree lens at a
    // proportionally greater distance keeps the same framing while greatly
    // reducing that perspective deformation.
    public const float DefaultFieldOfView = 20f;
    public const float MinOrbitPitch = -89f;
    public const float MaxOrbitPitch = 89f;
    private const float OrbitPitchSensitivityScale = 1f;
    private const float ReferenceFieldOfView = 42f;

    public enum Mode
    {
        Orbit = 0,
        FreeFly = 1,
    }

    [SerializeField] public float distance = 3f;
    [SerializeField] private float sensitivity = 2.4f;
    [SerializeField] private float zoomSpeed = 0.55f;
    [SerializeField] private float minDist = 0.04f;
    [SerializeField] private float maxDist = 40f;
    [SerializeField] private Vector3 targetOffset = new(0, 1f, 0);
    [SerializeField] private float freeMoveSpeed = 1.6f;
    [SerializeField] private float freeBoostMultiplier = 3.5f;
    [SerializeField] private float freeSlowMultiplier = 0.28f;

    private float _yaw = DefaultModelYaw, _pitch = DefaultModelPitch;
    private Vector3 _panOffset;
    private Transform _characterOrbitTarget;
    private Vector3 _characterFocusOrigin;
    private Vector3 CharacterOrbitDisplacement => _characterOrbitTarget != null
        ? _characterOrbitTarget.position - _characterFocusOrigin
        : Vector3.zero;
    private bool _dragStartedOverUi;
    private Camera _camera;
    private int _cameraGuardFrame;
    private Mode _mode = Mode.Orbit;
    private float _freeSpeedScale = 1f;
    private bool _showHud;
    private GUIStyle _hudStyle;
    private float _defaultOrbitDistance = 3f;
    private float _focusBoundsRadius = 1f;
    private float _defaultOrbitYaw = DefaultModelYaw;
    private bool _skyboxEnabled = true;
    private Skybox _sceneSkybox;

    private bool _mvFreeFly;
    private Pose _mvFlyPose;
    private float _mvFlySpeedScale;
    private bool _mvLookHeld;
    private bool _mvBaseOrthographic;
    private float _mvBaseOrthographicSize, _mvBaseFieldOfView;

    public Mode CurrentMode => _mode;
    internal bool IsMvFreeFly => _mvFreeFly;
    internal bool HasMvCamera
    {
        get
        {
            var loader = CharacterLoader.Instance;
            return _originalStageCameraApplied && loader?.IsLivePreview == true && loader.SosTimelineReady &&
                (loader.HomeMvCamera != null || loader.LocalMvCamera != null || loader.ActiveOriginalStageCamera != null);
        }
    }

    private static bool MvCameraLocked =>
        CharacterLoader.Instance?.MvRecorder?.ControlsPlayback == true || FbxExporter.IsExportBusy;

    public bool HudVisible => _showHud;
    public bool SkyboxEnabled
    {
        get => _skyboxEnabled;
        set
        {
            _skyboxEnabled = value;
            ApplyBackground();
        }
    }

    private void ApplyBackground()
    {
        if (_camera == null) _camera = GetComponent<Camera>();
        if (_camera == null) return;
        var loader = CharacterLoader.Instance;
        if (loader?.ActiveOriginalStageCamera is { ClearFlags: CameraClearFlags.Nothing } sosCamera &&
            (loader.UsesAuthoredSosView || loader.IsSosOpeningActive))
        {
            // The standalone camera owns its color target. Start with the
            // authored clear color and skip the Viewer skybox, which would
            // overwrite the LED matte in pixels without stage depth.
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = sosCamera.BackgroundColor;
            return;
        }
        var hasScene = loader?.CurrentScene != null;
        var source = hasScene ? loader.SceneSkyboxMaterial : null;
        var backdrop = source != null ? source : RenderSettings.skybox;
        if (backdrop != null && _sceneSkybox == null)
            _sceneSkybox = _camera.GetComponent<Skybox>() ?? _camera.gameObject.AddComponent<Skybox>();
        if (_sceneSkybox != null && _sceneSkybox.material != backdrop)
            _sceneSkybox.material = backdrop;
        // An authored skybox takes precedence; otherwise bind the Viewer sky
        // explicitly. A camera with a null Skybox material can draw solid.
        // Do not alter RenderSettings or use a different scene's material.
        var showSkybox = loader?.IsSceneModelPreview != true && _skyboxEnabled &&
            backdrop != null && backdrop.shader != null && backdrop.shader.isSupported;
        _camera.clearFlags = showSkybox ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
        _camera.backgroundColor = new Color(0.12f, 0.12f, 0.14f, 1f);
    }

    public void ToggleHud()
    {
        _showHud = !_showHud;
    }

    public void ToggleMode()
    {
        if (HasMvCamera)
        {
            SetMvFreeFly(!_mvFreeFly);
            return;
        }

        var loader = CharacterLoader.Instance;
        if (loader?.MvRecorder?.ControlsPlayback == true) return;
        loader?.ExitOriginalStageCamera();
        if (_mode == Mode.Orbit)
            EnterFreeFlyFromOrbit();
        else
            EnterOrbitFromFreeFly();
    }

    internal bool SetMvFreeFly(bool enabled)
    {
        if (!HasMvCamera || MvCameraLocked) return false;
        if (_mvFreeFly == enabled) return true;
        if (enabled)
        {
            _mvFlyPose = new Pose(_camera.transform.position, _camera.transform.rotation);
            _mvFlySpeedScale = 1f;
            _mvLookHeld = false;
        }
        _mvFreeFly = enabled;
        return true;
    }

    void Awake()
    {
        _camera = GetComponent<Camera>();
        ForceViewerCamera();
    }

    void OnEnable()
    {
        if (_camera == null)
            _camera = GetComponent<Camera>();
        ForceViewerCamera();
    }

    void LateUpdate()
    {
        var loader = CharacterLoader.Instance;
        if (HasMvCamera)
        {
            if (GUIUtility.keyboardControl == 0)
            {
                if (Input.GetKeyDown(KeyCode.Tab)) SetMvFreeFly(!_mvFreeFly);
                if (Input.GetKeyDown(KeyCode.H)) ToggleHud();
            }
            if (_mvFreeFly && !MvCameraLocked) UpdateMvFreeFly();
            ForceViewerCamera();
            return;
        }
        if (loader?.HomeMvCamera != null || loader?.LocalMvCamera != null)
        {
            ForceViewerCamera();
            return;
        }
        if (loader?.ActiveOriginalStageCamera != null)
        {
            if (Input.GetKeyDown(KeyCode.Tab)) ToggleMode();
            ForceViewerCamera();
            return;
        }
        HandleModeToggle();

        if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))
            _dragStartedOverUi = ViewerUI.PointerOverUi && !Input.GetMouseButtonDown(1);
        if (!Input.GetMouseButton(0) && !Input.GetMouseButton(1) && !Input.GetMouseButton(2))
            _dragStartedOverUi = false;

        if (_mode == Mode.FreeFly)
            UpdateFreeFly();
        else
            UpdateOrbit();
        ForceViewerCamera();
    }

    void UpdateMvFreeFly()
    {
        var overUi = ViewerUI.PointerOverUi;
        if (Input.GetMouseButtonDown(1))
        {
            _mvLookHeld = !overUi;
            if (_mvLookHeld) GUIUtility.keyboardControl = 0;
        }
        if (!Input.GetMouseButton(1)) _mvLookHeld = false;

        if (!overUi) _mvFlySpeedScale = AdjustFlySpeed(_mvFlySpeedScale);
        var look = _mvLookHeld
            ? new Vector2(Input.GetAxis("Mouse X"), -Input.GetAxis("Mouse Y")) * (sensitivity * 1.15f)
            : Vector2.zero;
        var offset = GUIUtility.keyboardControl == 0
            ? ReadFlyOffset(_mvFlyPose.rotation, _mvFlySpeedScale, includeAlternateKeys: false)
            : Vector3.zero;
        MoveMvFreeFly(offset, look);
    }

    internal bool MoveMvFreeFly(Vector3 offset, Vector2 look)
    {
        if (!_mvFreeFly || MvCameraLocked) return false;
        _mvFlyPose.position += offset;
        if (look.sqrMagnitude > 0f)
        {
            var angles = _mvFlyPose.rotation.eulerAngles;
            _mvFlyPose.rotation = Quaternion.Euler(
                ClampOrbitPitch(NormalizePitch(angles.x) + look.y), angles.y + look.x, angles.z);
        }
        return true;
    }

    void HandleModeToggle()
    {
        // Tab: free fly <-> orbit. F: focus face-ish close orbit. H: HUD.
        if (Input.GetKeyDown(KeyCode.Tab))
        {
            if (_mode == Mode.Orbit)
                EnterFreeFlyFromOrbit();
            else
                EnterOrbitFromFreeFly();
        }

        if (Input.GetKeyDown(KeyCode.H))
            _showHud = !_showHud;

        // F: snap closer to current look target / face region for mesh inspect.
        if (Input.GetKeyDown(KeyCode.F) && _mode == Mode.Orbit)
        {
            distance = Mathf.Clamp(distance * 0.45f, minDist, maxDist);
            _pitch = ClampOrbitPitch(_pitch);
        }

        // Home / R: reset orbit framing around current target.
        if (Input.GetKeyDown(KeyCode.Home) || (Input.GetKeyDown(KeyCode.R) && !Input.GetKey(KeyCode.LeftControl)))
        {
            if (_mode == Mode.FreeFly)
                EnterOrbitFromFreeFly();
            _yaw = _defaultOrbitYaw;
            _pitch = DefaultModelPitch;
            _panOffset = Vector3.zero;
            distance = Mathf.Clamp(_defaultOrbitDistance, minDist, maxDist);
        }
    }

    void UpdateOrbit()
    {
        var anyMouseHeld = Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2);
        if (ViewerUI.PointerOverUi && !anyMouseHeld)
        {
            UpdateOrbitTransform();
            return;
        }
        if (_dragStartedOverUi && !Input.GetMouseButton(1))
        {
            UpdateOrbitTransform();
            return;
        }

        // left/right-click drag: orbit
        if ((Input.GetMouseButton(0) && !_dragStartedOverUi) || Input.GetMouseButton(1))
        {
            _yaw += Input.GetAxis("Mouse X") * sensitivity;
            _pitch -= Input.GetAxis("Mouse Y") * sensitivity * OrbitPitchSensitivityScale;
            _pitch = ClampOrbitPitch(_pitch);
        }

        // middle-click drag: pan
        if (Input.GetMouseButton(2))
        {
            var panScale = Mathf.Max(0.02f, distance) * 0.012f;
            _panOffset -= transform.right * Input.GetAxis("Mouse X") * panScale;
            _panOffset -= transform.up * Input.GetAxis("Mouse Y") * panScale;
        }

        // scroll: zoom (can get very close for eye mesh inspect)
        var scroll = Input.GetAxis("Mouse ScrollWheel");
        if (Mathf.Abs(scroll) > 0.001f)
            distance = Mathf.Clamp(distance - scroll * zoomSpeed * Mathf.Max(distance, 0.08f), minDist, maxDist);

        UpdateOrbitTransform();
    }

    void UpdateFreeFly()
    {
        // Hold RMB to look around (also allow LMB look when not over UI).
        var look =
            Input.GetMouseButton(1) ||
            (Input.GetMouseButton(0) && !_dragStartedOverUi && !ViewerUI.PointerOverUi);
        if (look)
        {
            _yaw += Input.GetAxis("Mouse X") * sensitivity * 1.15f;
            _pitch -= Input.GetAxis("Mouse Y") * sensitivity * 1.15f;
            _pitch = Mathf.Clamp(_pitch, -89f, 89f);
        }

        transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);

        _freeSpeedScale = AdjustFlySpeed(_freeSpeedScale);
        transform.position += ReadFlyOffset(transform.rotation, _freeSpeedScale, includeAlternateKeys: true);

        // Keep orbit target near free-fly position so switching back is sane.
        targetOffset = transform.position + transform.forward * Mathf.Clamp(distance, 0.35f, 4f) - CharacterOrbitDisplacement;
        _panOffset = Vector3.zero;
    }

    static float AdjustFlySpeed(float speedScale)
    {
        var scroll = Input.GetAxis("Mouse ScrollWheel");
        return Mathf.Abs(scroll) > 0.001f
            ? Mathf.Clamp(speedScale * (scroll > 0f ? 1.15f : 0.87f), 0.05f, 20f)
            : speedScale;
    }

    Vector3 ReadFlyOffset(Quaternion rotation, float speedScale, bool includeAlternateKeys)
    {
        var speed = freeMoveSpeed * speedScale;
        if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            speed *= freeBoostMultiplier;
        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
            speed *= freeSlowMultiplier;

        var move = Vector3.zero;
        var forward = rotation * Vector3.forward;
        var right = rotation * Vector3.right;
        if (Input.GetKey(KeyCode.W) || includeAlternateKeys && Input.GetKey(KeyCode.UpArrow)) move += forward;
        if (Input.GetKey(KeyCode.S) || includeAlternateKeys && Input.GetKey(KeyCode.DownArrow)) move -= forward;
        if (Input.GetKey(KeyCode.A) || includeAlternateKeys && Input.GetKey(KeyCode.LeftArrow)) move -= right;
        if (Input.GetKey(KeyCode.D) || includeAlternateKeys && Input.GetKey(KeyCode.RightArrow)) move += right;
        if (Input.GetKey(KeyCode.E) || includeAlternateKeys && Input.GetKey(KeyCode.Space)) move += Vector3.up;
        if (Input.GetKey(KeyCode.Q) || includeAlternateKeys && Input.GetKey(KeyCode.LeftAlt)) move -= Vector3.up;
        return move.normalized * (speed * Time.unscaledDeltaTime);
    }

    void EnterFreeFlyFromOrbit()
    {
        UpdateOrbitTransform();
        var e = transform.rotation.eulerAngles;
        _yaw = e.y;
        _pitch = NormalizePitch(e.x);
        _mode = Mode.FreeFly;
        _freeSpeedScale = Mathf.Clamp(distance * 0.35f, 0.25f, 4f);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        Debug.Log("[OrbitCamera] mode=FreeFly (Tab back to Orbit). WASD/QE move, RMB look, Shift fast, Ctrl slow.");
    }

    void EnterOrbitFromFreeFly()
    {
        // Orbit around a point a short distance in front of the camera.
        var focus = transform.position + transform.forward * Mathf.Clamp(distance, 0.4f, 2.5f);
        targetOffset = focus - CharacterOrbitDisplacement;
        _panOffset = Vector3.zero;
        distance = Mathf.Clamp(Vector3.Distance(transform.position, focus), minDist, maxDist);
        var e = transform.rotation.eulerAngles;
        _yaw = e.y;
        _pitch = ClampOrbitPitch(NormalizePitch(e.x));
        _mode = Mode.Orbit;
        UpdateOrbitTransform();
        Debug.Log("[OrbitCamera] mode=Orbit");
    }

    static float NormalizePitch(float eulerX)
    {
        if (eulerX > 180f) eulerX -= 360f;
        return Mathf.Clamp(eulerX, -89f, 89f);
    }

    static float ClampOrbitPitch(float pitch) =>
        Mathf.Clamp(pitch, MinOrbitPitch, MaxOrbitPitch);

    bool _originalStageCameraApplied;
    Vector3 _beforeOriginalPosition;
    Quaternion _beforeOriginalRotation;
    int _beforeOriginalMask;
    Rect? _mvPreviewGate;
    RenderTexture _mvPreviewTarget;
    bool _mvPreviewDocked;
    internal Rect? MvDisplayFrame => _mvPreviewGate;

    internal void ReleaseOriginalStageCamera()
    {
        _mvFreeFly = false;
        if (!_originalStageCameraApplied || _camera == null) return;
        _originalStageCameraApplied = false;
        _camera.transform.SetPositionAndRotation(_beforeOriginalPosition, _beforeOriginalRotation);
        _camera.cullingMask = _beforeOriginalMask;
        ForceViewerCamera();
    }

    void ForceViewerCamera()
    {
        if (_camera == null)
            return;

        if (!gameObject.activeSelf)
            gameObject.SetActive(true);

        _camera.enabled = true;
        _camera.depth = 10000f;
        _camera.targetDisplay = 0;
        ApplyBackground();
        _camera.orthographic = false;
        _camera.nearClipPlane = 0.02f;
        // Large stages are framed from >500 m away. Keep the whole focused
        // bounds inside the frustum rather than clipping the stage behind it.
        // Small character previews retain the existing 500 m default.
        _camera.farClipPlane = Mathf.Max(500f,
            Vector3.Distance(_camera.transform.position, targetOffset + _panOffset + CharacterOrbitDisplacement) + _focusBoundsRadius * 2f);
        _camera.fieldOfView = DefaultFieldOfView;
        var loader = CharacterLoader.Instance;
        var shot = loader?.UpdateSosSequenceSample() ?? loader?.UpdateSosOpeningSample();
        var stageCamera = loader?.ActiveOriginalStageCamera;
        var localCamera = loader?.HomeMvCamera ?? loader?.LocalMvCamera;
        var authoredView = stageCamera != null || localCamera != null;
        if (authoredView)
        {
            if (!_originalStageCameraApplied)
            {
                _originalStageCameraApplied = true;
                _beforeOriginalPosition = _camera.transform.position;
                _beforeOriginalRotation = _camera.transform.rotation;
                _beforeOriginalMask = _camera.cullingMask;
            }
            if (localCamera == null) stageCamera.Apply(_camera, shot);
            else
            {
                _camera.transform.SetPositionAndRotation(localCamera.transform.position, localCamera.transform.rotation);
                _camera.orthographic = localCamera.orthographic;
                _camera.orthographicSize = localCamera.orthographicSize;
                _camera.fieldOfView = localCamera.fieldOfView;
                _camera.nearClipPlane = localCamera.nearClipPlane;
                _camera.farClipPlane = localCamera.farClipPlane;
                _camera.cullingMask = localCamera.cullingMask;
                _camera.clearFlags = localCamera.clearFlags;
                _camera.backgroundColor = localCamera.backgroundColor;
            }
            // Keep authored sampling and render settings active in both MV views.
            // Store the base lens before applying the user's focal length and zoom.
            if (_mvFreeFly)
            {
                _camera.transform.SetPositionAndRotation(_mvFlyPose.position, _mvFlyPose.rotation);
                _camera.orthographic = _mvBaseOrthographic;
                _camera.orthographicSize = _mvBaseOrthographicSize;
                _camera.fieldOfView = _mvBaseFieldOfView;
            }
            else
            {
                _mvBaseOrthographic = _camera.orthographic;
                _mvBaseOrthographicSize = _camera.orthographicSize;
                _mvBaseFieldOfView = _camera.fieldOfView;
            }
        }
        // Fit the rendered stage image into the UI's open space. The stage
        // projection stays centered and the recorder keeps its own resolution.
        var live = authoredView && loader?.IsLivePreview == true;
        var mvSettings = live ? loader.MvCameraSettings : default;
        var recordAtFullSize = authoredView && loader?.MvRecorder?.UsesRecordingTarget == true;
        if (recordAtFullSize) mvSettings = loader.MvRecorder.Settings;
        UpdateMvPreviewTarget(mvSettings, recordAtFullSize, live ? ViewerUI.MvPreviewArea : null);
        if (_camera.orthographic)
            _camera.orthographicSize /= mvSettings.Zoom;
        else if (mvSettings.IsCustomized)
            _camera.fieldOfView = mvSettings.FieldOfView(_camera.fieldOfView);
        _camera.ResetProjectionMatrix();
        if (!authoredView)
        {
            var projection = _camera.projectionMatrix;
            projection.m02 = 1f - 2f * ViewerUI.PreviewCenterXNormalized;
            if (ViewerUI.WardrobePreviewActive)
            {
                // Reserve space for the title/actions even in 1265x740 windows.
                // This is a uniform screen-space framing change, not a rig transform.
                projection.m00 /= 1.15f;
                projection.m11 /= 1.15f;
                projection.m12 = .12f;
            }
            _camera.projectionMatrix = projection;
        }
        var keepWardrobePost = !authoredView && PrismWardrobeLighting.OwnsPostProcessing(_camera);
        if (!keepWardrobePost && stageCamera == null)
            _camera.allowHDR = false;
        _camera.allowMSAA = false;
        gameObject.tag = "MainCamera";
        ConfigureCameraComponents(_camera, keepWardrobePost);
        ClearCameraStack(_camera);

        _cameraGuardFrame++;
        if (_cameraGuardFrame % 30 != 0)
            return;

        var cameras = FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        var disabled = 0;
        foreach (var cam in cameras)
        {
            if (cam == null || cam == _camera)
                continue;

            var deactivate = cam.gameObject.activeSelf &&
                cam.gameObject.name.IndexOf("LiveCamera", System.StringComparison.OrdinalIgnoreCase) >= 0;
            if (!cam.enabled && cam.CompareTag("Untagged") && !deactivate)
                continue;
            cam.enabled = false;
            cam.tag = "Untagged";
            ConfigureCameraComponents(cam);
            ClearCameraStack(cam);
            if (deactivate)
                cam.gameObject.SetActive(false);
            disabled++;
        }

        if (disabled > 0)
            Debug.Log($"[OrbitCamera] Viewer camera active, disabled competing cameras={disabled}");
    }

    void UpdateMvPreviewTarget(PrismMvCameraSettings settings, bool recording, Rect? previewArea)
    {
        if (!settings.IsCustomized && !recording && !previewArea.HasValue)
        {
            ReleaseMvPreviewTarget();
            return;
        }
        var screen = new Rect(0, 0, Mathf.Max(1, Screen.width), Mathf.Max(1, Screen.height));
        var useOutput = settings.IsCustomized || recording;
        var sourceWidth = useOutput ? settings.Width : (int)screen.width;
        var sourceHeight = useOutput ? settings.Height : (int)screen.height;
        var aspect = (float)sourceWidth / sourceHeight;
        var displayFrame = PrismMvCameraSettings.FitToPreview(aspect, previewArea ?? screen);
        var scale = recording ? 1f : Mathf.Min(1f, 1920f / Mathf.Max(sourceWidth, sourceHeight));
        if (previewArea.HasValue && !recording)
        {
            // Round up to prevent allocating a render texture for each pixel of a window resize.
            var displayScale = Mathf.Ceil(displayFrame.width / sourceWidth * 8f) / 8f;
            scale = Mathf.Min(scale, displayScale);
        }
        var width = Mathf.Max(1, Mathf.RoundToInt(sourceWidth * scale));
        var height = Mathf.Max(1, Mathf.RoundToInt(sourceHeight * scale));
        if (_mvPreviewTarget == null || _mvPreviewTarget.width != width || _mvPreviewTarget.height != height)
        {
            ReleaseMvPreviewTarget();
            _mvPreviewTarget = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
            {
                name = "Prism MV Camera",
                filterMode = FilterMode.Bilinear
            };
        }
        if (_camera.targetTexture != _mvPreviewTarget) _camera.targetTexture = _mvPreviewTarget;
        _camera.aspect = aspect;
        _mvPreviewGate = displayFrame;
        _mvPreviewDocked = previewArea.HasValue;
    }

    void ReleaseMvPreviewTarget()
    {
        _mvPreviewGate = null;
        _mvPreviewDocked = false;
        if (_mvPreviewTarget == null) return;
        if (_camera != null && _camera.targetTexture == _mvPreviewTarget)
        {
            _camera.targetTexture = null;
            _camera.ResetAspect();
        }
        Destroy(_mvPreviewTarget);
        _mvPreviewTarget = null;
    }

    void OnDestroy() => ReleaseMvPreviewTarget();

    static void ClearCameraStack(Camera camera)
    {
        if (camera == null) return;

        var components = camera.GetComponents<Component>();
        foreach (var component in components)
        {
            if (component == null) continue;
            var prop = component.GetType().GetProperty("cameraStack");
            if (prop == null) continue;

            var stack = prop.GetValue(component, null) as System.Collections.IList;
            stack?.Clear();
        }
    }

    static void ConfigureCameraComponents(Camera camera, bool keepPostProcessing = false)
    {
        if (camera == null) return;

        var components = camera.GetComponents<Component>();
        foreach (var component in components)
        {
            if (component == null) continue;
            var type = component.GetType();
            if (!keepPostProcessing)
            {
                SetBoolProperty(type, component, "renderPostProcessing", false);
                SetBoolProperty(type, component, "postProcessEnabled", false);
            }
            SetBoolProperty(type, component, "clearDepth", true);
            SetBoolProperty(type, component, "requiresColorOption", false);
            SetBoolProperty(type, component, "requiresDepthOption", false);
        }
    }

    static void SetBoolProperty(System.Type type, object instance, string name, bool value)
    {
        var prop = type.GetProperty(name);
        if (prop == null || !prop.CanWrite || prop.PropertyType != typeof(bool))
            return;

        try { prop.SetValue(instance, value, null); }
        catch { }
    }

    void UpdateOrbitTransform()
    {
        var rot = Quaternion.Euler(_pitch, _yaw, 0);
        var target = targetOffset + _panOffset + CharacterOrbitDisplacement;
        transform.position = target + rot * new Vector3(0, 0, -distance);
        transform.rotation = Quaternion.LookRotation(target - transform.position, Vector3.up);
    }

    public void Reset()
    {
        if (HasMvCamera)
        {
            SetMvFreeFly(false);
            return;
        }
        _mode = Mode.Orbit;
        _yaw = _defaultOrbitYaw;
        _pitch = DefaultModelPitch;
        _panOffset = Vector3.zero;
        distance = Mathf.Clamp(_defaultOrbitDistance, minDist, maxDist);
        _freeSpeedScale = 1f;
        UpdateOrbitTransform();
    }

    public void FocusBounds(Bounds bounds) => FocusBounds(bounds, null);

    public void FocusCharacterBounds(Bounds bounds, Transform character) => FocusBounds(bounds, character);

    private void FocusBounds(Bounds bounds, Transform character)
    {
        if (bounds.size == Vector3.zero)
            return;

        _mode = Mode.Orbit;
        targetOffset = bounds.center;
        // Follow translation of the framed character, not its turns or bone
        // sway. Staging offsets only move the view, never the animation/export.
        _characterOrbitTarget = character;
        _characterFocusOrigin = character != null ? character.position : Vector3.zero;
        _panOffset = Vector3.zero;

        var radius = bounds.extents.magnitude;
        _focusBoundsRadius = radius;
        // Preserve the old on-screen character size while moving the camera
        // farther away for the long lens.  Matching tan(FOV/2) makes this a
        // dolly-zoom equivalent instead of simply shrinking the character.
        var longLensDistanceScale =
            Mathf.Tan(ReferenceFieldOfView * 0.5f * Mathf.Deg2Rad) /
            Mathf.Tan(DefaultFieldOfView * 0.5f * Mathf.Deg2Rad);
        distance = Mathf.Clamp(
            radius * 2.05f * longLensDistanceScale,
            minDist,
            Mathf.Max(maxDist, radius * 3f * longLensDistanceScale));
        maxDist = Mathf.Max(maxDist, distance * 4f);
        _defaultOrbitDistance = distance;
        // A small three-quarter angle exposes the model's actual depth. The old
        // yaw=0/pitch=18 framing compressed the T-pose into a paper-flat view.
        _yaw = _defaultOrbitYaw;
        _pitch = DefaultModelPitch;
        UpdateOrbitTransform();
        // Scene selection can render immediately, before this frame's LateUpdate.
        // Update the clip planes and custom projection with the new camera pose.
        ForceViewerCamera();
    }

    public void SetOrbitView(float yaw, float pitch)
    {
        _mode = Mode.Orbit;
        _yaw = yaw;
        _pitch = ClampOrbitPitch(pitch);
        _panOffset = Vector3.zero;
        UpdateOrbitTransform();
    }

    public void SetCharacterFacing(Vector3 faceForward)
    {
        var forward = Vector3.ProjectOnPlane(faceForward, Vector3.up);
        if (forward.sqrMagnitude < .0001f) return;
        // Camera offset is rotation * -Z. Use the actual face's forward, not a
        // guessed global model orientation, and preserve the three-quarter view.
        _defaultOrbitYaw = Mathf.Atan2(-forward.x, -forward.z) * Mathf.Rad2Deg + DefaultModelYaw;
        _yaw = _defaultOrbitYaw;
        UpdateOrbitTransform();
    }

    void OnGUI()
    {
        if (_mvPreviewGate is { } gate && _mvPreviewTarget != null && Event.current.type == EventType.Repaint)
        {
            var depth = GUI.depth;
            GUI.depth = 100;
            var previousColor = GUI.color;
            GUI.color = _mvPreviewDocked ? ViewerUI.MvPreviewMatte : Color.black;
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = previousColor;
            GUI.DrawTexture(gate, _mvPreviewTarget, ScaleMode.StretchToFill, false);
            GUI.depth = depth;
        }
        if (!_showHud)
            return;

        _hudStyle ??= new GUIStyle(GUI.skin.box)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = 12,
            wordWrap = true,
            normal = { textColor = Color.white },
            padding = new RectOffset(12, 12, 7, 7),
        };

        var inMv = HasMvCamera;
        var text = inMv && !_mvFreeFly
            ? "原镜头 · Tab 切换自由相机 · H 关闭帮助"
            : _mvFreeFly || _mode == Mode.FreeFly
            ? "自由相机 · WASD 移动 · Q/E 升降 · 右键观察 · Shift 加速 · Tab 切换 · H 关闭帮助"
            : "环绕相机 · 左/右键旋转 · 中键平移 · 滚轮缩放 · F 拉近 · R 重置 · Tab 切换 · H 关闭帮助";

        var content = new GUIContent(text);
        var bounds = _mvPreviewDocked && _mvPreviewGate.HasValue ? _mvPreviewGate.Value : new Rect(0, 0, Screen.width, Screen.height);
        var width = Mathf.Max(1f, Mathf.Min(_hudStyle.CalcSize(content).x, bounds.width - 24f));
        var height = _hudStyle.CalcHeight(content, width);
        var rect = new Rect(bounds.center.x - width * .5f, bounds.yMax - height - 12f, width, height);
        var prev = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.55f);
        GUI.Box(rect, text, _hudStyle);
        GUI.color = prev;
    }
}
