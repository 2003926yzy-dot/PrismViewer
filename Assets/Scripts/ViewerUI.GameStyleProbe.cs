using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

public sealed partial class ViewerUI
{
    // Opt-in application self-test. Captures the real end-of-frame framebuffer,
    // including IMGUI, without platform screenshot helpers or input injection.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void BootWardrobeProbe()
    {
        var args = Environment.GetCommandLineArgs();
        var previewLayer = args.Contains("-prismPreviewLayerProbe");
        if (!previewLayer && !args.Contains("-prismWardrobeUiProbe")) return;
        Application.runInBackground = true;
        var viewer = FindFirstObjectByType<ViewerUI>();
        if (viewer != null) viewer.StartCoroutine(previewLayer ? viewer.RunPreviewLayerProbe() : viewer.RunWardrobeProbe());
    }

    IEnumerator RunPreviewLayerProbe()
    {
        Screen.SetResolution(1265, 740, FullScreenMode.Windowed);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 30;
        var output = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PrismViewer_logs",
            "preview_layer_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(output);
        Debug.Log("[PreviewLayerProbe] output=" + output);
        yield return EquipCostumeSetForRenderProbe("18", "m_dress_2219_18imcf_00.prefab", "318010");
        _wardrobeCharacterDrawer = _settingsOpen = false;
        _wardrobePanelOpen = true;
        _rightTab = 6;
        var loader = CharacterLoader.Instance;
        var model = loader.CurrentModel;
        var camera = Camera.main;
        var orbit = camera.GetComponent<OrbitCamera>();
        orbit.enabled = false;
        var face = loader.CurrentHead.GetComponentsInChildren<Renderer>(true)
            .First(r => string.Equals(r.name, "face", StringComparison.OrdinalIgnoreCase));
        var direction = Quaternion.AngleAxis(-19f, Vector3.up) * Vector3.ProjectOnPlane(face.transform.forward, Vector3.up).normalized;
        var center = model.transform.position + Vector3.up * 1.18f;
        camera.transform.position = center + direction * 2.5f + Vector3.up * .65f;
        camera.transform.LookAt(center);
        camera.ResetProjectionMatrix();
        var projection = camera.projectionMatrix;
        projection.m02 = -.22f;
        camera.projectionMatrix = projection;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(.39f, .37f, .35f, 1f);
        Time.timeScale = 0f;
        var faceController = model.GetComponent<PrismFacialController>();
        if (faceController != null) faceController.AutoBlink = false;

        SetGameWardrobeLighting(false);
        RecoveredPrismRendererFeature.CompositeBeforePostProcessing = false;
        yield return CaptureWardrobeFrame(Path.Combine(output, "legacy.png"));
        RecoveredPrismRendererFeature.CompositeBeforePostProcessing = true;
        yield return CaptureWardrobeFrame(Path.Combine(output, "manual_visible.png"));
        if (RecoveredPrismRendererFeature.LastPrePostCompositeFrame < Time.frameCount - 1)
        {
            Debug.LogError("[PreviewLayerProbe] No in-pipeline character composite with effects off");
            Application.Quit(1);
            yield break;
        }
        _wardrobePanelOpen = false;
        yield return CaptureWardrobeFrame(Path.Combine(output, "manual_uncovered.png"));
        _wardrobePanelOpen = true;
        model.SetActive(false);
        RecoveredPrismRendererFeature.InvalidateDrawList();
        yield return CaptureWardrobeFrame(Path.Combine(output, "manual_hidden.png"));
        SetGameWardrobeLighting(true);
        yield return CaptureWardrobeFrame(Path.Combine(output, "wardrobe_hidden.png"));
        model.SetActive(true);
        RecoveredPrismRendererFeature.InvalidateDrawList();
        yield return CaptureWardrobeFrame(Path.Combine(output, "wardrobe_visible.png"));
        Debug.Log($"[PreviewLayerProbe] COMPLETE {output}");
        Application.Quit(0);
    }

