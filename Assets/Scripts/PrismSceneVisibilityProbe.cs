using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Opt-in, offscreen standalone-Player verification. No desktop capture or input.
[DefaultExecutionOrder(10000)] // The opt-in matrix probe reads the camera after OrbitCamera's late update.
public sealed partial class PrismSceneVisibilityProbe : MonoBehaviour
{
    Camera probeCamera; RenderTexture target; Texture2D readback;
    Color32[] pixels; double deadline;
    const int Width = 640, Height = 480;
    static readonly string[] SceneNames = {
        "bgmodel_0012.prefab", "bgmodel_0011.prefab", "bgmodel_0017.prefab",
        "bgmodel_0030.prefab", "bgmodel_0031.prefab", "bgmodel_0040.prefab", "bgmodel_0054.prefab",
        "stage_001702.prefab", "stage_001701.prefab"
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        var args = Environment.GetCommandLineArgs();
        if (!Application.isBatchMode || !args.Contains("-prismSceneVisibilityProbe") &&
            !args.Contains("-prismWholeStageCatalogProbe") && !args.Contains("-prismMvCameraProbe") &&
            !args.Contains("-prismSosVideoProbe") && !args.Contains("-prismStageVideoCatalogProbe") &&
            !args.Contains("-prismSosAlignmentProbe") && !args.Contains("-prismSosCostumeEyesProbe") &&
            !args.Contains("-prismSoloLiveProbe") && !args.Contains("-prismLiveCharactersProbe") &&
            !args.Contains("-prismLocalMvProbe") && !args.Contains("-prismHairRingProbe") &&
            !args.Contains("-prismMvExportProbe") && !args.Contains("-prismMvPacingProbe") && !args.Contains("-prismMvVideoProbe")) return;
        new GameObject("__SceneVisibilityProbe").AddComponent<PrismSceneVisibilityProbe>();
    }

    IEnumerator Start()
    {
        var mvExport = Environment.GetCommandLineArgs().Contains("-prismMvExportProbe");
        deadline = Time.realtimeSinceStartupAsDouble + (mvExport ? 1200d : 480d);
        Application.runInBackground = true; Application.targetFrameRate = 15; QualitySettings.vSyncCount = 0;
        AudioListener.volume = 0f;
        if (mvExport)
        {
            // Unity must schedule the exporter at the actual end of frame.
            yield return Verify();
            Application.Quit(0);
            yield break;
        }
        using var batch = new PrismCoroutineBatch(new[] { Verify() }, concurrency: 1);
        yield return batch.Run();
        if (batch.Error != null)
        {
            Debug.LogError("[SceneVisibilityPlayer] FAIL " + batch.Error);
            Application.Quit(1); yield break;
        }
        if (!Environment.GetCommandLineArgs().Any(arg => arg == "-prismMvCameraProbe" || arg == "-prismSosVideoProbe" ||
            arg == "-prismStageVideoCatalogProbe" || arg == "-prismSosAlignmentProbe" || arg == "-prismSosCostumeEyesProbe" ||
            arg == "-prismSoloLiveProbe" || arg == "-prismLiveCharactersProbe" || arg == "-prismLocalMvProbe" ||
            arg == "-prismHairRingProbe" || arg == "-prismMvExportProbe" || arg == "-prismMvPacingProbe" || arg == "-prismMvVideoProbe"))
            Debug.Log($"[SceneVisibilityPlayer] PASS actualPlayer=True scenes={SceneNames.Length} materialOnly=True pixelVisibility=True exactSceneBindings=True sceneLighting=True noDesktopControl=True");
        Application.Quit(0);
    }

    void Update()
    {
        if (deadline > 0 && Time.realtimeSinceStartupAsDouble > deadline)
        { Debug.LogError("[SceneVisibilityPlayer] FAIL timeout"); Application.Quit(2); }
    }