    IEnumerator RunWardrobeProbe()
    {
        Screen.SetResolution(1600, 900, FullScreenMode.Windowed);
        QualitySettings.vSyncCount = 0; Application.targetFrameRate = 30;
        var args = Environment.GetCommandLineArgs();
        var outputArg = Array.IndexOf(args, "-prismWardrobeUiOutput");
        var output = outputArg >= 0 && outputArg + 1 < args.Length ? Path.GetFullPath(args[outputArg + 1]) :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "PrismViewer_logs", "wardrobe_ui_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(output);
        Debug.Log("[WardrobeUiProbe] output=" + output);
        var deadline = Time.realtimeSinceStartup + 120;
        while (!_dbReady) { if (Time.realtimeSinceStartup > deadline) { Application.Quit(1); yield break; } yield return null; }
        yield return CaptureWardrobeFrame(Path.Combine(output, "01_character_picker.png"));
        QueueCharacterSelection("18");
        _wardrobeCharacterDrawer = false;
        do { yield return null; if (Time.realtimeSinceStartup > deadline) { Application.Quit(1); yield break; } } while (IsCharacterLoadPending || IsIconLoadPending || CharacterLoader.Instance.IsSpringPhysicsRefreshPending);
        yield return new WaitForSeconds(2);
        yield return CaptureWardrobeFrame(Path.Combine(output, "02_wardrobe.png"));
        _bodyScroll.y = WardrobeOutfitRowHeight * 8;
        yield return new WaitForSeconds(1);
        yield return CaptureWardrobeFrame(Path.Combine(output, "03_scrolled_cards.png"));
        _rightTab = 1;
        yield return new WaitForSeconds(2);
        yield return CaptureWardrobeFrame(Path.Combine(output, "04_hair.png"));
        _rightTab = 0;
        yield return CaptureWardrobeFrame(Path.Combine(output, "05_face_controls.png"));
        _settingsOpen = true;
        yield return CaptureWardrobeFrame(Path.Combine(output, "06_settings.png"));
        _settingsOpen = false;
        SetWardrobeTab(SceneMvTab);
        yield return CaptureWardrobeFrame(Path.Combine(output, "07_mv_home.png"));
        _mvSource = MvSource.Live;
        yield return CaptureWardrobeFrame(Path.Combine(output, "08_mv_live.png"));
        _mvSource = MvSource.Local;
        yield return CaptureWardrobeFrame(Path.Combine(output, "09_mv_local.png"));
        SetWardrobeTab(ScenePartsTab);
        yield return CaptureWardrobeFrame(Path.Combine(output, "10_parts.png"));
        Screen.SetResolution(1024, 640, FullScreenMode.Windowed);
        SetWardrobeTab(2);
        _bodyScroll = Vector2.zero;
        yield return new WaitForSeconds(1);
        yield return CaptureWardrobeFrame(Path.Combine(output, "11_compact_wardrobe.png"));
        _wardrobeCharacterDrawer = true;
        yield return CaptureWardrobeFrame(Path.Combine(output, "12_compact_picker.png"));
        OpenWardrobeNavigationTab(SceneMvTab);
        _mvSource = MvSource.Home;
        _liveScroll = Vector2.zero;
        var loader = CharacterLoader.Instance;
        var lobby = PrismHomeMvCatalog.Scenes.First(scene => scene.Key == "home_lobby_05");
        loader.ToggleHomeMv(lobby);
        while (loader.IsHomeMvPreview && !loader.SosTimelineReady && Time.realtimeSinceStartup < deadline)
            yield return null;
        if (!loader.SosTimelineReady || !loader.SeekSosTimeline(2d, false))
        {
            Debug.LogError("[WardrobeUiProbe] Could not preview the Home scene");
            Application.Quit(1);
            yield break;
        }
        _mvCameraOpen = true;
        _homeEnvironmentOpen = true;
        yield return CaptureWardrobeFrame(Path.Combine(output, "13_compact_mv_playing.png"));
        var layout = WardrobeLayout(Screen.width, Screen.height, _wardrobePanelOpen, WardrobeActionsVisible);
        var camera = Camera.main;
        var orbit = camera.GetComponent<OrbitCamera>();
        var frame = orbit.MvDisplayFrame;
        var aspect = camera.aspect;
        var fov = camera.fieldOfView;
        var position = camera.transform.position;
        if (layout.Panel.Overlaps(layout.Rail) || _sosPlaybackRect.Overlaps(layout.Panel) ||
            _sosTimelineRect.Overlaps(layout.Panel) || _sosTimelineRect.Overlaps(_sosPlaybackRect) ||
            _sosTimelineRect.height <= 0 || _sosPlaybackRect.height <= 0 ||
            frame is not { } fitted || camera.targetTexture == null ||
            fitted.xMin < layout.Preview.xMin - .01f || fitted.xMax > layout.Preview.xMax + .01f ||
            fitted.yMin < _sosPlaybackRect.yMax || fitted.yMax > _sosTimelineRect.yMin ||
            Mathf.Abs(fitted.width / fitted.height - aspect) > .001f)
        {
            Debug.LogError("[WardrobeUiProbe] Playback UI overlaps in the compact layout");
            Application.Quit(1);
            yield break;
        }
        ToggleWardrobePanel();
        yield return CaptureWardrobeFrame(Path.Combine(output, "14_mv_panel_collapsed.png"));
        if (orbit.MvDisplayFrame.HasValue || camera.targetTexture != null ||
            Mathf.Abs(camera.aspect - aspect) > .001f || Mathf.Abs(camera.fieldOfView - fov) > .001f ||
            Vector3.Distance(position, camera.transform.position) > .001f || Math.Abs(loader.SosVideoSeconds - 2d) > 1e-6d)
        {
            Debug.LogError("[WardrobeUiProbe] Closing the inspector changed the authored frame or timeline");
            Application.Quit(1);
            yield break;
        }
        ToggleWardrobePanel();
        Screen.SetResolution(1600, 900, FullScreenMode.Windowed);
        var resizeDeadline = Time.realtimeSinceStartup + 5f;
        while ((Screen.width != 1600 || orbit.MvDisplayFrame is not { width: > 700f }) &&
               Time.realtimeSinceStartup < resizeDeadline)
            yield return null;
        if (Screen.width != 1600 || orbit.MvDisplayFrame is not { width: > 700f })
        {
            Debug.LogError("[WardrobeUiProbe] MV image did not expand after widening the window");
            Application.Quit(1);
            yield break;
        }
        yield return CaptureWardrobeFrame(Path.Combine(output, "19_wide_mv_playing.png"));

        var (previousWidth, previousHeight) = (_mvWidth, _mvHeight);
        (_mvWidth, _mvHeight) = ("720", "1280");
        PrismMvCameraSettings.TryCreate(720, 1280, 0f, out var portrait);
        loader.MvCameraSettings = portrait;
        yield return CaptureWardrobeFrame(Path.Combine(output, "20_portrait_mv_playing.png"));
        if (orbit.MvDisplayFrame is not { } portraitFrame ||
            Mathf.Abs(portraitFrame.width / portraitFrame.height - portrait.Aspect) > .001f ||
            portraitFrame.Overlaps(_sosPlaybackRect) || portraitFrame.Overlaps(_sosTimelineRect))
        {
            Debug.LogError("[WardrobeUiProbe] Portrait MV image exceeded its preview area");
            Application.Quit(1);
            yield break;
        }
        (_mvWidth, _mvHeight) = (previousWidth, previousHeight);
        loader.MvCameraSettings = default;
        Screen.SetResolution(1024, 640, FullScreenMode.Windowed);
        loader.ToggleHomeMv(lobby);
        OpenWardrobeNavigationTab(6);
        yield return CaptureWardrobeFrame(Path.Combine(output, "15_compact_lighting.png"));
        OpenWardrobeNavigationTab(4);
        var animationDeadline = Time.realtimeSinceStartup + 20f;
        while (!_animationClassificationReady && Time.realtimeSinceStartup < animationDeadline)
            yield return null;
        if (FilteredAnimationRows().Count == 0)
        {
            Debug.LogError("[WardrobeUiProbe] Animation library did not populate");
            Application.Quit(1);
            yield break;
        }
        yield return CaptureWardrobeFrame(Path.Combine(output, "16_compact_animation.png"));
        ToggleWardrobeCharacterDrawer();
        RequestWardrobeCharacterMode(true);
        yield return null;
        yield return null;
        yield return CaptureWardrobeFrame(Path.Combine(output, "17_sd_picker.png"));
        if (_sdMode)
        {
            var head = _sdHeads.FirstOrDefault(part => part.available && part.id == "18")
                ?? _sdHeads.FirstOrDefault(part => part.available);
            if (head != null && _sdId == null) SelectWardrobeCharacter(head.id.TrimStart('0'), head);
            _wardrobeCharacterDrawer = false;
            while ((_sdPending != null || _sdRoutine != null) && Time.realtimeSinceStartup < deadline)
                yield return null;
            yield return CaptureWardrobeFrame(Path.Combine(output, "18_sd_wardrobe.png"));
        }
        Debug.Log("[WardrobeUiProbe] COMPLETE screenshots=" + output);
        Application.Quit(0);
    }