    IEnumerator Verify()
    {
        while (CharacterDatabase.Instance == null || !CharacterDatabase.Instance.IsLoaded || CharacterLoader.Instance == null) yield return null;
        var args = Environment.GetCommandLineArgs();
        var ui = FindFirstObjectByType<ViewerUI>();
        if (ui != null && !args.Contains("-prismSosCostumeEyesProbe") && !args.Contains("-prismLiveCharactersProbe") &&
            !args.Contains("-prismLivePerformer") && !args.Contains("-prismHairRingProbe") && !args.Contains("-prismMvPacingProbe") &&
            !args.Contains("-prismMvVideoProbe"))
            ui.enabled = false;
        probeCamera = Camera.main;
        if (probeCamera == null)
        {
            var go = new GameObject("OffscreenSceneVisibilityCamera"); go.tag = "MainCamera";
            probeCamera = go.AddComponent<Camera>();
        }
        var orbit = probeCamera.GetComponent<OrbitCamera>() ?? probeCamera.gameObject.AddComponent<OrbitCamera>();
        orbit.SkyboxEnabled = false;
        SetTargetSize(Width, Height);
        var shader = PrismShaderBootstrap.ScenePreviewShader;
        if (shader == null || !shader.isSupported || shader.name != "Prism/ScenePreview")
            throw new InvalidOperationException("Missing/unsupported scene preview shader in actual Player");
        var output = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PrismViewer_logs", "SceneVisibility_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(output);
        var loader = CharacterLoader.Instance;
        var mvVideoArg = Array.IndexOf(args, "-prismMvVideoProbe");
        if (mvVideoArg >= 0)
        {
            MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate += RenderMvRecordingProbe;
            try { yield return VerifyMvRecording(loader, ui, args[mvVideoArg + 1]); }
            finally { MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate -= RenderMvRecordingProbe; }
            yield break;
        }
        if (args.Contains("-prismMvPacingProbe"))
        {
            yield return VerifyMvPacing(loader, ui, args.Contains("-prismRequireSmoothMvClock"));
            yield break;
        }
        var mvExportArg = Array.IndexOf(args, "-prismMvExportProbe");
        if (mvExportArg >= 0)
        {
            yield return VerifyMvExport(loader, args[mvExportArg + 1], !args.Contains("-prismStaticMvExport"));
            yield break;
        }
        if (args.Contains("-prismHairRingProbe"))
        {
            yield return VerifyHairRing(loader, ui, output);
            yield break;
        }
        if (args.Contains("-prismLocalMvProbe"))
        {
            yield return VerifyLocalMv(loader, args, output);
            yield break;
        }
        if (args.Contains("-prismLiveCharactersProbe"))
        {
            yield return VerifyLiveCharacters(loader, ui, args);
            yield break;
        }
        if (args.Contains("-prismSoloLiveProbe"))
        {
            yield return VerifySoloLiveCatalog(loader, ui, args);
            yield break;
        }
        if (args.Contains("-prismSosCostumeEyesProbe"))
        {
            yield return VerifySosCostumeEyes(loader, ui, output, args);
            yield break;
        }
        if (args.Contains("-prismSosAlignmentProbe"))
        {
            yield return VerifySosAlignment(loader, output, args);
            yield break;
        }
        if (args.Contains("-prismSosVideoProbe") && args.Contains("-prismSosColorComparison"))
        {
            yield return CaptureSosColorComparison(loader);
            yield break;
        }
        if (args.Contains("-prismStageVideoCatalogProbe"))
        {
            yield return VerifyStageVideoCatalog(loader, args);
            yield break;
        }
        if (args.Contains("-prismMvCameraProbe") || args.Contains("-prismSosVideoProbe"))
        {
            Debug.Log("[MvCameraPlayer] Color space: " + QualitySettings.activeColorSpace);
            yield return VerifyMvCamera(loader, output);
            yield return VerifySosOpening(loader, output);
            if (args.Contains("-prismSosVideoProbe")) yield return VerifySosStageVideo(loader, output);
            yield break;
        }
        if (args.Contains("-prismWholeStageCatalogProbe"))
        {
            var stages = PrismAssembledStage.Catalog.Where(s => s.Available &&
                (!args.Contains("-prismPrefabsOnly") || !s.IsUnity) &&
                (!args.Contains("-prismUnityOnly") || s.IsUnity)).ToArray();
            var filter = Array.IndexOf(args, "-prismStageFilter");
            if (filter >= 0 && filter + 1 < args.Length)
            {
                var ids = args[filter + 1].Split(',').Select(s => "stage_" + s).ToHashSet(StringComparer.OrdinalIgnoreCase);
                stages = stages.Where(s => ids.Contains(s.Stage)).ToArray();
            }
            Check(stages.Length != 0, "The stage probe selected no scenes");
            var pass = 0;
            foreach (var stage in stages)
            {
                using var one = new PrismCoroutineBatch(new[] { VerifyAssembledStage(loader, output, stage, false) }, concurrency: 1);
                yield return one.Run();
                if (one.Error == null) pass++;
                else Debug.LogWarning($"[AssembledStagePlayer] NOT READY stage={stage.Stage} file={stage.File} bundle={stage.Bundle}: {one.Error.Message}");
                loader.ClearScene();
                yield return Resources.UnloadUnusedAssets();
            }
            Debug.Log($"[WholeStageCatalog] scanned={stages.Length} passed={pass} failed={stages.Length - pass}");
            yield break;
        }
        yield return VerifyStageSkyboxRouting(loader, orbit);
        var canonical = PrismAssembledStage.Catalog.Single(s => s.Bundle == PrismAssembledStage.Bundle);
        yield return VerifyAssembledStage(loader, output, canonical, true);
        foreach (var name in SceneNames)
        {
            var entry = CharacterDatabase.Instance.GetGameScenes().First(e => CharacterDatabase.GetSceneContainerPath(e).EndsWith(name, StringComparison.OrdinalIgnoreCase));
            loader.LoadScene(entry);
            while (loader.IsSceneLoadPending) yield return null;
            if (loader.SceneLoadState != PrismSceneLoadState.Loaded) throw new InvalidOperationException(loader.SceneLoadMessage);
            Check(loader.SceneLighting != null && loader.SceneLighting.Fill == null && loader.SceneLighting.Rim == null,
                "Default scene added synthetic lights: " + name);
            // The regression compares identical freeze-frames; normal Viewer
            // playback must not pause the stage's moving particle geometry.
            foreach (var system in loader.CurrentScene.GetComponentsInChildren<ParticleSystem>())
                system.Pause(false);
            var renderers = loader.CurrentScene.GetComponentsInChildren<Renderer>(true);
            var enabled = renderers.Select(r => r.enabled).ToArray();
            var visible = renderers.Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
            if (visible.Length == 0) throw new InvalidOperationException("No enabled scene geometry: " + name);
            var bounds = visible[0].bounds;
            foreach (var renderer in visible) bounds.Encapsulate(renderer.bounds);
            var bindings = loader.CurrentScene.GetComponent<PrismSceneMaterialBindings>();
            Check(bindings != null, "Missing original scene material bindings: " + name);
            var mats = visible.SelectMany(r => r.sharedMaterials).Where(m => m != null).ToArray();
            Debug.Log($"[SceneVisibilityPlayer] scene={name} active={visible.Length}/{renderers.Length} boundsCenter={bounds.center:F3} boundsSize={bounds.size:F3} camera={probeCamera.transform.position:F3} clips={probeCamera.nearClipPlane:F3}..{probeCamera.farClipPlane:F3} distance={orbit.distance:F3}");
            if (mats.Any(m => m.shader != shader))
                throw new InvalidOperationException("Unexpected scene material fallback: " + name);
            var textured = 0;
            foreach (var m in mats)
            {
                var authored = bindings.GetSource(m);
                var property = PrismSceneMaterialBindings.GetColorTextureProperty(authored);
                Material referenceCopy = null;
                try
                {
                    var reference = authored;
                    var color = PrismSceneMaterialBindings.GetColor(authored, property);
                    if (property == null)
                    {
                        // An unsupported source shader cannot enumerate
                        // its saved fields. Compare to a separate, untouched
                        // shader swap, never against the display material.
                        referenceCopy = new Material(authored) { shader = shader };
                        reference = referenceCopy;
                        property = "_MainTex";
                        color = reference.GetColor("_Color");
                    }
                    var candidate = reference.GetTexture(property) as Texture2D;
                    Check(m.mainTexture == candidate, "Wrong scene color texture: " + authored.name);
                    if (candidate == null) continue;
                    textured++;
                    Check(m.mainTextureScale == reference.GetTextureScale(property) &&
                          m.mainTextureOffset == reference.GetTextureOffset(property) &&
                          m.color == color, "Changed scene UV/color: " + authored.name);
                }
                finally { if (referenceCopy != null) Destroy(referenceCopy); }
            }
            var all = renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).ToArray();
            switch (name)
            {
                case "bgmodel_0012.prefab":
                    CheckMaterialMap(all, "M_BgModel_0012_Living_floor", "T_BgModel_0012_Living");
                    CheckMaterialMap(all, "M_BgModel_0012_Living_sofa_fabric", "T_BgModel_0012_Living");
                    CheckMaterialMap(all, "M_BgModel_0012_Pdesk_chair", "T_BgModel_0012_Pdesk");
                    CheckMaterialMap(all, "M_BgModel_0012_Corridor_wall", "T_BgModel_0012_Corridor");
                    break;
                case "bgmodel_0030.prefab":
                    CheckMaterialMap(all, "M_BgModel_0030_A", "M_BgModel_0030_A");
                    CheckMaterialMap(all, "M_BgModel_0030_B", "M_BgModel_0030_B");
                    break;
                case "bgmodel_0031.prefab":
                    CheckMaterialMap(all, "M_BgModel_0031_A", "BgModel_0031_A");
                    CheckMaterialMap(all, "M_BgModel_0031_B", "BgModel_0031_B");
                    break;
                case "bgmodel_0040.prefab":
                    CheckMaterialMap(all, "M_BgModel_0040", "T_BgModel_0040");
                    CheckMaterialMap(all, "M_BgModel_0040_cutoff", "T_BgModel_0040");
                    break;
                case "bgmodel_0054.prefab":
                    CheckMaterialMap(all, "BgModel_0054_01", "BgModel_0054_01");
                    CheckMaterialMap(all, "BgModel_0054_02", "BgModel_0054_02");
                    break;
            }
            foreach (var renderer in renderers) renderer.enabled = false;
            yield return null; yield return Capture();
            var background = pixels;
            for (var i = 0; i < renderers.Length; i++) renderers[i].enabled = enabled[i];
            yield return null; yield return Capture();
            var changed = pixels.Zip(background, (a, b) =>
                Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) > 12).Count(d => d);
            Check(changed >= 500 && textured > 0, "Textured scene not visible in framebuffer: " + name);
            File.WriteAllBytes(Path.Combine(output, name + "-material.png"), readback.EncodeToPNG());
            Debug.Log($"[SceneVisibilityPlayer] scene={name} changedPixels={changed}/{pixels.Length} texturedSlots={textured} shader={shader.name}");
        }
        yield return VerifyLightRouting(ui, loader);
    }

    IEnumerator VerifyAssembledStage(CharacterLoader loader, string output, PrismAssembledStage.Record expected, bool writeImage)
    {
        loader.LoadAssembledScene(expected);
        while (loader.IsSceneLoadPending) yield return null;
        Check(loader.SceneLoadState == PrismSceneLoadState.Loaded && loader.CurrentSceneBundleName == expected.Bundle,
            "Original assembled stage failed to load: " + loader.SceneLoadMessage);
        var stage = loader.CurrentScene;
        PrismAssembledStage.CheckHierarchy(stage, expected.Bundle, expected.Meshes);
        var externalSky = stage.transform.Find(PrismStageSky.GeometryName);
        if (expected.Stage == "stage_000800")
        {
            CheckSkyMesh(externalSky, "stage000800_sky01", true);
            CheckSkyMesh(externalSky, "stage000800_sky02", false);
        }
        else if (expected.Stage == "stage_001330")
            CheckSkyMesh(externalSky, "ms_Lv_123_Stage_SkyDome", true);
        else if (expected.Stage == "stage_001540")
        {
            CheckSkyMesh(externalSky, "Sky/midnight", true);
            CheckSkyMesh(externalSky, "Sky/night", false);
        }
        else Check(externalSky == null, "Sky geometry leaked into an unrelated stage");
        Check(loader.GetSceneExportRoot() == stage && stage.name.StartsWith("Scene_Stage_"),
            "Export did not receive the entire assembled stage");
        foreach (var system in stage.GetComponentsInChildren<ParticleSystem>())
            system.Pause(false);
        var renderers = stage.GetComponentsInChildren<Renderer>().Where(r => r.enabled).ToArray();
        Check(renderers.Length > 0, "Assembled stage did not enable visible geometry");
        var stageBounds = renderers[0].bounds;
        foreach (var renderer in renderers) stageBounds.Encapsulate(renderer.bounds);
        Debug.Log($"[AssembledStageCamera] {expected.Stage} center={stageBounds.center:F2} size={stageBounds.size:F2} eye={probeCamera.transform.position:F2} clips={probeCamera.nearClipPlane:F2}..{probeCamera.farClipPlane:F2} large={string.Join(" / ", renderers.OrderByDescending(r => r.bounds.size.sqrMagnitude).Take(4).Select(r => r.name + ":" + r.bounds.size.ToString("F1")))}");
        var slots = renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).ToArray();
        var textured = slots.Count(m => m.mainTexture != null);
        if (expected.Stage == "stage_000710")
        {
            var all = stage.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                .Where(m => m != null).ToArray();
            CheckMaterialMap(all, "M_Stage_000700_base_floor", "Stage_000700_base_col_01");
            CheckMaterialMap(all, "M_Stage_000700_base_op_01", "Stage_000700_base_col_01");
            Debug.Log($"[StageColorBindings] PASS stage={expected.Stage} bundle={expected.Bundle} floorAndBaseOriginal=True");
        }
        if (expected.Stage == "stage_001520")
            Check(textured > 0, "Stage 001520 loaded without its authored textures");
        if (expected.Bundle == PrismAssembledStage.Bundle)
        {
            Check(textured >= 750, "Original stage textures still missing: " + textured);
            foreach (var name in new[] { "M_comon_spotlightsA", "M_comon_spotlightsB", "M_Stage_001950_Main_op_floor01", "M_Stage_001950_op_floor_runway" })
                Check(slots.Any(m => m.name == name + "_ScenePreview" && m.mainTexture != null), "Authored texture lost: " + name);
            Check(slots.Any(m => m.name == "M_Stage_001950_addscroll_light01_ScenePreview" && m.renderQueue >= 3000 && m.GetInt("_SceneZWrite") == 0),
                "Light effect still draws as opaque geometry");
        }
        yield return Capture();
        var visible = pixels;
        foreach (var renderer in renderers) renderer.enabled = false;
        yield return Capture();
        var changed = pixels.Zip(visible, (a, b) =>
            Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) > 12).Count(d => d);
        foreach (var renderer in renderers) renderer.enabled = true;
        Check(changed >= 500, $"Assembled stage not visible in the framebuffer: {expected.File} ({changed} pixels)");
        if (writeImage)
        {
            yield return Capture();
            File.WriteAllBytes(Path.Combine(output, Path.GetFileNameWithoutExtension(expected.File) + "-assembled.png"), readback.EncodeToPNG());
        }
        var whitePixels = visible.Count(p => p.r >= 245 && p.g >= 245 && p.b >= 245);
        if (expected.Bundle == PrismAssembledStage.Bundle)
            Check(whitePixels < 19000, $"Large white patches remain on 001950 ({whitePixels} pixels)");
        Debug.Log($"[AssembledStagePlayer] PASS stage={expected.File} meshSlots={expected.Meshes} activeRenderers={renderers.Length} texturedSlots={textured} visiblePixels={changed} whitePixels={whitePixels} exportRootVerified=True");
        loader.ClearScene();
    }

    IEnumerator VerifyMvCamera(CharacterLoader loader, string output)
    {
        var standalone = PrismAssembledStage.Catalog.Single(s => s.Bundle == PrismMvStageCamera.SosPrefab);
        loader.LoadAssembledScene(standalone);
        while (loader.IsSceneLoadPending) yield return null;
        Check(loader.CurrentSceneBundleName == standalone.Bundle && loader.ActiveOriginalStageCamera == null,
            "Standalone stage did not initially keep free view");
        loader.ToggleSosStageCamera();
        Check(!loader.IsSceneLoadPending && loader.ActiveOriginalStageCamera == null,
            "Camera framed an empty subject before a character was loaded");
        var db = CharacterDatabase.Instance;
        var body = db.GetDresses("18").Single(e => e.BundleName == "4PBQ6N2OQQQSFAQSHWHIMHKRL4");
        var head = db.GetHeads("18").Single(e => e.BundleName == "6RSREOSPEZX7TUOQCQ3LDESBTU");
        var hair = db.GetHairs("18").Single(e => e.BundleName == "QF7QEF376O67RC5Y7BYMGWOVYA");
        yield return loader.PrefetchPartAsync(body);
        loader.LoadBody(body);
        yield return null;
        yield return loader.PrefetchPartAsync(head);
        loader.LoadHead(head);
        yield return null;
        yield return loader.PrefetchPartAsync(hair);
        loader.LoadHair(hair);
        Check(loader.CanUseSosStageCamera, "Character test fixture is incomplete");
        // Emulate the right-side panel reserving half the viewport while the
        // actual UI is disabled for this offscreen test.
        var previewCenter = typeof(ViewerUI).GetProperty(nameof(ViewerUI.PreviewCenterXNormalized));
        previewCenter.GetSetMethod(true).Invoke(null, new object[] { .25f });
        yield return null;
        Check(Mathf.Abs(probeCamera.projectionMatrix.m02 - .5f) < .001f, "Free camera no longer avoids the panel");
        loader.ToggleSosStageCamera();
        while (loader.IsSceneLoadPending) yield return null;
        yield return null;
        Check(loader.CurrentSceneBundleName == PrismMvStageCamera.SosBundle && loader.ActiveOriginalStageCamera != null,
            "Original camera route did not commit: " + loader.SceneLoadMessage);
        Check(!UnityEngine.SceneManagement.SceneManager.GetSceneByName("019_fuysos").isLoaded &&
            FindObjectsByType<Camera>(FindObjectsSortMode.None).Count(c => c.enabled) == 1, "Source scene or second camera leaked");
        Check(Vector3.Distance(probeCamera.transform.position, new Vector3(-.03472932f, 1.3121623f, 1.2219672f)) < 1e-4f &&
            Quaternion.Angle(probeCamera.transform.rotation, new Quaternion(0, -.99996096f, 0, .008835028f)) < .05f &&
            Mathf.Abs(probeCamera.fieldOfView - 35) < .01f && Mathf.Abs(probeCamera.nearClipPlane - .1f) < .001f &&
            Mathf.Abs(probeCamera.farClipPlane - 50) < .01f && probeCamera.cullingMask == 1073772545 &&
            !probeCamera.GetUniversalAdditionalCameraData().renderPostProcessing, "Camera pose, lens or normal-mode routing is wrong");
        Check(Mathf.Abs(probeCamera.projectionMatrix.m02) < .001f && Mathf.Abs(probeCamera.projectionMatrix.m12) < .001f,
            "The UI shifted the stage camera projection");
        var standby = loader.CurrentScene.transform.Find(PrismSosStageScreen.StandbyScreenPath);
        Check(standby != null && standby.gameObject.activeInHierarchy &&
            !loader.CurrentScene.transform.Find(PrismSosStageScreen.OpeningScreenPath).gameObject.activeSelf &&
            standby.GetComponent<Renderer>().sharedMaterial.mainTexture?.name == PrismSosStageScreen.StandbyTexture,
            "Waiting SOS scene did not use its original stage texture");
        CaptureFrame();
        var idleFrame = pixels;
        File.WriteAllBytes(Path.Combine(output, "sos-standby-screen.png"), readback.EncodeToPNG());
        standby.gameObject.SetActive(false);
        CaptureFrame();
        var idleDifference = idleFrame.Zip(pixels, (a, b) =>
            Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b)).Count(d => d > 30);
        Check(idleDifference >= 10000, "Waiting screen was not visible in the framebuffer: " + idleDifference);
        // Measure the character-oriented checks against their original
        // background fixture, separately from the idle screen contrast.
        PrismSoftOverlayPreview.ProbeWeight = 0;
        yield return Capture();
        var without = pixels;
        File.WriteAllBytes(Path.Combine(output, "sos-original-camera-control.png"), readback.EncodeToPNG());
        PrismSoftOverlayPreview.ProbeWeight = null;
        yield return Capture();
        File.WriteAllBytes(Path.Combine(output, "sos-original-camera.png"), readback.EncodeToPNG());
        var difference = pixels.Zip(without, (a, b) => Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) > 5).Count(b => b);
        var faceUpper = 0;
        var faceLower = 0;
        for (var y = 0; y < Height; y++)
            for (var x = Width / 2 - 100; x < Width / 2 + 100; x++)
            {
                var p = pixels[y * Width + x];
                if (p.r <= 145 || p.r <= p.b + 16 || p.r <= p.g + 5) continue;
                if (y >= Height / 2) faceUpper++; else faceLower++;
            }
        Check(faceUpper > 1000 && faceUpper > faceLower * 1.4f,
            $"Winter character appears upside down or outside her expected framing: {faceUpper}/{faceLower}");
        Check(PrismSoftOverlayPreview.LastCompositeFrame >= Time.frameCount - 2 &&
            RecoveredPrismRendererFeature.LastPrePostCompositeFrame >= Time.frameCount - 2 && difference > 500,
            $"SoftOverlay did not measurably change the original camera framebuffer: {difference}; " +
            $"colors={pixels.Distinct().Count()}, composite={PrismSoftOverlayPreview.LastCompositeFrame}, frame={Time.frameCount}, path={output}");
        standby.gameObject.SetActive(true);
        loader.ToggleSosStageCamera();
        yield return null;
        yield return Capture();
        Check(loader.ActiveOriginalStageCamera == null && probeCamera.farClipPlane >= 500 &&
            Mathf.Abs(probeCamera.projectionMatrix.m02 - .5f) < .001f &&
            PrismSoftOverlayPreview.LastCompositeFrame < Time.frameCount - 1, "Free view retained the original camera or post-process");
        var freePosition = probeCamera.transform.position;
        loader.ToggleSosStageCamera();
        yield return null;
        yield return Capture();
        loader.ToggleSosStageCamera();
        yield return null;
        Check((probeCamera.transform.position - freePosition).sqrMagnitude < 1e-6f, "Toggling the camera lost the prior free viewpoint");
        loader.ToggleSosStageCamera();
        yield return null;
        loader.LoadAssembledScene(standalone);
        while (loader.IsSceneLoadPending) yield return null;
        yield return Capture();
        Check(loader.CurrentSceneBundleName == standalone.Bundle && loader.ActiveOriginalStageCamera == null &&
            PrismSoftOverlayPreview.LastCompositeFrame < Time.frameCount - 1, "Effects leaked into another stage selection");
        loader.ClearScene();
        Debug.Log($"[MvCameraPlayer] PASS exactSourcePose=True centeredWithPanel=True uprightCharacter=True soleCamera=True softOverlayPixels={difference} idleScreenPixels={idleDifference} retainedFreeView=True noSceneLeak=True");
    }

    IEnumerator VerifySosOpening(CharacterLoader loader, string output)
    {
        var manager = BundleManager.Instance;
        var motion = PrismSosOpeningMotion.Read(manager.EffectiveBundleRoot, manager.gameInstallRoot);
        var eyelids = PrismSosExpressions.Read(manager.EffectiveBundleRoot, manager.gameInstallRoot);
        Check(eyelids.Count == 163 &&
            Mathf.Abs(eyelids.Evaluate(309d / 60d).x - .3f) < .0001f &&
            Mathf.Abs(eyelids.Evaluate(315d / 60d).x - .8f) < .0001f &&
            Mathf.Abs(eyelids.Evaluate(341.5d / 60d).y - .5f) < .0001f &&
            eyelids.Evaluate(345d / 60d) == Vector4.zero &&
            Mathf.Abs(eyelids.Evaluate(4560d / 60d).z - 1f) < .0001f &&
            Mathf.Abs(eyelids.Evaluate(5200d / 60d).y - 1f) < .0001f,
            "Authored blink ramps, reopening or long-wink holds do not match the source");
        var first = motion.Evaluate(0);
        Check(Vector3.Distance(first.Position, new Vector3(.12331123f, .67094666f, 7.30536318f)) < .0001f &&
            Quaternion.Angle(first.Rotation, Quaternion.Euler(355.6286f, 180.91357f, 0f)) < .05f &&
            Mathf.Abs(first.FieldOfView - 33.19054f) < .001f,
            "Opening pose did not use the authored first key and the Drone yaw basis");
        try
        {
            motion.Evaluate(PrismSosOpeningMotion.CutTime);
            throw new InvalidOperationException("Opening evaluator accepted the unsupported following cut");
        }
        catch (ArgumentOutOfRangeException) { }
        Check(loader.CanUseSosOpening, "Winter test fixture cannot use the opening preview");
        loader.ToggleSosOpening();
        while (loader.IsSosOpeningPending) yield return null;
        yield return null;
        Check(loader.IsSosOpeningActive && loader.CurrentSceneBundleName == PrismMvStageCamera.SosBundle &&
            AnimationPlayer.Instance.CurrentClip.name == PrismSosOpeningMotion.Clip,
            "Opening camera/body failed to start together: " + loader.SosOpeningStatus);
        var screen = loader.CurrentScene.transform.Find(PrismSosStageScreen.OpeningScreenPath);
        var standby = loader.CurrentScene.transform.Find(PrismSosStageScreen.StandbyScreenPath);
        Check(screen != null && screen.gameObject.activeInHierarchy &&
            standby != null && !standby.gameObject.activeSelf &&
            screen.GetComponent<Renderer>().sharedMaterial.shader.name == PrismSosStageScreen.OpeningShader &&
            screen.GetComponent<Renderer>().sharedMaterial.renderQueue == 2110 &&
            !screen.parent.Find("MONITOR_Movie_A").gameObject.activeSelf &&
            !screen.parent.Find("MONITOR_Movie_B").gameObject.activeSelf,
            "Opening activation did not use the authored non-video screen");
        var animator = loader.CurrentModel.GetComponent<Animator>();
        var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        Check(hips != null, "Opening body motion has no hips bone");
        var initialHips = hips.position;
        var initialHipsRotation = hips.rotation;
        while (loader.IsSosOpeningActive && loader.SosOpeningSeconds < 1.5d) yield return null;
        var seconds = loader.SosOpeningSeconds;
        Check(seconds >= 1.5d && seconds < PrismSosOpeningMotion.LastTime, "Body clock did not advance on the opening");
        var current = motion.Evaluate(seconds);
        Check(Vector3.Distance(probeCamera.transform.position, current.Position) < .0001f &&
            Quaternion.Angle(probeCamera.transform.rotation, current.Rotation) < .05f &&
            Mathf.Abs(probeCamera.fieldOfView - current.FieldOfView) < .001f &&
            Mathf.Abs(probeCamera.projectionMatrix.m02) < .001f,
            "Camera did not sample the exact body clock in the same frame");
        Check(Vector3.Distance(first.Position, current.Position) > .1f &&
            (Vector3.Distance(hips.position, initialHips) > .005f || Quaternion.Angle(hips.rotation, initialHipsRotation) > 2f),
            "Opening camera or character did not move");
        yield return Capture();
        File.WriteAllBytes(Path.Combine(output, "sos-opening-motion.png"), readback.EncodeToPNG());
        var ledPanels = loader.CurrentScene.transform.Find(PrismSosStageScreen.DotGroupPath)
            .GetComponentsInChildren<MeshRenderer>();
        Check(ledPanels.Length == 4 && ledPanels.All(panel => panel.sharedMaterial.shader.name == PrismSosStageScreen.DotShaderName &&
            panel.sharedMaterial.GetTexture("_LightTex").name == PrismSosStageScreen.DotMaskName &&
            panel.sharedMaterial.renderQueue == 2120),
            "Opening LED reflectors did not retain the original two-texture shader");
        var withDots = pixels;
        foreach (var r in ledPanels) r.enabled = false;
        CaptureFrame();
        File.WriteAllBytes(Path.Combine(output, "sos-opening-without-LED.png"), readback.EncodeToPNG());
        foreach (var r in ledPanels) r.enabled = true;
        var ledPixels = pixels.Zip(withDots, (a, b) => Math.Abs(a.r-b.r) + Math.Abs(a.g-b.g) + Math.Abs(a.b-b.b) > 4)
            .Count(changed => changed);
        Check(ledPixels > 500, "Opening LED panels were occluded by the base panel: " + ledPixels);
        var spots = loader.CurrentScene.transform.Find(PrismSosSpotlights.RootName);
        var originalSpot = spots.Find(PrismSosSpotlights.Opening);
        var repriseSpot = spots.Find(PrismSosSpotlights.Reprise);
        Check(originalSpot.gameObject.activeInHierarchy && !repriseSpot.gameObject.activeSelf,
            "The original first spotlight cue did not activate");
        var spotRenderers = originalSpot.GetComponentsInChildren<ParticleSystemRenderer>()
            .Where(r => r.enabled).ToArray();
        var liveParts = spotRenderers.Count(r => r.GetComponent<ParticleSystem>().particleCount > 0);
        var withSpot = withDots;
        foreach (var r in spotRenderers) r.enabled = false;
        CaptureFrame();
        File.WriteAllBytes(Path.Combine(output, "sos-opening-without-spotlight.png"), readback.EncodeToPNG());
        foreach (var r in spotRenderers) r.enabled = true;
        var spotlightPixels = pixels.Zip(withSpot, (a, b) => Math.Abs(a.r-b.r) + Math.Abs(a.g-b.g) + Math.Abs(a.b-b.b) > 10)
            .Count(changed => changed);
        Check(liveParts > 0 && spotlightPixels > 100, $"Original spotlight was not drawn: particle layers {liveParts}, pixels {spotlightPixels}");
        Check(PrismSoftOverlayPreview.LastCompositeFrame >= Time.frameCount - 2, "Opening lost the normal profile's SoftOverlay");
        while (loader.IsSosOpeningActive && loader.SosOpeningSeconds < PrismSosOpeningMotion.LastTime) yield return null;
        var held = loader.SosOpeningSeconds;
        var heldPosition = probeCamera.transform.position;
        for (int i = 0; i < 3; i++) yield return null;
        Check(loader.IsSosOpeningActive && held == PrismSosOpeningMotion.LastTime &&
            loader.SosOpeningSeconds == held && (probeCamera.transform.position - heldPosition).sqrMagnitude < .000001f,
            "Opening crossed frame 280 or looped the unsupported cut");
        CaptureFrame();
        File.WriteAllBytes(Path.Combine(output, "sos-opening-only-held-279.png"), readback.EncodeToPNG());
        var withScreen = pixels;
        var screenRenderer = screen.GetComponent<Renderer>();
        screenRenderer.enabled = false;
        CaptureFrame();
        screenRenderer.enabled = true;
        // Compare the upper side panels, away from the character and floor.
        // Isolate the large backdrop rather than the foreground spotlight.
        var screenDelta = 0;
        for (var y = Height / 2; y < Height - 20; y++)
            for (var x = 20; x < Width - 20; x++)
            {
                if (Math.Abs(x - Width / 2) < 95) continue;
                var a = withScreen[y * Width + x];
                var b = pixels[y * Width + x];
                if (Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) > 3)
                    screenDelta++;
            }
        if (screenDelta < 60000)
        {
            File.WriteAllBytes(Path.Combine(output, "sos-screen-off.png"), readback.EncodeToPNG());
            CaptureFrame();
            File.WriteAllBytes(Path.Combine(output, "sos-screen-on.png"), readback.EncodeToPNG());
            var stageRenderers = loader.CurrentScene.GetComponentsInChildren<Renderer>(false)
                .Where(r => r != screenRenderer && r.enabled).ToArray();
            foreach (var r in stageRenderers) r.enabled = false;
            CaptureFrame();
            File.WriteAllBytes(Path.Combine(output, "sos-screen-isolated.png"), readback.EncodeToPNG());
            foreach (var r in stageRenderers) r.enabled = true;
            var m = screenRenderer.sharedMaterial;
            Debug.Log($"[SosOpeningScreen] bounds={screenRenderer.bounds} queue={m.renderQueue} tint={m.color} cull={m.GetInt("_Cull")} depth={m.GetInt("_ZWriteMode")} src={m.GetInt("_BlendSrc")} dst={m.GetInt("_BlendDst")} output={output}");
        }
        Check(screenDelta >= 60000, "Authored screen did not fill the expected backdrop region: " + screenDelta);
        loader.ToggleSosOpening();
        yield return null;
        Check(!loader.IsSosOpeningActive && !AnimationPlayer.Instance.IsPreviewActive &&
            loader.ActiveOriginalStageCamera == null && probeCamera.farClipPlane >= 500 &&
            !screen.gameObject.activeSelf && standby.gameObject.activeInHierarchy &&
            !originalSpot.gameObject.activeSelf && !repriseSpot.gameObject.activeSelf,
            "Closing the opening did not release its animation or return the free camera");
        loader.ClearScene();
        Debug.Log($"[SosOpeningPlayer] PASS directGameLz4=True firstPose=True bodyTime={seconds:F3} heldAtFrame=279 screenPixels={screenDelta} ledPixels={ledPixels} spotlightLayers={liveParts} spotlightPixels={spotlightPixels} freeViewRestored=True");
    }

    IEnumerator VerifyStageVideoCatalog(CharacterLoader loader, string[] args)
    {
        var records = PrismStageVideoCatalog.Rows.Where(stage => stage.Available).ToArray();
        Check(records.Length > 25, "Expected at least 26 converted local MV timelines");
        var all = args.Contains("-prismAllVideoStages");
        var choices = Array.IndexOf(args, "-prismVideoStages");
        var names = all ? records.Select(s => Path.GetFileName(s.address)).ToArray() :
            choices >= 0 && choices + 1 < args.Length ? args[choices + 1].Split(',') :
            new[] { "033_plasum.unity", "036_shineg.unity", "170_ineedy.unity", "173_aiknow.unity", "184_ringrr.unity", "127_snowfm.unity" };
        foreach (var stage in records)
        {
            Check(PrismAssembledStage.Catalog.Any(row => row.Bundle == stage.bundle && row.Available), "Missing MV in assembled list: " + stage.address);
            foreach (var clip in stage.clips)
                Check(File.Exists(PrismStageVideoCatalog.MediaFile(clip)), "Missing converted video for " + clip.title);
        }
        var passed = 0;
        var failures = new List<string>();
        foreach (var name in names)
        {
            using var one = new PrismCoroutineBatch(new[] { VerifyStageVideo(loader, records, name, !all) }, concurrency: 1);
            yield return one.Run();
            if (one.Error == null) passed++;
            else
            {
                failures.Add(name);
                Debug.LogWarning($"[StageVideoCatalogPlayer] {name} FAILED {one.Error.Message}");
            }
            loader.ClearScene();
            yield return Resources.UnloadUnusedAssets();
        }
        Check(failures.Count == 0, $"{passed}/{names.Length} MV stages played native video. Failed: {string.Join(", ", failures)}");
        Debug.Log($"[StageVideoCatalogPlayer] PASS available={records.Length} runtimeStages={passed} packagedClips={records.Sum(s => s.clips.Length)}");
    }

    IEnumerator VerifyStageVideo(CharacterLoader loader, PrismStageVideoCatalog.Stage[] records, string name, bool verifyLoop)
    {
        var stage = records.Single(row => string.Equals(Path.GetFileName(row.address), name, StringComparison.OrdinalIgnoreCase));
        var entry = PrismAssembledStage.Catalog.Single(r => r.Bundle == stage.bundle);
        loader.LoadAssembledScene(entry);
        while (loader.IsSceneLoadPending) yield return null;
        Check(loader.CurrentSceneBundleName == stage.bundle, "Stage failed to load: " + name + ": " + loader.SceneLoadMessage);
        var seconds = stage.clips.Min(c => c.start) + .4d;
        loader.ToggleStageVideo();
        var timeout = Time.realtimeSinceStartupAsDouble + seconds + 20;
        while (loader.IsStageVideoPlaying && (loader.StageVideoSeconds < seconds || loader.StageVideoVisibleScreens == 0) &&
               Time.realtimeSinceStartupAsDouble < timeout) yield return null;
        var expected = stage.clips.Where(c => c.start <= seconds && c.end > seconds).ToArray();
        Check(loader.IsStageVideoPlaying && loader.StageVideoVisibleScreens == expected.Length && expected.Length > 0,
            $"Video surfaces {loader.StageVideoVisibleScreens}/{expected.Length}: {loader.StageVideoStatus}");
        var ready = loader.CurrentScene.GetComponentsInChildren<UnityEngine.Video.VideoPlayer>(true)
            .Where(player => player.isPrepared && player.frame >= 0 && player.texture != null).ToArray();
        Check(ready.Length == expected.Length, "Native decoder hasn't produced actual frames");
        foreach (var clip in expected)
        {
            var renderer = PrismStageVideoSession.FindUnique(loader.CurrentScene.transform, clip.path).GetComponent<Renderer>();
            Check(renderer.gameObject.activeInHierarchy && renderer.enabled &&
                ready.Any(vp => vp.texture == renderer.sharedMaterial.mainTexture), "Original screen not rendering decoded video: " + clip.path);
        }
        if (verifyLoop && name == "170_ineedy.unity")
        {
            var clip = stage.clips[0];
            var loopDuration = clip.frames / (double)clip.fps;
            while (loader.IsStageVideoPlaying && loader.StageVideoSeconds < loopDuration + .6d) yield return null;
            Check(loader.StageVideoVisibleScreens == expected.Length && ready.All(player => player.frame > 0 && player.frame < 60),
                "Two native screens failed through the first looping boundary");
        }
        var frames = string.Join(",", ready.Select(p => p.frame));
        loader.ToggleStageVideo();
        Check(!loader.IsStageVideoPlaying && ready.All(player => player == null || !player.isPlaying && !player.enabled),
            "A session video decoder is still running after stop");
        var stageRoot = loader.CurrentScene.transform;
        var lastFrame = Time.frameCount + 3;
        while (stageRoot.Find(PrismStageVideoSession.DecoderHostName) != null && Time.frameCount < lastFrame)
            yield return null;
        Check(stageRoot.Find(PrismStageVideoSession.DecoderHostName) == null,
            "Scene retains the session decoder hierarchy after three frames");
        Debug.Log($"[StageVideoCatalogPlayer] {name} PASS screens={expected.Length} external={stage.external?.Length ?? 0} frames={frames}");
    }

    IEnumerator VerifyMvExport(CharacterLoader loader, string output, bool animate)
    {
        yield return LoadSosReferenceCostume(loader);
        Check(!FbxExporter.ShouldExportAnimation(loader.CurrentModel), "Idle character selected an animation export");
        loader.ToggleSosStageVideo();
        var startupDeadline = Time.realtimeSinceStartupAsDouble + 45d;
        while (loader.IsSosVideoMode && !loader.CanExportCatalogMv && Time.realtimeSinceStartupAsDouble < startupDeadline)
            yield return null;
        Check(loader.CanExportCatalogMv, loader.SosVideoStatus);
        Check(FbxExporter.ShouldExportAnimation(loader.CurrentModel) == FbxExporter.IncludeAnimation,
            "Playing an action did not honor the export preference");
        if (Environment.GetCommandLineArgs().Contains("-prismMvExportReference"))
        {
            yield return CaptureMvExportReference(loader, output);
            yield break;
        }
        if (Environment.GetCommandLineArgs().Contains("-prismMvCameraSettingsProbe"))
            yield return VerifyMvCameraSettings(loader);
        var routine = FbxExporter.ExportCatalogMvRoutine(loader, animate, output);
        using var export = (IDisposable)routine;
        while (routine.MoveNext()) yield return routine.Current;
        Check(File.Exists(FbxExporter.LastOutputPath), FbxExporter.LastStatus);
        Check(loader.IsSosVideoMode && loader.SosTimelineReady, "MV preview was lost during export");
        Debug.Log("[PrismMvExport] PASS " + FbxExporter.LastOutputPath);
    }

    IEnumerator VerifyMvCameraSettings(CharacterLoader loader)
    {
        Check(!PrismMvCameraSettings.TryCreate(0, 1920, 50f, out _) &&
              !PrismMvCameraSettings.TryCreate(1080, 1920, float.NaN, out _), "Invalid MV camera inputs accepted");
        loader.ToggleSosTimelinePause();
        yield return null;
        yield return null;
        var camera = Camera.main;
        var originalFov = camera.fieldOfView;
        var position = camera.transform.position;
        var rotation = camera.transform.rotation;
        Check(PrismMvCameraSettings.TryCreate(1080, 1920, 50f, out var portrait), "Valid portrait camera rejected");
        const float focal = 50f;
        var expectedFov = 2f * Mathf.Atan(36f * 1920 / 1080 / (2f * focal)) * Mathf.Rad2Deg;
        loader.MvCameraSettings = portrait;
        yield return null;
        yield return null;
        Check(Mathf.Abs(camera.fieldOfView - expectedFov) < .001f &&
              Vector3.Distance(position, camera.transform.position) < 1e-4f &&
              Quaternion.Angle(rotation, camera.transform.rotation) < .01f, "Lens override changed the MV camera trajectory");
        var projection = camera.projectionMatrix;
        Check(Mathf.Abs(camera.aspect - portrait.Aspect) < .0001f &&
              camera.targetTexture.width == 1080 && camera.targetTexture.height == 1920 &&
              Mathf.Abs(projection.m11 - (2f * focal * portrait.Aspect / 36f)) < .0001f,
            "Portrait preview projection differs from the export gate");

        Check(PrismMvCameraSettings.TryCreate(2560, 960, 0f, out var wide), "Valid wide camera rejected");
        loader.MvCameraSettings = wide;
        yield return null;
        yield return null;
        var wideGate = camera.GetComponent<OrbitCamera>().MvDisplayFrame;
        Check(wideGate is { } display && display.height < Screen.height &&
              Mathf.Abs(display.width / display.height - wide.Aspect) < .001f &&
              Mathf.Abs(camera.fieldOfView - originalFov) < .001f,
            "Wide preview lost the authored focal length");

        loader.MvCameraSettings = default;
        yield return null;
        yield return null;
        Check(Mathf.Abs(camera.fieldOfView - originalFov) < .001f &&
              Mathf.Abs(camera.projectionMatrix.m11 - 1f / Mathf.Tan(originalFov * Mathf.Deg2Rad * .5f)) < .001f,
            "Restoring the original camera left a custom projection");
        loader.MvCameraSettings = portrait;
        yield return null;
        yield return null;
        Debug.Log("[PrismMvCameraSettings] PASS 1080x1920 50 mm; 2560x960 authored zoom; reset");
    }

    IEnumerator CaptureMvExportReference(CharacterLoader loader, string output)
    {
        Directory.CreateDirectory(output);
        SetTargetSize(640, 360);
        var stage = loader.CurrentScene.transform;
        var nodes = stage.GetComponentsInChildren<MeshFilter>(true)
            .Where(mesh => mesh.name is "Base_Aircon_mesh_op" or "Base_BigSpeakerL_mesh_op" or
                "Base_Desk_mesh_op" or "MONITOR_Movie_A" or "MONITOR_Movie_B" or "MONITOR_Other").ToArray();
        foreach (var mesh in nodes)
            Debug.Log($"[MvExportReference] mesh={mesh.name} position={mesh.transform.position:F7} center={mesh.GetComponent<Renderer>().bounds.center:F7}");
        foreach (var name in new[] { PrismSosStageScreen.OpeningScreenPath, PrismSosStageScreen.DotGroupPath + "/Base_ScreenDot_wallC_mesh_op" })
        {
            var material = stage.Find(name).GetComponent<Renderer>().sharedMaterial;
            var shader = material.shader;
            for (var i = 0; i < shader.GetPropertyCount(); i++)
            {
                var property = shader.GetPropertyName(i);
                var value = shader.GetPropertyType(i) switch
                {
                    ShaderPropertyType.Color => material.GetColor(property).ToString("F5"),
                    ShaderPropertyType.Vector => material.GetVector(property).ToString("F5"),
                    ShaderPropertyType.Texture => material.GetTexture(property)?.name + " scale=" + material.GetTextureScale(property),
                    _ => material.GetFloat(property).ToString("F5")
                };
                Debug.Log($"[MvExportReference] material={material.name} {property}={value}");
            }
        }
        foreach (var frame in new[] { 0, 115, 174, 245, 548, 585, 670, 960, 1900, 2020, 2490, 3675, 3800, 3952 })
        {
            var seconds = frame / 30d;
            Check(loader.SeekSosTimeline(seconds, false), "Could not seek to " + frame);
            var timeout = Time.realtimeSinceStartupAsDouble + 15d;
            while (loader.SosTimelineVideoPending && Time.realtimeSinceStartupAsDouble < timeout) yield return null;
            Check(!loader.SosTimelineVideoPending, "Preview screen not synchronized at " + frame);
            yield return new WaitForEndOfFrame();
            Debug.Log($"[MvExportReference] frame={frame} cut={loader.SosCameraIndex} position={probeCamera.transform.position:F7} " +
                $"right={probeCamera.transform.right:F7} up={probeCamera.transform.up:F7} forward={probeCamera.transform.forward:F7} " +
                $"fov={probeCamera.fieldOfView:F7} video={loader.SosVideoDisplayedFrame}");
            CaptureFrame();
            File.WriteAllBytes(Path.Combine(output, $"unity-{frame:D4}.png"), readback.EncodeToPNG());
        }
        Debug.Log("[MvExportReference] PASS " + output);
    }

    IEnumerator VerifySosStageVideo(CharacterLoader loader, string output)
    {
        var referenceCostume = Environment.GetCommandLineArgs().Contains("-prismSosReferenceFrame");
        var nativePostReference = Environment.GetCommandLineArgs().Contains("-prismSosPostReference");
        if (nativePostReference) SetTargetSize(1280, 720);
        if (referenceCostume) yield return LoadSosReferenceCostume(loader);
        // Every exact boundary, including the native 3-second non-looping out clip.
        var boundaries = new[] { (548, 1), (668, 2), (1896, 1), (1926, 0), (2310, 1),
            (2430, 2), (3615, 1), (3705, 0) };
        var preceding = 0;
        foreach (var (frame, surface) in boundaries)
        {
            var cut = frame / 30d;
            Check((int)PrismSosStageVideo.GetSurface(cut - .00001) == preceding &&
                (int)PrismSosStageVideo.GetSurface(cut) == surface, "Wrong screen at cut " + frame);
            preceding = surface;
        }

        var record = PrismAssembledStage.Catalog.Single(s => s.Bundle == PrismMvStageCamera.SosBundle && s.Available);
        if (Environment.GetCommandLineArgs().Contains("-prismSceneModelProbe"))
            yield return VerifySceneModels(loader, record);
        loader.LoadAssembledScene(record);
        while (loader.IsSceneLoadPending) yield return null;
        Check(loader.CurrentSceneBundleName == PrismMvStageCamera.SosBundle, loader.SceneLoadMessage);
        yield return null;
        var originalClearFlags = probeCamera.clearFlags;
        var originalBackground = probeCamera.backgroundColor;
        var originalSun = RenderSettings.sun;
        var originalAmbientMode = RenderSettings.ambientMode;
        var originalAmbient = RenderSettings.ambientSkyColor;
        var originalPersonal = RecoveredPrismShaderGlobals.GetPersonalLight(3);
        loader.ToggleSosStageVideo();
        var startupDeadline = Time.realtimeSinceStartupAsDouble + 30d;
        while (loader.IsSosVideoMode && loader.SosVideoSeconds < .5d &&
            Time.realtimeSinceStartupAsDouble < startupDeadline) yield return null;
        Check(loader.IsSosVideoMode && loader.SosVideoSeconds >= .5d,
            "The native video and character failed to start: " + loader.SosVideoStatus);
        Check(AnimationPlayer.Instance.HasAuthoredSosEyelids && loader.CurrentFaceAnimator != null,
            "SOS MV started without the original eyelid channel");
        var stage = loader.CurrentScene.transform;
        var standby = stage.Find(PrismSosStageScreen.StandbyScreenPath).gameObject;
        var opening = stage.Find(PrismSosStageScreen.OpeningScreenPath).gameObject;
        var a = stage.Find(PrismSosStageScreen.MovieAPath).GetComponent<Renderer>();
        var b = stage.Find(PrismSosStageScreen.MovieBPath).GetComponent<Renderer>();
        Check(opening.activeInHierarchy && !standby.activeSelf && !a.gameObject.activeSelf && !b.gameObject.activeSelf,
            "Video mode did not respect original opening activation");
        Check(loader.ActiveOriginalStageCamera != null && loader.SosCameraCount == 57 && loader.SosCameraIndex == 0,
            "SOS MV did not start with the authored 57-cut track");
        Check(probeCamera.clearFlags == CameraClearFlags.SolidColor &&
            probeCamera.backgroundColor == loader.ActiveOriginalStageCamera.BackgroundColor,
            "SOS MV did not use the original camera's clear color");
        Check(loader.DescribeSosVideo().Contains("秒后播放视频"), "Intro HUD did not explain when video will start");
        var openingPosition = probeCamera.transform.position;
        while (loader.IsSosVideoMode && loader.SosVideoSeconds < 5d) yield return null;
        Check(loader.IsSosVideoMode && loader.SosCameraIndex == 1 &&
            Vector3.Distance(probeCamera.transform.position, openingPosition) > 1f && opening.activeInHierarchy,
            "Original cut 2 did not run while the non-video screen was active: " + loader.SosVideoStatus);
        var neck = loader.CurrentModel.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Neck);
        var projected = probeCamera.WorldToViewportPoint(neck.position);
        Check(projected.z > 0 && projected.x > 0 && projected.x < 1 && projected.y > 0 && projected.y < 1,
            "Second cut lost the original performer framing: " + projected);
        var key = stage.Find("Directional Light").GetComponent<Light>();
        var ambient = RenderSettings.ambientSkyColor;
        var personal = RecoveredPrismShaderGlobals.GetPersonalLight(3);
        Check(RenderSettings.sun == key && Mathf.Abs(key.intensity - .5f) < .001f &&
            Mathf.Abs(key.color.g - 115f / 255f) < .001f &&
            Quaternion.Angle(key.transform.localRotation, Quaternion.Euler(140f, 0f, 0f)) < .05f &&
            Mathf.Abs(ambient.b - 55f / 255f) < .001f &&
            Mathf.Abs(personal.r - 215f / 255f) < .001f,
            $"Second cut did not read the original normal-camera lighting tracks: key={key.color}/{key.intensity} ambient={ambient} personal={personal}");
        while (loader.IsSosVideoMode && loader.SosVideoSeconds < 5.8d) yield return null;
        Check(loader.SosCameraIndex == 1, "The 5.8-second reference did not use cut 2");
        CaptureFrame();
        Check(PrismSoftOverlayPreview.LastSosSmaaFrame == Time.frameCount &&
            PrismSoftOverlayPreview.LastSosCompositeFrame == Time.frameCount,
            "SOS player did not run SMAA and then the original-camera SoftOverlay route");
        if (nativePostReference)
            Check(PrismSoftOverlayPreview.LastSosBlurSize == new Vector2Int(320, 180) &&
                PrismSoftOverlayPreview.LastLevelCount == 2, "The 720p final overlay did not bind the native 320x180 level");
        Debug.Log($"[SosPostPlayer] main={target.width}x{target.height} blur={PrismSoftOverlayPreview.LastSosBlurSize} smaa=True levels={PrismSoftOverlayPreview.LastLevelCount}");
        File.WriteAllBytes(Path.Combine(output, "sos-opening-cut-2-5.8s.png"), readback.EncodeToPNG());
        if (referenceCostume)
        {
            while (loader.IsSosVideoMode && loader.SosVideoSeconds < 6.5d) yield return null;
            Check(loader.SosCameraIndex == 1, "The game screenshot reference must use cut 2");
            var spots = stage.Find(PrismSosSpotlights.RootName).Find(PrismSosSpotlights.Opening);
            var renderers = spots.GetComponentsInChildren<ParticleSystemRenderer>().Where(r => r.enabled).ToArray();
            CaptureFrame();
            var original = pixels;
            File.WriteAllBytes(Path.Combine(output, "sos-reference-6.5s.png"), readback.EncodeToPNG());
            if (Environment.GetCommandLineArgs().Contains("-prismCaptureSosRenderDoc"))
            {
                var backend = SystemInfo.graphicsDeviceType;
                using var rdoc = new PrismRenderDocFrameProbe(target.GetNativeTexturePtr(), backend);
                rdoc.Capture(Path.Combine(output, "sos-native-spotlights"), CaptureFrame);
                var cones = renderers.Where(r => r.name is "PTL_Spot" or "PTL_Spot_Sub" or "PTL_Spot_Sub_TwoSide").ToArray();
                Check(cones.Length == 3, "Reference did not find the three original spotlight cone systems");
                foreach (var cone in cones) cone.enabled = false;
                try
                {
                    rdoc.Capture(Path.Combine(output, "sos-without-three-cones"), CaptureFrame);
                    File.WriteAllBytes(Path.Combine(output, "sos-reference-minus-three-cones.png"), readback.EncodeToPNG());
                }
                finally { foreach (var cone in cones) cone.enabled = true; }
                Debug.Log($"[SosReference] RenderDoc saved both {backend} snapshots: {output}");
            }
            foreach (var r in renderers)
            {
                r.enabled = false;
                CaptureFrame();
                var difference = original.Zip(pixels, (x, y) =>
                    Math.Abs(x.r-y.r) + Math.Abs(x.g-y.g) + Math.Abs(x.b-y.b)).Count(diff => diff > 12);
                Debug.Log($"[SosReference] effect layer={r.name} pixels={difference}");
                if (difference > 300)
                    File.WriteAllBytes(Path.Combine(output, "sos-reference-minus-" + r.name + ".png"), readback.EncodeToPNG());
                r.enabled = true;
            }
            foreach (var r in renderers) r.enabled = false;
            CaptureFrame();
            File.WriteAllBytes(Path.Combine(output, "sos-reference-minus-spotlight.png"), readback.EncodeToPNG());
            foreach (var r in renderers) r.enabled = true;
            Debug.Log($"[SosReference] costume=718001 time={loader.SosVideoSeconds:F3} cut=2");
        }
        while (loader.IsSosVideoMode && loader.SosVideoSeconds < 8.1d) yield return null;
        Check(loader.IsSosVideoMode && loader.SosCameraIndex == 2 && loader.ActiveOriginalStageCamera != null,
            "Original cut 3 failed: " + loader.SosVideoStatus);
        while (loader.IsSosVideoMode && loader.SosVideoSeconds < 19.5d) yield return null;
        Check(loader.IsSosVideoMode && a.gameObject.activeInHierarchy && !b.gameObject.activeSelf && !opening.activeSelf,
            "Intro movie did not switch to exact surface A: " + loader.SosVideoStatus);
        Check(loader.DescribeSosVideo().Contains("台屏视频播放中"), "Playback HUD did not report the active video arm");
        var introTime = loader.SosVideoSeconds;
        var introFrame = loader.SosVideoDisplayedFrame;
        Check(Math.Abs(introFrame - introTime * 30d) <= 6, $"Intro frame drift: {introFrame}/{introTime * 30d}");
        Check(loader.SosCameraIndex == 7, "At first movie window the original eighth cut should still be active");
        // Save the actual composed MV view, then compare the fixed reference
        // view with/without the video renderer to isolate its framebuffer contribution.
        CaptureFrame();
        File.WriteAllBytes(Path.Combine(output, "sos-monitor-intro-actual-shot.png"), readback.EncodeToPNG());
        loader.ActiveOriginalStageCamera.Apply(probeCamera);
        CaptureFrame();
        var withIntro = pixels;
        File.WriteAllBytes(Path.Combine(output, "sos-monitor-intro.png"), readback.EncodeToPNG());
        a.enabled = false;
        CaptureFrame();
        a.enabled = true;
        var introPixels = pixels.Zip(withIntro, (x, y) => Math.Abs(x.r - y.r) + Math.Abs(x.g - y.g) + Math.Abs(x.b - y.b) > 12).Count(c => c);
        Check(introPixels > 3000, "Intro did not draw actual screen pixels: " + introPixels);

        while (loader.IsSosVideoMode && loader.SosVideoSeconds < 24d) yield return null;
        Check(loader.IsSosVideoMode && !a.gameObject.activeSelf && b.gameObject.activeInHierarchy && !opening.activeSelf,
            "Loop movie did not switch to original surface B: " + loader.SosVideoStatus);
        var loopTime = loader.SosVideoSeconds;
        var loopFrame = loader.SosVideoDisplayedFrame;
        Check(Math.Abs(loopFrame - loopTime * 30d) <= 6, $"Loop frame drift: {loopFrame}/{loopTime * 30d}");
        Check(loader.ActiveOriginalStageCamera != null && loader.SosCameraIndex == 9, "Cut 10 did not play with the looping screen");
        loader.ActiveOriginalStageCamera.Apply(probeCamera);
        CaptureFrame();
        var withLoop = pixels;
        File.WriteAllBytes(Path.Combine(output, "sos-monitor-loop.png"), readback.EncodeToPNG());
        b.enabled = false;
        CaptureFrame();
        b.enabled = true;
        var loopPixels = pixels.Zip(withLoop, (x, y) => Math.Abs(x.r - y.r) + Math.Abs(x.g - y.g) + Math.Abs(x.b - y.b) > 12).Count(c => c);
        Check(loopPixels > 3000, "Loop did not draw actual screen pixels: " + loopPixels);

        if (Environment.GetCommandLineArgs().Contains("-prismSosTimelineProbe"))
            yield return VerifySosTimelineControls(loader, a, b);
        var lateCuts = 0;
        var full = Environment.GetCommandLineArgs().Contains("-prismSosFullVideo");
        if (full)
        {
            foreach (var (sample, surface, matte) in new[] { (63.5, 1, false), (64.5, 0, true), (77.5, 1, false),
                (81.5, 2, false), (122d, 1, false), (PrismSosStageVideo.EndTime, 0, false) })
            {
                while (loader.IsSosVideoMode && loader.SosVideoSeconds < sample) yield return null;
                var time = loader.SosVideoSeconds;
                var frame = loader.SosVideoDisplayedFrame;
                Check(loader.IsSosVideoMode && a.gameObject.activeSelf == (surface == 1) &&
                    b.gameObject.activeSelf == (surface == 2) && opening.activeSelf == matte && !standby.activeSelf,
                    "Wrong screen near " + sample + ": " + loader.SosVideoStatus);
                if (surface != 0)
                    Check(Math.Abs(frame - time * 30d) <= 6, $"Late frame drift: {frame}/{time * 30d}");
                lateCuts++;
                Debug.Log($"[SosStageVideoPlayer] sample={sample:F3} bodyTime={time:F3} videoFrame={frame} surface={surface} matte={matte}");
            }
            while (loader.IsSosVideoMode && loader.SosVideoSeconds < 128d) yield return null;
            Check(loader.IsSosVideoMode && loader.SosCameraIndex == 56 && !standby.activeSelf,
                "Last original camera did not play after the prerecorded video ended");
            while (loader.IsSosVideoMode) yield return null;
            Check(loader.DescribeSosVideo().Contains("已恢复待机画面"), "Natural end did not report standby restoration");
        }

        if (!full) loader.ToggleSosStageVideo();
        yield return null;
        Check(RenderSettings.sun == originalSun && RenderSettings.ambientMode == originalAmbientMode &&
            RenderSettings.ambientSkyColor == originalAmbient && RecoveredPrismShaderGlobals.GetPersonalLight(3) == originalPersonal,
            "Exiting SOS left the timeline's lighting active in the Viewer");
        Check(!loader.IsSosVideoMode && !AnimationPlayer.Instance.IsPreviewActive &&
            !AnimationPlayer.Instance.HasAuthoredSosEyelids &&
            loader.ActiveOriginalStageCamera == null && standby.activeInHierarchy && !a.gameObject.activeSelf && !b.gameObject.activeSelf &&
            stage.GetComponentInChildren<UnityEngine.Video.VideoPlayer>(true) == null,
            "Stopping media failed to return the standby screen or destroy decoder");
        Check(probeCamera.clearFlags == originalClearFlags && probeCamera.backgroundColor == originalBackground,
            "Stopping SOS did not restore the Viewer camera background");
        CaptureFrame();
        Check(PrismSoftOverlayPreview.LastSosSmaaFrame < Time.frameCount &&
            PrismSoftOverlayPreview.LastSosCompositeFrame < Time.frameCount, "SOS MV post leaked into the restored scene camera");
        loader.ClearScene();
        Debug.Log($"[SosStageVideoPlayer] PASS authoredCameras=57 cameraSwitchesVerified=True cutBoundaries={boundaries.Length} lateCuts={lateCuts} introFrame={introFrame} introTime={introTime:F3} introPixels={introPixels} loopFrame={loopFrame} loopTime={loopTime:F3} loopPixels={loopPixels} standbyRestored=True naturalEnd={full}");
    }

    IEnumerator VerifySceneModels(CharacterLoader loader, PrismAssembledStage.Record stage)
    {
        loader.ClearScene();
        var character = loader.CurrentModel;
        var part = CharacterDatabase.Instance.GetGameScenes().Single(e => e.BundleName == "2ILIZWHMFEMWJUAC43V5XCPN2E");
        foreach (var entry in new[] { part, stage.Entry })
        {
            loader.LoadSceneModel(entry);
            while (loader.IsSceneLoadPending) yield return null;
            Check(loader.IsSceneModelPreview && loader.CurrentSceneBundleName == entry.BundleName, loader.SceneLoadMessage);
            var model = loader.CurrentScene;
            Check(!character.activeSelf && model.GetComponentsInChildren<MeshRenderer>().Any(r => r.enabled) &&
                !model.GetComponentsInChildren<Behaviour>().Any(b => b != null && b.isActiveAndEnabled && b is not PrismSceneMaterialBindings) &&
                loader.SceneLighting == null && loader.SceneSkyboxMaterial == null &&
                !loader.IsSosVideoMode && !loader.IsStageVideoPlaying && loader.ActiveOriginalStageCamera == null,
                "Opening a model left a character, scene lighting or playback active");
        }

        loader.ClearScene();
        Check(character.activeSelf && loader.CurrentScene == null, "Clearing the model did not restore the character");
        loader.ToggleSosStageVideo();
        var limit = Time.realtimeSinceStartupAsDouble + 30d;
        while (loader.IsSosVideoMode && loader.SosVideoSeconds < 0d && Time.realtimeSinceStartupAsDouble < limit)
            yield return null;
        Check(loader.UsesAuthoredSosView && loader.SosVideoSeconds >= 0d, "Starting MV from an empty scene failed: " + loader.SosVideoStatus);
        loader.ClearScene();
        Check(!loader.IsSosVideoMode && !AnimationPlayer.Instance.IsPreviewActive && loader.CurrentScene == null,
            "Leaving MV did not clear the live playback and scene");

        loader.ToggleSosStageVideo();
        yield return null;
        loader.ClearScene();
        while (loader.IsSceneLoadPending) yield return null;
        Check(!loader.IsSosVideoMode && loader.CurrentScene == null && character.activeSelf,
            "Leaving MV during stage load did not cancel the pending playback");
        Debug.Log("[SceneModelPlayer] PASS prefab and MV stage geometry, character isolation, model-to-MV, active and pending MV teardown");
    }

    IEnumerator VerifySoloLiveCatalog(CharacterLoader loader, ViewerUI ui, string[] args)
    {
        var performerArg = Array.IndexOf(args, "-prismLivePerformer");
        if (performerArg < 0)
            yield return LoadSosReferenceCostume(loader);
        else
        {
            Check(ui != null && performerArg + 1 < args.Length, "Supply an available performer");
            yield return SelectLivePerformer(loader, ui, args[performerArg + 1]);
        }
        var catalog = PrismLiveCatalog.Rows;
        var keyArg = Array.IndexOf(args, "-prismLiveKey");
        var selected = catalog.Where(row => row.IsSolo && (keyArg < 0 ||
            keyArg + 1 < args.Length && row.key == args[keyArg + 1])).ToArray();
        Check(selected.Length > 0 && catalog.Count(row => row.IsSos) == 1, "Invalid Live catalog selection");
        var passed = 0;
        foreach (var row in selected)
        {
            using var probe = new PrismCoroutineBatch(new[] { VerifyOneSoloLive(loader, row) }, concurrency: 1);
            yield return probe.Run();
            if (probe.Error == null) passed++;
            else Debug.LogError($"[SoloLivePlayer] FAIL {row.key} {probe.Error.Message}");
            loader.ClearScene();
            while (loader.IsSceneLoadPending) yield return null;
            yield return Resources.UnloadUnusedAssets();
        }
        Check(passed == selected.Length, $"Live previews passed {passed}/{selected.Length}");
        Debug.Log($"[SoloLivePlayer] PASS all {passed} / catalog {catalog.Count}");
    }

    IEnumerator VerifyOneSoloLive(CharacterLoader loader, PrismLiveCatalog.Row row)
    {
        Check(loader.CanPlayLive(row), "Live performer is unavailable");
        loader.ToggleLivePreview(row);
        var until = Time.realtimeSinceStartupAsDouble + 25d;
        while (loader.IsLivePreview && !loader.SosTimelineReady && Time.realtimeSinceStartupAsDouble < until) yield return null;
        Check(loader.SosTimelineReady && loader.ActiveLiveKey == row.key && loader.CurrentSceneBundleName == row.bundle &&
            loader.ActiveOriginalStageCamera != null && loader.SosCameraCount > 0, loader.SosVideoStatus ?? "Live did not start");
        Check(loader.LiveAudioDuration == row.audio.Duration, "Live did not load the complete song");
        var clip = loader.SoloScreenClips.First(c => c.end - c.start > 1d && c.start + .5d < row.Duration);
        var sample = Math.Round((clip.start + .5d) * PrismSosOpeningMotion.FrameRate) / PrismSosOpeningMotion.FrameRate;
        Check(loader.SeekSosTimeline(sample, true), "Scrub was rejected");
        yield return WaitForTimelineFrame(loader, sample);
        Check(loader.SoloLiveVisibleScreens > 0, "Authored file video did not render at the requested time");
        Check(loader.LiveAudibleTime < 0d, "Song kept playing while scrubbing");
        var position = probeCamera.transform.position;
        var latter = Math.Round(row.Duration * .7d * PrismSosOpeningMotion.FrameRate) / PrismSosOpeningMotion.FrameRate;
        Check(loader.SeekSosTimeline(latter, false), "Forward seek was rejected");
        yield return WaitForTimelineFrame(loader, latter);
        Check(Vector3.Distance(position, probeCamera.transform.position) > .01f, "Authored camera did not move on seek");
        Check(loader.SeekSosTimeline(sample, false), "Backward seek was rejected");
        yield return WaitForTimelineFrame(loader, sample);
        Check(Vector3.Distance(position, probeCamera.transform.position) < .005f, "Camera did not return to the same position");
        yield return VerifySoloCameraVariants(loader, row);
        yield return VerifyLiveLipScrub(loader, row);
        Check(loader.SeekSosTimeline(sample, false, resumeAfterSeek: true), "Resume request was rejected");
        until = Time.realtimeSinceStartupAsDouble + 8d;
        while (loader.IsLivePreview && (loader.SosTimelinePaused || loader.SosVideoSeconds < sample + .15d) &&
            Time.realtimeSinceStartupAsDouble < until) yield return null;
        Check(loader.IsLivePreview && !loader.SosTimelinePaused && loader.SosVideoSeconds >= sample + .15d,
            $"Live did not resume at {sample:F3}s (clock={loader.SosVideoSeconds:F3}s, " +
            $"paused={loader.SosTimelinePaused}, videoPending={loader.SosTimelineVideoPending}): {loader.SosVideoStatus}");
        CheckLiveAudioPosition(loader);
        Debug.Log($"[SoloLivePlayer] PASS {row.key} cameras={loader.SosCameraCount} stage={row.bundle} seek={sample:F3}/{latter:F3} lip={row.lip.name}");
    }

    IEnumerator VerifySoloCameraVariants(CharacterLoader loader, PrismLiveCatalog.Row row)
    {
        const double fps = PrismSosOpeningMotion.FrameRate;
        var model = loader.CurrentModel;
        var scale = model.transform.localScale.x;
        var sourceCamera = row.key switch
        {
            // First source trajectory sample at each selected cut.
            "022_darlin" => (0, new Vector3(-.03846323f, .73715019f, 7.29409027f)),
            "023_watasi" => (0, new Vector3(.78812273f, 1.53450215f, 4.79932126f) +
                scale * new Vector3(-.01714623f, .86638486f, -.02023137f)),
            "029_yumemi" => (6903, new Vector3(-2.59120274f, .95099109f, 3.78075242f)),
            _ => (-1, Vector3.zero)
        };
        if (sourceCamera.Item1 >= 0)
        {
            var time = sourceCamera.Item1 / fps;
            Check(loader.SeekSosTimeline(time, false), "Seek to original camera reference was rejected");
            yield return WaitForTimelineFrame(loader, time);
            Check(Vector3.Distance(sourceCamera.Item2, probeCamera.transform.position) < .004f,
                "Live camera did not match its authored stage or normalized target");
            Debug.Log($"[SoloCameraVariant] PASS {row.key} authoredTarget frame={sourceCamera.Item1}");
        }
        if (row.key == "048_kamism")
        {
            // The shot at frame 3727 has one camera key. Its world position
            // can only change through the authored damped performer follow.
            var first = 3731 / fps;
            var last = 3830 / fps;
            Check(loader.SeekSosTimeline(first, true), "Could not scrub the following shot");
            yield return WaitForTimelineFrame(loader, first);
            var start = probeCamera.transform.position;
            Check(loader.SeekSosTimeline(last, true), "Could not scrub forward in the following shot");
            yield return WaitForTimelineFrame(loader, last);
            Check(Vector3.Distance(start, probeCamera.transform.position) > .005f, "The camera did not follow the performer");
            Check(loader.SeekSosTimeline(first, false), "Could not scrub backward in the following shot");
            yield return WaitForTimelineFrame(loader, first);
            Check(Vector3.Distance(start, probeCamera.transform.position) < .001f, "The follow camera depended on scrub history");
            Debug.Log($"[SoloCameraVariant] PASS {row.key} dampedFollow");
        }
        if (row.key == "049_aozora")
        {
            var hidden = 458 / fps;
            var visible = 502 / fps;
            Check(loader.SeekSosTimeline(hidden, true), "Could not scrub to the cut without a performer");
            yield return WaitForTimelineFrame(loader, hidden);
            Check(!model.activeSelf && loader.SosTimelineReady, "The cut did not hide the performer");
            Check(loader.SeekSosTimeline(visible, false), "Could not scrub to the cut with a performer");
            yield return WaitForTimelineFrame(loader, visible);
            Check(model.activeSelf && loader.CurrentModel == model, "The cut did not restore the selected performer");
            Debug.Log($"[SoloCameraVariant] PASS {row.key} performerVisibility");
        }
    }

    IEnumerator VerifySosTimelineControls(CharacterLoader loader, Renderer a, Renderer b)
    {
        Check(loader.SosTimelineReady && loader.SosCutStart(1) == PrismSosOpeningMotion.CutTime,
            "The timeline did not expose the source camera cuts");
        loader.ToggleSosTimelinePause();
        var paused = loader.SosVideoSeconds;
        yield return WaitForTimelineFrame(loader, paused);
        yield return new WaitForSecondsRealtime(.15f);
        Check(loader.SosTimelinePaused && loader.SosVideoSeconds == paused, "Paused SOS clock advanced");
        Check(loader.LiveAudibleTime < 0d, "SOS audio did not stop on pause");

        Check(loader.SeekSosTimeline(97d, true) && loader.SeekSosTimeline(100d, true), "Could not scrub forward");
        yield return WaitForTimelineFrame(loader, 100d);
        Check(loader.SosTimelinePaused && loader.SosCameraIndex > 20 &&
            !a.gameObject.activeSelf && b.gameObject.activeSelf && loader.SosVideoDisplayedFrame == 3000,
            "Scrubbing did not show the latest camera and video frame before release");

        Check(loader.SeekSosTimeline(19.5d, true), "Could not scrub backwards to screen A");
        yield return WaitForTimelineFrame(loader, 19.5d);
        Check(a.gameObject.activeSelf && !b.gameObject.activeSelf && loader.SosVideoDisplayedFrame == 585,
            "Screen A did not display its exact requested frame during the drag");
        var framePose = loader.CurrentModel.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.RightHand).position;
        Check(loader.SeekSosTimeline(25.5d, false), "Could not seek to screen B");
        yield return WaitForTimelineFrame(loader, 25.5d);
        Check(!a.gameObject.activeSelf && b.gameObject.activeSelf && loader.SosVideoDisplayedFrame == 765, "Wrong decoded frame on screen B");
        Check(Vector3.Distance(framePose, loader.CurrentModel.GetComponent<Animator>()
            .GetBoneTransform(HumanBodyBones.RightHand).position) > .01f, "The body pose did not follow the timeline");
        yield return VerifyLiveLipScrub(loader, PrismLiveCatalog.Sos);

        const double closeUp = 5.2d;
        Check(loader.SeekSosTimeline(closeUp, false), "Could not return to the close-up");
        yield return WaitForTimelineFrame(loader, closeUp);
        Check(loader.SosCameraIndex == 1 && !a.gameObject.activeSelf && !b.gameObject.activeSelf,
            "The early camera or screen activation survived a backward jump");
        var camera = probeCamera.transform.position;
        var face = loader.CurrentFaceAnimator.GetFloat("EyeLClose");
        Check(face > .6f && face < .9f, "The authored expression was not sampled at the timeline position");
        Check(loader.SeekSosTimeline(closeUp + 1d / PrismSosOpeningMotion.FrameRate, false), "Could not step one source frame");
        yield return WaitForTimelineFrame(loader, closeUp + 1d / PrismSosOpeningMotion.FrameRate);
        Check(loader.CurrentFaceAnimator.GetFloat("EyeLClose") > face, "One-frame step did not advance the expression");
        Check(loader.SeekSosTimeline(closeUp, false), "Could not step backwards");
        yield return WaitForTimelineFrame(loader, closeUp);
        Check(Vector3.Distance(probeCamera.transform.position, camera) < .001f,
            "Returning to the same time produced a different camera anchor");
        Check(loader.SeekSosTimeline(19.5d, true) && loader.SeekSosTimeline(25.5d, false, resumeAfterSeek: true),
            "Could not commit the final drag position");
        var resumeUntil = Time.realtimeSinceStartupAsDouble + 8d;
        while (loader.IsSosVideoMode && (loader.SosTimelinePaused || loader.SosVideoSeconds < 25.6d) &&
            Time.realtimeSinceStartupAsDouble < resumeUntil) yield return null;
        Check(loader.IsSosVideoMode && !loader.SosTimelinePaused && loader.SosVideoSeconds is >= 25.6d and < 27d &&
            !a.gameObject.activeSelf && b.gameObject.activeSelf &&
            Math.Abs(loader.SosVideoDisplayedFrame - loader.SosVideoSeconds * 30d) <= 6d,
            "Releasing the drag did not resume from the synchronized destination");
        CheckLiveAudioPosition(loader);
        Check(loader.SeekSosTimeline(PrismSosOpeningMotion.PreviewEndTime, false), "Could not inspect the final frame");
        yield return WaitForTimelineFrame(loader, PrismSosOpeningMotion.PreviewEndTime);
        Check(loader.SosCameraIndex == 56 && loader.IsSosVideoMode, "Seeking to the end stopped the timeline");
        loader.ToggleSosTimelinePause();
        var timeout = Time.realtimeSinceStartupAsDouble + 8d;
        while (loader.IsSosVideoMode && (loader.SosTimelinePaused || loader.SosVideoSeconds < .15d) &&
            Time.realtimeSinceStartupAsDouble < timeout) yield return null;
        Check(loader.IsSosVideoMode && !loader.SosTimelinePaused && loader.SosVideoSeconds is >= .15d and < 2d,
            "Could not play from the beginning again: " + loader.SosVideoStatus);
        CheckLiveAudioPosition(loader);
        Debug.Log("[SosTimelinePlayer] PASS pause, live scrub, exact A/B frames, backward seek, lip sync, face step, deterministic camera, release/resume, end/restart");
    }

    static void CheckLiveAudioPosition(CharacterLoader loader)
    {
        var clock = loader.SosVideoSeconds;
        var audible = loader.LiveAudibleTime;
        Check(audible >= 0d && Math.Abs(clock - audible) <= .12d,
            $"MV audio sample clock diverged (track={audible:F3}s, timeline={clock:F3}s)");
        Debug.Log($"[LiveAudio] PASS {loader.ActiveLiveKey} track={audible:F3}s timeline={clock:F3}s");
    }

    static IEnumerator VerifyLiveLipScrub(CharacterLoader loader, PrismLiveCatalog.Row row)
    {
        var table = row.lip.Load();
        var timelineRate = PrismSosOpeningMotion.FrameRate;
        var silentFrame = -1;
        var vocalFrame = -1;
        var peak = 0f;
        for (var frame = 0; frame <= Math.Min(row.Duration, 30d) * timelineRate; frame++)
        {
            var lip = LipAtTime(table, frame / (double)timelineRate);
            var weight = Mathf.Max(Mathf.Max(lip.a, lip.i), Mathf.Max(lip.u, Mathf.Max(lip.e, lip.o)));
            if (weight <= .001f && silentFrame < 0) silentFrame = frame;
            if (weight > peak)
            {
                peak = weight;
                vocalFrame = frame;
            }
        }
        Check(silentFrame >= 0 && vocalFrame >= 0 && peak > .2f, "Lip track has no testable silent and vocal frames");

        var mouth = loader.CurrentFaceAnimator;
        foreach (var frame in new[] { silentFrame, vocalFrame, silentFrame, vocalFrame })
        {
            var time = frame / (double)timelineRate;
            Check(loader.SeekSosTimeline(time, true), "Lip scrub was rejected");
            yield return WaitForTimelineFrame(loader, time);
            var lip = LipAtTime(table, time);
            CheckMouthWeight(mouth, "Mouth_A", lip.a);
            CheckMouthWeight(mouth, "Mouth_I", lip.i);
            CheckMouthWeight(mouth, "Mouth_U", lip.u);
            CheckMouthWeight(mouth, "Mouth_E", lip.e);
            CheckMouthWeight(mouth, "Mouth_O", lip.o);
        }
        Debug.Log($"[LiveLipSync] PASS {row.key} track={table.name} closed/vocal={silentFrame}/{vocalFrame} peak={peak:F3}");
    }

    static PRISM.LipData LipAtTime(PRISM.LipSyncTable table, double seconds)
    {
        var last = table.datas.Length - 1;
        var frame = Math.Min(last, (int)((float)seconds * table.frameRate));
        return table.datas[Math.Clamp(frame + table.offsetFrame, 0, last)];
    }

    static void CheckMouthWeight(Animator mouth, string parameter, float weight)
    {
        var actual = mouth.GetFloat(parameter);
        Check(Mathf.Abs(actual - Mathf.Clamp01(weight)) < .001f,
            $"Lip scrub {parameter} sampled {actual:F4}; expected {weight:F4}");
    }

    static IEnumerator WaitForTimelineFrame(CharacterLoader loader, double expected)
    {
        var timeout = Time.realtimeSinceStartupAsDouble + 8d;
        while (loader.IsLivePreview && (loader.SosTimelineVideoPending ||
            Math.Abs(loader.SosVideoSeconds - expected) > 1e-5) && Time.realtimeSinceStartupAsDouble < timeout)
            yield return null;
        Check(loader.IsLivePreview && !loader.SosTimelineVideoPending &&
            Math.Abs(loader.SosVideoSeconds - expected) <= 1e-5,
            $"Timeline did not settle at {expected} (clock={loader.SosVideoSeconds:F3}s, " +
            $"videoPending={loader.SosTimelineVideoPending}): {loader.DescribeSosVideo()}");
        yield return null; // Camera and face are authored in LateUpdate.
    }

    static void CheckSkyMesh(Transform group, string path, bool active)
    {
        var child = group == null ? null : group.Find(path);
        Check(child != null && child.gameObject.activeInHierarchy == active &&
            child.GetComponentsInChildren<MeshFilter>(true).Any(f => f.sharedMesh != null) &&
            child.GetComponentsInChildren<MeshRenderer>(true).Any(r => r.sharedMaterials.Any(m => m != null)),
            "Original sky mesh or active state was not preserved: " + path);
        Debug.Log($"[StageSkyGeometry] PASS node={path} active={active}");
    }

    IEnumerator VerifyStageSkyboxRouting(CharacterLoader loader, OrbitCamera orbit)
    {
        var startup = RenderSettings.skybox;
        Check(startup != null && startup.shader != null && startup.shader.isSupported, "Viewer default skybox is missing or unsupported");
        var expected = PrismAssembledStage.Catalog.Single(s => s.Stage == "stage_000802" && s.Available);
        orbit.SkyboxEnabled = true;
        loader.LoadAssembledScene(expected);
        while (loader.IsSceneLoadPending) yield return null;
        yield return null;
        var sky = probeCamera.GetComponent<Skybox>();
        Check(loader.SceneLoadState == PrismSceneLoadState.Loaded && loader.SceneSkyboxMaterial != null &&
            loader.SceneSkyboxMaterial.name == "Default-Skybox" && sky != null &&
            sky.material == loader.SceneSkyboxMaterial && probeCamera.clearFlags == CameraClearFlags.Skybox,
            "Missing authored 000802 skybox: " + loader.SceneLoadMessage);
        Check(RenderSettings.skybox == startup, "Source skybox replaced the Viewer global background");
        foreach (var renderer in loader.CurrentScene.GetComponentsInChildren<Renderer>(true))
            renderer.enabled = false;
        yield return Capture();
        var withSky = pixels;
        orbit.SkyboxEnabled = false;
        yield return Capture();
        Check(pixels.Zip(withSky, (a, b) => Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) > 20).Count(d => d) >= 1000,
            "Original skybox was not visible in the Player");
        orbit.SkyboxEnabled = true;
        var without = PrismAssembledStage.Catalog.Single(s => s.Stage == "stage_000510" && s.Available);
        loader.LoadAssembledScene(without);
        while (loader.IsSceneLoadPending) yield return null;
        yield return null;
        Check(loader.SceneLoadState == PrismSceneLoadState.Loaded && loader.CurrentSceneBundleName == without.Bundle &&
            loader.SceneSkyboxMaterial == null && sky.material == startup && RenderSettings.skybox == startup &&
            probeCamera.clearFlags == CameraClearFlags.Skybox,
            "000510 did not fall back to the Viewer backdrop or inherited another stage's sky");
        yield return Capture();
        var withBackdrop = pixels;
        orbit.SkyboxEnabled = false;
        yield return Capture();
        var backdropPixels = pixels.Zip(withBackdrop, (a, b) =>
            Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) > 20).Count(d => d);
        Check(backdropPixels >= 1000, "000510 still draws a solid background with sky enabled");
        orbit.SkyboxEnabled = true;
        loader.ClearScene();
        yield return null;
        Check(RenderSettings.skybox == startup && probeCamera.clearFlags == CameraClearFlags.Skybox,
            "Standalone default background was not restored");
        orbit.SkyboxEnabled = false;
        Debug.Log($"[StageSkyboxRouting] PASS originalVisible=True defaultBackdrop=000510 backdropPixels={backdropPixels} noSceneLeak=True standaloneRestored=True globalLightingUnchanged=True");
    }

    static void CheckMaterialMap(Material[] slots, string material, string texture)
    {
        var match = slots.Where(m => m.name == material + "_ScenePreview").ToArray();
        Check(match.Length != 0 && match.All(m => m.mainTexture != null && m.mainTexture.name == texture),
            "Expected original " + texture + " on " + material);
    }

    IEnumerator VerifyLightRouting(ViewerUI ui, CharacterLoader loader)
    {
        Check(ui != null, "Missing production ViewerUI");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var manual = typeof(ViewerUI).GetField("_manualSceneLighting", flags);
        var preview = (Light)typeof(ViewerUI).GetField("_previewLight", flags).GetValue(ui);
        Check(preview != null, "No standalone preview light");
        var prefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
        prefab.SetActive(false);
        var authored = new GameObject("authored-directional");
        authored.transform.SetParent(prefab.transform, false);
        authored.transform.rotation = Quaternion.Euler(23f, 29f, 0f);
        var originalColor = new Color(.21f, .46f, .84f);
        var key = authored.AddComponent<Light>();
        key.type = LightType.Directional;
        key.intensity = .55f;
        key.color = originalColor;
        var disabled = new GameObject("disabled-directional");
        disabled.transform.SetParent(prefab.transform, false);
        var disabledLight = disabled.AddComponent<Light>();
        disabledLight.type = LightType.Directional;
        disabledLight.intensity = 6f;
        disabledLight.enabled = false;
        var decoy = new GameObject("Scene Preview Fill Light");
        decoy.transform.SetParent(prefab.transform, false);
        var decoyLight = decoy.AddComponent<Light>();
        decoyLight.type = LightType.Point;
        decoyLight.intensity = .2f;

        const string path = "stage_lighting_regression.prefab";
        var entry = new CharacterDatabase.BundleEntry { file = "__StageLightingProbe", containers = new List<string> { path } };
        var cacheKey = entry.file + "|" + path;
        typeof(CharacterLoader).GetMethod("StorePrefabCache", flags).Invoke(loader, new object[] { cacheKey, prefab });
        try
        {
            var ambientBefore = RenderSettings.ambientLight;
            loader.LoadScene(entry);
            while (loader.IsSceneLoadPending) yield return null;
            Check(loader.SceneLoadState == PrismSceneLoadState.Loaded, loader.SceneLoadMessage);
            var stage = loader.CurrentScene;
            var routing = loader.SceneLighting;
            var sceneKey = routing.AuthoredKey;
            Check(sceneKey != null && sceneKey.name == authored.name && RenderSettings.sun == sceneKey && !preview.enabled,
                "Stage-authored key did not replace the standalone preview source");
            Check(RenderSettings.ambientLight == ambientBefore, "Scene load changed the viewer's ambient setting");
            yield return Capture();
            CheckMainDirection(sceneKey);

            manual.SetValue(ui, true);
            for (var i = 0; i < 13; i++) ui.RefreshSceneLighting();
            Check(RenderSettings.sun == preview && preview.enabled, "Manual key was not nominated as sun");
            Check(stage.GetComponentsInChildren<Light>(true).Length == 5 && routing.Fill.enabled && routing.Rim.enabled,
                "Reapplying the UI settings failed to reuse the same two optional lights");
            Check(routing.Fill.transform.parent == stage.transform && routing.Rim.transform.parent == stage.transform &&
                Mathf.Approximately(stage.transform.Find(decoy.name).GetComponent<Light>().intensity, .2f),
                "A same-name authored light was overwritten");
            yield return Capture();
            CheckMainDirection(preview);

            manual.SetValue(ui, false);
            ui.RefreshSceneLighting();
            Check(RenderSettings.sun == sceneKey && !preview.enabled && !routing.Fill.enabled && !routing.Rim.enabled,
                "Returning to the scene key left synthetic lights enabled");
            Check(sceneKey.color == originalColor && Mathf.Approximately(sceneKey.intensity, .55f) &&
                Quaternion.Angle(sceneKey.transform.rotation, authored.transform.rotation) < .01f,
                "Scene-authored key properties changed");
            loader.ClearScene();
            Check(loader.SceneLighting == null && RenderSettings.sun == preview && preview.enabled && !stage.activeSelf,
                "Clearing the scene left the removed light as sun");
            Debug.Log("[SceneLightingPlayer] PASS authoredKeyPreserved=True urpDirectionVerified=True refreshCount=13 noDuplicateLights=True clearRestoredPreview=True");
        }
        finally
        {
            typeof(CharacterLoader).GetMethod("RemoveCachedPrefab", flags).Invoke(loader, new object[] { cacheKey });
            Destroy(prefab);
        }
    }

    static void CheckMainDirection(Light expected)
    {
        Vector3 actual = RecoveredPrismShaderGlobals.MainLightPosition;
        Check((actual + expected.transform.forward).sqrMagnitude < 1e-6f,
            "URP used a different main light: expected=" + -expected.transform.forward + " actual=" + actual);
    }

    static void Check(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }

    IEnumerator Capture()
    {
        CaptureFrame();
        yield return null;
    }

    void SetTargetSize(int width, int height)
    {
        if (target != null) { probeCamera.targetTexture = null; target.Release(); Destroy(target); }
        if (readback != null) Destroy(readback);
        target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
        target.Create();
        readback = new Texture2D(width, height, TextureFormat.RGBA32, false);
        probeCamera.targetTexture = target;
        probeCamera.aspect = width / (float)height;
    }

    void CaptureFrame() => CaptureFrameWithRequest(standard: false);

    void CaptureNormalUrpFrame() => CaptureFrameWithRequest(standard: true);

    void CaptureFrameWithRequest(bool standard)
    {
        // Batch Players have no automatic presentation. Explicitly execute URP
        // into the target, then read back after the render request completes.
        if (standard)
            RenderPipeline.SubmitRenderRequest(probeCamera, new RenderPipeline.StandardRequest { destination = target });
        else
            RenderPipeline.SubmitRenderRequest(probeCamera, new UniversalRenderPipeline.SingleCameraRequest { destination = target });
        var previous = RenderTexture.active; RenderTexture.active = target;
        readback.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); readback.Apply();
        pixels = readback.GetPixels32(); RenderTexture.active = previous;
    }
    void OnDestroy()
    {
        if (target != null) { target.Release(); Destroy(target); }
        if (readback != null) Destroy(readback);
    }
}