    static IEnumerator CaptureWardrobeFrame(string path)
    {
        yield return null;
        yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot(path);
        yield return null;
        Debug.Log("[WardrobeUiProbe] capture=" + path);
    }

    internal void VerifyMvCameraTimelineShortcut()
    {
        var loader = CharacterLoader.Instance;
        var orbit = Camera.main.GetComponent<OrbitCamera>();
        var previousFocus = GUIUtility.keyboardControl;
        var time = loader.SosVideoSeconds;
        const int timelineControl = 6101;
        try
        {
            GUIUtility.keyboardControl = timelineControl + 1;
            if (HandleSosCameraShortcut(new Event { type = EventType.KeyUp, keyCode = KeyCode.Tab }, timelineControl))
                throw new InvalidOperationException("The MV timeline accepted Tab from another control");

            GUIUtility.keyboardControl = timelineControl;
            for (var repeat = 0; repeat < 2; repeat++)
                if (!HandleSosCameraShortcut(new Event { type = EventType.KeyDown, keyCode = KeyCode.Tab }, timelineControl) ||
                    orbit.IsMvFreeFly || GUIUtility.keyboardControl != timelineControl)
                    throw new InvalidOperationException("The timeline toggled the MV camera on Tab press or repeat");

            if (!HandleSosCameraShortcut(new Event { type = EventType.KeyUp, keyCode = KeyCode.Tab }, timelineControl) ||
                !orbit.IsMvFreeFly || GUIUtility.keyboardControl != 0 || loader.SosVideoSeconds != time || !loader.SosTimelinePaused)
                throw new InvalidOperationException("Tab did not switch cameras and return focus from the MV scrubber");
            Debug.Log("[MvFreeCameraProbe] PASS Tab with timeline focus");
        }
        finally
        {
            orbit.SetMvFreeFly(false);
            GUIUtility.keyboardControl = previousFocus;
        }
    }
}
