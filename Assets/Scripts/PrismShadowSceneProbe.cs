using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Opt-in full Player/URP reproduction, never active during normal use.
public sealed class PrismShadowSceneProbe : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (!Environment.GetCommandLineArgs().Contains("-prismShadowSceneProbe")) return;
        Application.runInBackground = true;
        new GameObject("ShadowSceneProbe").AddComponent<PrismShadowSceneProbe>();
    }

    IEnumerator Start()
    {
        var output = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "PrismViewer_logs", "shadow_scene_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(output);
        Debug.Log("[ShadowSceneProbe] output=" + output);
        var deadline = Time.realtimeSinceStartup + 180;
        while (CharacterDatabase.Instance == null || !CharacterDatabase.Instance.IsLoaded || CharacterLoader.Instance == null)
        {
            if (Time.realtimeSinceStartup > deadline) { Debug.LogError("[ShadowSceneProbe] database timeout"); Application.Quit(1); yield break; }
            yield return null;
        }
        var db = CharacterDatabase.Instance;
        var loader = CharacterLoader.Instance;
        var clothDress = Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("-prismClothDressProbe=", StringComparison.Ordinal))?.Split('=')[1];
        var clothProbe = clothDress != null;
        var eyeClosureProbe = Environment.GetCommandLineArgs().Contains("-prismEyeClosureProbe");
        var hairProjectionProbe = Environment.GetCommandLineArgs().Contains("-prismHairProjectionProbe");
        var wardrobeRoutingProbe = clothProbe || eyeClosureProbe || hairProjectionProbe ||
            Environment.GetCommandLineArgs().Contains("-prismWardrobeLightingProbe");
        // Other diagnostic fixtures compare the pre-existing camera routes,
        // not the default standalone Volume used by the production UI.
        if (!wardrobeRoutingProbe)
            FindFirstObjectByType<ViewerUI>()?.SetGameWardrobeLighting(false);
        var skyboxProbe = Environment.GetCommandLineArgs().Contains("-prismSkyboxProbe");
        if (!skyboxProbe) CharacterLoader.EnableOriginalGameShadersDefault();
        else Debug.Log("[SkyboxProbe] startup original=" + CharacterLoader.UseOriginalGameShaders +
            " body=" + CharacterLoader.UseOriginalBodyShaders + " head=" + CharacterLoader.UseOriginalHeadShaders +
            " hair=" + CharacterLoader.UseOriginalHairShaders + " accessory=" + CharacterLoader.UseOriginalAccessoryShaders);
        var prePostProbe = Environment.GetCommandLineArgs().Contains("-prismPrePostProbe");
        var pathAbProbe = Environment.GetCommandLineArgs().Contains("-prismSkinPathABProbe");
        if (prePostProbe)
        {
            // Diagnostic only: compare the same native materials drawn inside
            // URP before camera post-processing against the normal end-camera path.
            RecoveredPrismRendererFeature.UseEndCameraOverlay = false;
            RecoveredPrismRendererFeature.SuppressUrpForRenderGraphFallback = true;
            Debug.Log("[ShadowSceneProbe] renderPath=URP-AfterRenderingTransparents (pre-postprocess, depth-tested)");
        }
        else if (pathAbProbe)
        {
            RecoveredPrismRendererFeature.UseEndCameraOverlay = true;
            RecoveredPrismRendererFeature.SuppressUrpForRenderGraphFallback = false;
            Debug.Log("[ShadowSceneProbe] renderPath=paired endCamera / pre-postprocess A/B");
        }
        var skinCaptureProbe = Environment.GetCommandLineArgs().Contains("-prismSkinCaptureProbe");
        var nativeCaptureProbe = Environment.GetCommandLineArgs().Contains("-prismNativeCaptureProbe");
        var perf19Probe = Environment.GetCommandLineArgs().Contains("-prismPerf19Probe");
        var perf21Probe = Environment.GetCommandLineArgs().Contains("-prismPerf21Probe");
        var eyeDepthProbe = Environment.GetCommandLineArgs().Contains("-prismEyeDepthProbe");
        var facePartsProbe = Environment.GetCommandLineArgs().Contains("-prismFacePartsProbe");
        var faceExpressionProbe = Environment.GetCommandLineArgs().Contains("-prismFaceExpressionProbe");
        var postCompositeProbe = Environment.GetCommandLineArgs().Contains("-prismPostCompositeProbe");
        var softOverlayProbe = Environment.GetCommandLineArgs().Contains("-prismSoftOverlayProbe");
        var skinMasterDress = Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("-prismSkinMasterDress=", StringComparison.Ordinal))?.Split('=')[1];
        var skinMasterProbe = skinMasterDress != null;
        var wardrobeLightingProbe = skinMasterProbe && wardrobeRoutingProbe;
        var oralProbe = Environment.GetCommandLineArgs().Contains("-prismOralDetailProbe");
        var mouthProbe = oralProbe || Environment.GetCommandLineArgs().Contains("-prismMouthProbe");
        var cheekCompareProbe = Environment.GetCommandLineArgs().Contains("-prismCheekCompareProbe");
        var bodyBundle = skinCaptureProbe ? "AZSC2G363KDAYLCTSBJEO5VAZ4" : "4PBQ6N2OQQQSFAQSHWHIMHKRL4";
        var body = perf19Probe ? db.GetDresses("19").First(e=>e.BundleName=="2WZ6IHXHEK4Z5UA6FQMVB7R2RE") : perf21Probe ? db.GetDresses("21").First(e=>e.BundleName=="2JGRW5GHA7F7KA74CVTZNZJO4Q") : db.GetDresses("18").First(e=>e.BundleName==bodyBundle);
        var head = perf19Probe ? db.GetHeads("19").First(e=>e.BundleName=="RXBERFVXCIG7ZMYQUHQJ7IT5P4") : perf21Probe ? db.GetHeads("21").First(e=>e.BundleName=="C2DB44O7CO56MQN54IAJLSJC3Q") : db.GetHeads("18").First(e=>e.BundleName=="6RSREOSPEZX7TUOQCQ3LDESBTU");
        var hair = perf19Probe ? db.GetHairs("19").First(e=>e.BundleName=="2ESKADCVKS6A2BUPDTYQIGZ7BU") : perf21Probe ? db.GetHairs("21").First(e=>e.BundleName=="2MUJ2JHWWOD6I2T6RDQGGYNN7A") : db.GetHairs("18").First(e=>e.BundleName=="22H5Z4F6ZRBQTGSDR7DI5NBXLY");
        if (cheekCompareProbe)
        {
            body = db.GetDresses("15").First(e => e.BundleName == "3FRVQRFCZOOYX2STXTWSVVOM7I");
            head = db.GetHeads("15").First(e => e.BundleName == "BDUAHPL63NKN7NBZE3MGNZCF3M");
            hair = db.GetHairs("15").First(e => e.BundleName == "2B56BJD3236N4BG2QCX4ECHOSQ");
        }
        var characterArg = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("-prismCharacterProbe=", StringComparison.Ordinal));
        if (characterArg != null)
        {
            var characterId = characterArg.Substring("-prismCharacterProbe=".Length);
            Func<CharacterDatabase.BundleEntry, bool> hasPrefab = e => e != null &&
                e.containers != null && e.containers.Any(c => !string.IsNullOrEmpty(c) &&
                    c.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase));
            body = db.GetDresses(characterId).FirstOrDefault(hasPrefab);
            head = db.GetHeads(characterId).FirstOrDefault(hasPrefab);
            hair = db.GetHairs(characterId).FirstOrDefault(hasPrefab);
            if (body == null || head == null || hair == null)
            {
                Debug.LogError("[FacePartsProbe] missing body, head or hair for character=" + characterId);
                Application.Quit(1);
                yield break;
            }
            Debug.Log("[FacePartsProbe] character=" + characterId + " body=" + body.BundleName + " head=" + head.BundleName + " hair=" + hair.BundleName);
        }
        if (softOverlayProbe)
        {
            body = db.GetDresses("18").First(e => e.BundleName == "4PBQ6N2OQQQSFAQSHWHIMHKRL4");
            head = db.GetHeads("18").First(e => e.BundleName == "6RSREOSPEZX7TUOQCQ3LDESBTU");
            hair = db.GetHairs("18").First(e => e.BundleName == "QF7QEF376O67RC5Y7BYMGWOVYA");
        }
        if (skinMasterProbe)
        {
            var bundle = skinMasterDress switch
            {
                "0301" => "37ZCWKULNGJ6DHYZRIWHFDXLQM",
                "0562" => "3FDPIHJ4EE2CLINH5R65F6I6BM",
                _ => null
            };
            if (bundle == null)
            {
                Debug.LogError("[SkinMasterPlayer] Unsupported dress fixture: " + skinMasterDress);
                Application.Quit(1);
                yield break;
            }
            body = db.GetDresses("24").First(e => e.BundleName == bundle);
            head = db.GetHeads("24").First(e => e.BundleName == "3K3PTMAXQHX7D4F3IHJTKIEOVU");
            hair = db.GetHairs("24").First(e => e.BundleName == "ZVLBKTWLJRZAOQ3BTH32ZI5SOE");
        }
        if (hairProjectionProbe)
        {
            var ui = FindFirstObjectByType<ViewerUI>();
            yield return ui.EquipCostumeSetForRenderProbe("1", "m_dress_0125_01srus_00.prefab", "1005");
            if (!loader.CurrentHair.TryGetComponent<PrismHairProjections>(out var projections) ||
                !projections.Slots.Select(slot => slot.Hair.name).ToHashSet().SetEquals(new[] { "frontHair", "frontside" }))
            {
                Debug.LogError("[HairProjectionProbe] Expected both authored Mano projection slots");
                Application.Quit(1);
                yield break;
            }
            Debug.Log("[HairProjectionProbe] Preserved both Mano projection slots");
        }
        else if (eyeClosureProbe && characterArg == null)
        {
            var ui = FindFirstObjectByType<ViewerUI>();
            yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_2164_18anak_00.prefab", "418008");
        }
        else if (clothProbe)
        {
            var ui = FindFirstObjectByType<ViewerUI>();
            if (ui == null || clothDress is not ("0499" or "2219"))
            {
                Debug.LogError("[ClothCompositeProbe] Unsupported outfit " + clothDress);
                Application.Quit(1);
                yield break;
            }
            yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_2219_18imcf_00.prefab", "318010");
            if (clothDress == "0499")
                yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_0499_18lnct_00.prefab", "218003");
        }
        else
        {
            yield return loader.PrefetchPartAsync(body); loader.LoadBody(body); yield return null;
            yield return loader.PrefetchPartAsync(head); loader.LoadHead(head); yield return null;
            yield return loader.PrefetchPartAsync(hair); loader.LoadHair(hair);
        }
        if (softOverlayProbe)
        {
            var accessory = db.AllEntries.First(e => e.BundleName == "NXHIKBJ4UIXITNB735YQGP7GBY");
            yield return loader.PrefetchPartAsync(accessory);
            loader.LoadAccessory("soft-overlay-case", accessory);
            var card = loader.CurrentModel.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .SelectMany(r => r.sharedMaterials)
                .FirstOrDefault(m => m != null && m.name.Contains("M_Acce_02219_18IMCF_18_02_zbias"));
            var main = card != null && card.HasProperty("_MainTex") ? card.GetTexture("_MainTex") : null;
            var shade = card != null && card.HasProperty("_ShadeTex") ? card.GetTexture("_ShadeTex") : null;
            var rim = card != null && card.HasProperty("_RimTex") ? card.GetTexture("_RimTex") : null;
            if (card == null || card.shader.name != "Anim2D3D/Hair" ||
                main == null || main.name != "Acce_02219_18IMCF_18_col_02" ||
                shade == null || shade.name != "white" || rim == null || rim.name != "FO_RIM1")
            {
                Debug.LogError($"[SoftOverlayPlayer] Missing authored headpiece material: shader={card?.shader.name} main={main?.name} shade={shade?.name} rim={rim?.name}");
                Application.Quit(1);
                yield break;
            }
            Debug.Log($"[SoftOverlayPlayer] Headpiece: {card.name} shader={card.shader.name} main={main.name} shade={shade.name} rim={rim.name}");
        }
        if (skinCaptureProbe) Debug.Log("[ShadowSceneProbe] Fuyuko skin-capture outfit=" + bodyBundle + " (2220_18ANIM)");
        loader.FrameModelForViewer("ShadowSceneProbe");
        if (skinCaptureProbe || nativeCaptureProbe)
        {
            // Reproduce frame-1158's captured game key-light direction. The user's
            // panel angles are close, but do not produce the captured vector.
            var ui = UnityEngine.Object.FindFirstObjectByType<ViewerUI>();
            if (ui != null)
            {
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var type = ui.GetType();
                type.GetField("_lightYaw", flags)?.SetValue(ui, -30f);
                type.GetField("_lightPitch", flags)?.SetValue(ui, 50f);
                type.GetField("_lightIntensity", flags)?.SetValue(ui, 1.45f);
                type.GetField("_ambientIntensity", flags)?.SetValue(ui, 0.92f);
                type.GetField("_sceneFillIntensity", flags)?.SetValue(ui, 12f);
                type.GetField("_sceneRimIntensity", flags)?.SetValue(ui, 0.55f);
                type.GetMethod("ApplyPreviewLight", flags)?.Invoke(ui, null);
            }
        }
        yield return new WaitForSeconds(2);
        // A/B images must share geometry, not different cloth-simulation frames.
        Time.timeScale=0;
        var transforms=loader.CurrentModel.GetComponentsInChildren<Transform>(true);
        var positions=transforms.Select(t=>t.localPosition).ToArray();
        var rotations=transforms.Select(t=>t.localRotation).ToArray();
        var scales=transforms.Select(t=>t.localScale).ToArray();
        var cam=Camera.main;
        if(cam==null) { Debug.LogError("[ShadowSceneProbe] no camera"); Application.Quit(1); yield break; }
        var orbit=cam.GetComponent<OrbitCamera>(); if(orbit!=null) orbit.enabled=false;
        var modelTarget=loader.CurrentModel.transform.position+Vector3.up*.53f;
        var cameraOffset=cam.transform.position-modelTarget;
        var faceRenderer=loader.CurrentModel.GetComponentsInChildren<Renderer>(true)
            .FirstOrDefault(r=>string.Equals(r.name,"face",StringComparison.OrdinalIgnoreCase));
        var faceForward=faceRenderer!=null ? faceRenderer.transform.forward : loader.CurrentModel.transform.forward;
        var horizontalOffset=Vector3.ProjectOnPlane(cameraOffset,Vector3.up);
        if(horizontalOffset.sqrMagnitude<0.001f) horizontalOffset=Vector3.ProjectOnPlane(-cam.transform.forward,Vector3.up);
        var frontDot=Vector3.Dot(horizontalOffset.normalized,faceForward);
        if(frontDot<0f) horizontalOffset=-horizontalOffset;
        cam.transform.position=modelTarget+horizontalOffset+Vector3.up*cameraOffset.y;
        cam.transform.LookAt(modelTarget);
        // Preserve Viewer-supplied framing distance/elevation; rotate only
        // around the model center so the comparison shows the face, not the back.
        var width=Mathf.Max(1,Screen.width);
        var height=Mathf.Max(1,Screen.height);
        // Odd dimensions and two levels exercise both the down and up paths.
        var offscreenProbe = Environment.GetCommandLineArgs().Contains("-prismOffscreenProbe");
        if (softOverlayProbe && offscreenProbe) { width = 1409; height = 427; }
        // Explicit diagnostic target for sessions where a minimized/hidden
        // Player does not present a readable swapchain. The normal URP camera
        // and end-camera character compositor both render into this target.
        RenderTexture diagnosticTarget = null;
        if (offscreenProbe)
        {
            diagnosticTarget = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            diagnosticTarget.Create();
            cam.targetTexture = diagnosticTarget;
        }
        if (softOverlayProbe)
        {
            cam.GetUniversalAdditionalCameraData().renderPostProcessing = false;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(.12f, .14f, .16f, 1f);
        }
        var wardrobeUi = wardrobeLightingProbe ? FindFirstObjectByType<ViewerUI>() : null;
        var wardrobeCameraData = wardrobeLightingProbe ? cam.GetUniversalAdditionalCameraData() : null;
        int wardrobePriorMask = 0;
        if (wardrobeLightingProbe)
        {
            if (wardrobeUi == null || !wardrobeCameraData.renderPostProcessing || !cam.allowHDR)
            {
                Debug.LogError("[WardrobeLightingPlayer] Standalone default did not enable post-processing");
                Application.Quit(1);
                yield break;
            }
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(.12f, .14f, .16f, 1f);
        }
        Bloom clothBloom = null;
        if (clothProbe)
        {
            var volume = GameObject.Find("Prism CostumeChange Post-process Volume")?.GetComponent<Volume>();
            if (volume == null || !volume.sharedProfile.TryGet(out clothBloom) ||
                !cam.allowHDR || !cam.GetUniversalAdditionalCameraData().renderPostProcessing)
            {
                Debug.LogError("[ClothCompositeProbe] Setup did not enable wardrobe lighting and HDR");
                Application.Quit(1);
                yield break;
            }
            // Use the same light, HDR, materials and frozen pose for both
            // routes, disabling only Bloom for the neutral visual comparison.
        }
        ColorAdjustments postProbeExposure = null;
        UniversalAdditionalCameraData postCamera = null;
        if (postCompositeProbe)
        {
            if (diagnosticTarget == null)
            {
                Debug.LogError("[PostCompositeProbe] Requires an offscreen target");
                Application.Quit(1);
                yield break;
            }
            var host = new GameObject("__ExposureProbeVolume");
            var volume = host.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 1000f;
            volume.profile = ScriptableObject.CreateInstance<VolumeProfile>();
            postProbeExposure = volume.profile.Add<ColorAdjustments>();
            postProbeExposure.postExposure.Override(0f);
            // Disable the template profile's other effects in this isolated
            // probe so zero exposure is a neutral control.
            volume.profile.Add<Bloom>().intensity.Override(0f);
            volume.profile.Add<Vignette>().intensity.Override(0f);
            volume.profile.Add<Tonemapping>().mode.Override(TonemappingMode.None);
            volume.profile.Add<MotionBlur>().intensity.Override(0f);
            postCamera = cam.GetUniversalAdditionalCameraData();
            postCamera.volumeLayerMask |= 1 << host.layer;
            cam.allowHDR = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(.12f, .14f, .16f, 1f);
        }
        Debug.Log($"[ShadowSceneProbe] camera={cam.name} enabled={cam.enabled} active={cam.gameObject.activeInHierarchy} target={(cam.targetTexture != null ? cam.targetTexture.name : "backbuffer")} screen={width}x{height} position={cam.transform.position:F2} forward={cam.transform.forward:F2} faceForward={faceForward:F2} frontDot={frontDot:F3} pipeline={GraphicsSettings.currentRenderPipeline}");
        var pixels=new Texture2D(width,height,TextureFormat.RGB24,false);
        var outlineProbe=Environment.GetCommandLineArgs().Contains("-prismOutlineEffectsProbe");
        var eyes = loader.CurrentModel.GetComponentsInChildren<Renderer>(true)
            .Where(r => r != null && r.name.IndexOf("eyesclera", StringComparison.OrdinalIgnoreCase) >= 0)
            .Select(r => r.gameObject).Distinct().ToArray();
        var faceParts = loader.CurrentModel.GetComponentsInChildren<Renderer>(true)
            .Where(r => r != null && (r.name.IndexOf("face", StringComparison.OrdinalIgnoreCase) >= 0 ||
                r.name.IndexOf("eye", StringComparison.OrdinalIgnoreCase) >= 0 ||
                r.name.IndexOf("cheek", StringComparison.OrdinalIgnoreCase) >= 0))
            .Select(r => r.gameObject).Distinct().ToArray();
        var facePartsActive = faceParts.Select(o => o.activeSelf).ToArray();
        var cheekRenderer = loader.CurrentModel.GetComponentsInChildren<Renderer>(true)
            .FirstOrDefault(r => r != null && string.Equals(r.name, "cheek", StringComparison.OrdinalIgnoreCase));
        var cheekMaterial = cheekRenderer != null ? cheekRenderer.sharedMaterial : null;
        var cheekColor = cheekMaterial != null && cheekMaterial.HasProperty("_Color") ? cheekMaterial.GetColor("_Color") : Color.white;
        var faceController = loader.CurrentModel.GetComponent<PrismFacialController>();
        if ((faceExpressionProbe || eyeClosureProbe || cheekCompareProbe || mouthProbe || softOverlayProbe ||
                wardrobeLightingProbe || clothProbe || hairProjectionProbe) && faceController != null)
            faceController.AutoBlink = false;
        if (eyeClosureProbe)
        {
            if (faceController == null || !faceController.IsReady || eyes.Length != 2)
            {
                Debug.LogError("[EyeClosureProbe] Required eye rig missing");
                Application.Quit(1);
                yield break;
            }
            faceController.ResetExpression();
        }
        Renderer faceClose = null;
        if (hairProjectionProbe)
        {
            var face = loader.CurrentHead.GetComponentsInChildren<Renderer>().Single(r => r.name == "face_close");
            modelTarget = face.bounds.center + Vector3.up * .025f;
            cam.transform.position = modelTarget + Vector3.ProjectOnPlane(cameraOffset, Vector3.up).normalized * .92f;
            cam.transform.LookAt(modelTarget);
        }
        if (faceExpressionProbe || eyeClosureProbe || cheekCompareProbe || mouthProbe)
        {
            faceClose = loader.CurrentModel.GetComponentsInChildren<Renderer>(true)
                .FirstOrDefault(r => r != null && string.Equals(r.name, "face_close", StringComparison.OrdinalIgnoreCase));
            if (faceClose != null)
            {
                modelTarget = faceClose.bounds.center;
                horizontalOffset = horizontalOffset.normalized * 1.2f;
                if (eyeClosureProbe)
                    horizontalOffset = Vector3.ProjectOnPlane(faceForward, Vector3.up).normalized * .85f;
                cam.transform.position = modelTarget + horizontalOffset;
                cam.transform.LookAt(modelTarget);
            }
        }
        var mouthMask = mouthProbe ? loader.CurrentHead.GetComponentsInChildren<Renderer>(true)
            .FirstOrDefault(r => r.name == "mouth_hole") : null;
        if (mouthProbe && (mouthMask == null || faceClose == null || faceController == null || !faceController.IsReady))
        {
            Debug.LogError("[MouthProbe] required head rig or mouth mask missing");
            Application.Quit(1);
            yield break;
        }
        var mouthLive = mouthProbe && loader.CurrentCharacterId == "18";
        var mouthPlayer = AnimationPlayer.Instance;
        var oralParts = oralProbe ? loader.CurrentHead.GetComponentsInChildren<Renderer>(true)
            .Where(r => r.name is "teeth" or "tongue").ToArray() : Array.Empty<Renderer>();
        var oralOutline = GameRenderParity.OutlineEnabled;
        var oralShadow = PrismCharSelfShadow.Enabled;
        if (oralProbe && oralParts.Length != 2)
        {
            Debug.LogError("[OralDetailProbe] Original teeth/tongue renderers not available");
            Application.Quit(1);
            yield break;
        }
        if (eyeDepthProbe) Debug.Log("[ShadowSceneProbe] eyeDepth renderers=" + eyes.Length);
        var phases = hairProjectionProbe ? new[] { "fringe_off", "fringe_on", "fringe_off_again" }
            : eyeClosureProbe
            ? new[]{"eyes_open", "eyes_half", "eyes_half_noeye", "eyes_closed", "eyes_closed_noeye",
                    "eyes_left", "eyes_left_noeye", "eyes_right", "eyes_right_noeye", "eyes_smile",
                    "eyes_open_again", "eyes_blink_peak"}
            : clothProbe
            ? new[]{"cloth_front_late", "cloth_front_early", "cloth_nudge_late", "cloth_nudge_early",
                    "cloth_turn_late", "cloth_turn_early", "cloth_turn_bloom"}
            : softOverlayProbe
            ? new[]{"soft_off", "soft_zero", "soft_on", "soft_off_again"}
            : wardrobeLightingProbe ? new[]{"wardrobe_default", "wardrobe_off", "wardrobe_on", "wardrobe_off_again"}
            : skinMasterProbe ? new[]{"skin_master"}
            : postCompositeProbe
            ? new[]{"legacy_neutral", "legacy_exposure", "early_neutral", "early_exposure", "early_no_model"}
            : oralProbe
            ? new[]{"a_all", "a_no_teeth", "a_no_tongue", "a_no_both", "a_no_outline", "a_no_shadow",
                    "i_all", "i_no_teeth", "i_no_tongue", "i_no_both", "closed_all", "closed_no_both"}
            : mouthProbe
            ? (mouthLive ? new[]{"mouth_closed", "mouth_a", "mouth_a_no_mask", "mouth_closed_again", "live_silent", "live_mouth"}
                         : new[]{"mouth_closed", "mouth_a", "mouth_a_no_mask", "mouth_closed_again"})
            : skyboxProbe ? new[]{"skybox_on", "skybox_off", "skybox_restored"} : cheekCompareProbe ? new[]{"default", "blush_on", "blush_off", "shadow_off", "shadow_on"} : faceExpressionProbe ? new[]{"open", "closed", "open_again"} : facePartsProbe ? new[]{"all", "no_eyesclera", "no_face_close", "no_face", "no_eyelash", "no_cheek", "blush_zero", "blush_full", "blush_manual_on", "blush_manual_off"} : eyeDepthProbe ? new[]{"front_eyes", "front_noeyes", "rear_eyes", "rear_noeyes"} : nativeCaptureProbe ? new[]{"native"} : outlineProbe
            ? new[]{"unsorted","outline_off","outline_on"}
            : pathAbProbe ? new[]{"endcamera","prepost"}
            : prePostProbe ? new[]{"off"} : new[]{"off","v93","v94"};
        foreach(var phase in phases)
        {
            if (hairProjectionProbe)
                PrismSceneVisibilityProbe.ProbeSuppressSosFringeShadow = phase != "fringe_on";
            if (eyeClosureProbe)
            {
                var close = phase.StartsWith("eyes_closed", StringComparison.Ordinal) ? 1f :
                    phase.StartsWith("eyes_half", StringComparison.Ordinal) ? .5f : 0f;
                var smile = phase == "eyes_smile" ? 1f : 0f;
                faceController.SetEyes(phase.StartsWith("eyes_left", StringComparison.Ordinal) ? 1f : close,
                    phase.StartsWith("eyes_right", StringComparison.Ordinal) ? 1f : close, smile, smile);
                foreach (var eye in eyes) eye.SetActive(!phase.EndsWith("_noeye", StringComparison.Ordinal));
                for (var i = 0; i < transforms.Length; i++)
                {
                    positions[i] = transforms[i].localPosition;
                    rotations[i] = transforms[i].localRotation;
                    scales[i] = transforms[i].localScale;
                }
            }
            if (clothProbe)
            {
                var angle = phase.StartsWith("cloth_turn_", StringComparison.Ordinal) ? 26f :
                    phase.StartsWith("cloth_nudge_", StringComparison.Ordinal) ? 7f : 0f;
                var direction = Quaternion.AngleAxis(angle, Vector3.up) * faceForward.normalized;
                cam.transform.position = modelTarget + direction * 5.8f + Vector3.up * .85f;
                cam.transform.LookAt(modelTarget + Vector3.up * .27f);
                RecoveredPrismRendererFeature.CompositeBeforePostProcessing = !phase.EndsWith("_late", StringComparison.Ordinal);
                clothBloom.intensity.Override(phase.EndsWith("_bloom", StringComparison.Ordinal) ? 1f : 0f);
            }
            if (wardrobeLightingProbe && phase != "wardrobe_default")
            {
                wardrobeUi.SetGameWardrobeLighting(phase == "wardrobe_on");
                if (phase == "wardrobe_off") wardrobePriorMask = wardrobeCameraData.volumeLayerMask.value;
            }
            if (softOverlayProbe)
            {
                PrismSoftOverlayPreview.Requested = phase is "soft_zero" or "soft_on";
                PrismSoftOverlayPreview.ProbeWeight = phase == "soft_zero" ? 0f : null;
            }
            if (postCompositeProbe)
            {
                RecoveredPrismRendererFeature.CompositeBeforePostProcessing = phase.StartsWith("early_", StringComparison.Ordinal);
                postCamera.renderPostProcessing = phase != "legacy_neutral";
                postProbeExposure.postExposure.Override(phase.EndsWith("_exposure", StringComparison.Ordinal) ? -2f : 0f);
                loader.CurrentModel.SetActive(phase != "early_no_model");
            }
            if (mouthProbe)
            {
                mouthMask.gameObject.SetActive(phase != "mouth_a_no_mask");
                if (phase.StartsWith("live_", StringComparison.Ordinal))
                {
                    if (phase == "live_silent")
                    {
                        mouthPlayer.Play("QMBZICCZPBSFEOK47R2ASUXF64", "019_FuySOS", requireHumanoid: true);
                        if (!mouthPlayer.BeginExternalBakeCapture(loader.CurrentModel))
                        {
                            Debug.LogError("[MouthProbe] could not seek the original Live clip");
                            Application.Quit(1);
                            yield break;
                        }
                        faceController.AutoBlink = false;
                    }
                    // Recovered fuysos_fuyuko table: A opens on frame 347, with 10-frame offset.
                    var t = phase == "live_mouth" ? 337.5f / 60f : 0f;
                    mouthPlayer.EvaluateExternalBakeSample(t);
                    yield return null;
                    yield return null;
                    var a = faceController.GetParameter("Mouth_A");
                    if (!faceController.IsMouthDriven || (phase == "live_mouth" ? a < .7f : a > .05f))
                    {
                        Debug.LogError($"[MouthProbe] game LipSync did not reach the face: {phase} A={a} owned={faceController.IsMouthDriven}");
                        Application.Quit(1);
                        yield break;
                    }
                    modelTarget = faceClose.bounds.center;
                    cam.transform.position = modelTarget + horizontalOffset;
                    cam.transform.LookAt(modelTarget);
                }
                else if (oralProbe)
                {
                    var noBoth = phase.EndsWith("_no_both", StringComparison.Ordinal);
                    foreach (var part in oralParts)
                        part.gameObject.SetActive(!noBoth && !phase.EndsWith("_no_" + part.name, StringComparison.Ordinal));
                    GameRenderParity.OutlineEnabled = oralOutline && phase != "a_no_outline";
                    PrismCharSelfShadow.Enabled = oralShadow && phase != "a_no_shadow";
                    faceController.SetMouth(phase.StartsWith("a_", StringComparison.Ordinal) ? "Mouth_A" :
                        phase.StartsWith("i_", StringComparison.Ordinal) ? "Mouth_I" : null);
                    faceController.ApplyNow();
                }
                else
                {
                    faceController.SetMouth(phase == "mouth_a" || phase == "mouth_a_no_mask" ? "Mouth_A" : null);
                    faceController.ApplyNow();
                }
                for (var i = 0; i < transforms.Length; i++)
                {
                    positions[i] = transforms[i].localPosition;
                    rotations[i] = transforms[i].localRotation;
                    scales[i] = transforms[i].localScale;
                }
                Debug.Log($"[MouthProbe] phase={phase} A={faceController.GetParameter("Mouth_A")} mask={mouthMask.gameObject.activeInHierarchy}");
            }
            if (skyboxProbe)
            {
                if (orbit == null) { Debug.LogError("[SkyboxProbe] missing orbit camera"); Application.Quit(1); yield break; }
                orbit.SkyboxEnabled = phase != "skybox_off";
                var sky = RenderSettings.skybox;
                Debug.Log("[SkyboxProbe] phase=" + phase + " clear=" + cam.clearFlags +
                    " material=" + (sky != null ? sky.name : "null") +
                    " shader=" + (sky != null && sky.shader != null ? sky.shader.name : "null") +
                    " supported=" + (sky != null && sky.shader != null && sky.shader.isSupported) +
                    " ambient=" + RenderSettings.ambientMode);
            }
            if (cheekCompareProbe)
            {
                if (phase == "blush_on") loader.HeadBlushVisible = true;
                else if (phase == "blush_off") loader.HeadBlushVisible = false;
                else if (phase == "shadow_off") PrismCharSelfShadow.Enabled = false;
                else if (phase == "shadow_on") PrismCharSelfShadow.Enabled = true;
                Debug.Log("[CheekCompareProbe] cameraNear=" + cam.nearClipPlane + " far=" + cam.farClipPlane + " reversed=" + SystemInfo.usesReversedZBuffer);
                Debug.Log("[CheekCompareProbe] phase=" + phase + " blush=" + loader.HeadBlushVisible + " shadow=" + PrismCharSelfShadow.Enabled);
                if (cheekMaterial != null)
                    Debug.Log("[CheekCompareProbe] material=" + cheekMaterial.name + " queue=" + cheekMaterial.renderQueue +
                        " lightInfluence=" + cheekMaterial.GetFloat("_LightInfluence") + " color=" + cheekMaterial.GetColor("_Color").ToString("F3"));
                if (!clothProbe) RecoveredPrismRendererFeature.InvalidateDrawList();
            }
            if (faceExpressionProbe && faceController != null)
            {
                var closed = phase == "closed" ? 1f : 0f;
                faceController.SetEyes(closed, closed);
                if (loader.CurrentFaceAnimator != null) loader.CurrentFaceAnimator.Update(0f);
                for (var i = 0; i < transforms.Length; i++)
                {
                    positions[i] = transforms[i].localPosition;
                    rotations[i] = transforms[i].localRotation;
                    scales[i] = transforms[i].localScale;
                }
                Debug.Log("[FaceExpressionProbe] phase=" + phase + " controllerReady=" + faceController.IsReady);
                RecoveredPrismRendererFeature.InvalidateDrawList();
            }
            if (facePartsProbe)
            {
                if (phase == "blush_manual_on") loader.HeadBlushVisible = true;
                if (phase == "blush_manual_off") loader.HeadBlushVisible = false;
                Debug.Log("[FacePartsProbe] phase=" + phase + " headBlush=" + loader.HeadBlushVisible + " available=" + loader.HasHeadBlushOverlay);
                var hidden = phase.StartsWith("no_", StringComparison.Ordinal) ? phase.Substring(3) : "";
                for (var i = 0; i < faceParts.Length; i++)
                {
                    var name = faceParts[i].name;
                    var matches = hidden == "face" ? string.Equals(name, "face", StringComparison.OrdinalIgnoreCase) :
                        hidden.Length > 0 && name.IndexOf(hidden, StringComparison.OrdinalIgnoreCase) >= 0;
                    faceParts[i].SetActive(facePartsActive[i] && !matches);
                    if (matches) Debug.Log("[FacePartsProbe] hidden=" + name + " wasActive=" + facePartsActive[i]);
                }
                if (cheekMaterial != null && cheekMaterial.HasProperty("_Color"))
                {
                    var color = cheekColor;
                    if (phase == "blush_zero") color.a = 0f;
                    else if (phase == "blush_full") color.a = 1f;
                    cheekMaterial.SetColor("_Color", color);
                    Debug.Log("[FacePartsProbe] phase=" + phase + " blush=" + color.ToString("F3") +
                        " blend=" + cheekMaterial.GetFloat("_BlendSrcFactor") + "/" + cheekMaterial.GetFloat("_BlendDstFactor"));
                }
                RecoveredPrismRendererFeature.InvalidateDrawList();
            }
            if (eyeDepthProbe)
            {
                var rear = phase.StartsWith("rear", StringComparison.Ordinal);
                cam.transform.position = modelTarget + (rear ? -horizontalOffset : horizontalOffset) + Vector3.up * cameraOffset.y;
                cam.transform.LookAt(modelTarget);
                var showEyes = !phase.EndsWith("noeyes", StringComparison.Ordinal);
                foreach (var eye in eyes) eye.SetActive(showEyes);
                RecoveredPrismRendererFeature.InvalidateDrawList();
            }
            if(pathAbProbe)
            {
                var prePostPhase=phase=="prepost";
                RecoveredPrismRendererFeature.CompositeBeforePostProcessing = prePostPhase;
                RecoveredPrismRendererFeature.UseEndCameraOverlay=!prePostPhase;
                RecoveredPrismRendererFeature.SuppressUrpForRenderGraphFallback=prePostPhase;
                Debug.Log("[ShadowSceneProbe] phaseRoute="+phase+" useEndCamera="+RecoveredPrismRendererFeature.UseEndCameraOverlay+
                          " suppressUrpForRenderGraph="+RecoveredPrismRendererFeature.SuppressUrpForRenderGraphFallback);
            }
            var preserveShadow = nativeCaptureProbe || eyeDepthProbe || facePartsProbe || faceExpressionProbe ||
                mouthProbe || cheekCompareProbe || postCompositeProbe || softOverlayProbe || skinMasterProbe || clothProbe ||
                eyeClosureProbe || hairProjectionProbe;
            var shadow=preserveShadow ? PrismCharSelfShadow.Enabled : phase=="v93" || phase=="v94";
            if (!preserveShadow)
            {
                PrismCharSelfShadow.Enabled=shadow;
                PrismCharSelfShadow.ReceiverNormalBias=phase=="v93" ? 1f : 1.85f;
            }
            if(outlineProbe)
            {
                GameRenderParity.OutlineEnabled=phase=="outline_on";
                RecoveredPrismRendererFeature.RespectMaterialRenderQueue=phase!="unsorted";
                RecoveredPrismRendererFeature.InvalidateDrawList();
            }
            if (phase == "eyes_blink_peak")
            {
                faceController.AutoBlink = true;
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                do
                {
                    yield return new WaitForEndOfFrame();
                    if (stopwatch.Elapsed.TotalSeconds > 7)
                    {
                        Debug.LogError("[EyeClosureProbe] Auto-blink never reached terminal closure");
                        Application.Quit(1);
                        yield break;
                    }
                } while (loader.CurrentFaceAnimator.GetFloat("EyeLClose") < 1f ||
                         loader.CurrentFaceAnimator.GetFloat("EyeRClose") < 1f);
            }
            else for(var frame=0;frame<4;frame++)
            {
                for(var i=0;i<transforms.Length;i++)
                {
                    transforms[i].localPosition=positions[i]; transforms[i].localRotation=rotations[i]; transforms[i].localScale=scales[i];
                }
                RecoveredPrismRendererFeature.InvalidateDrawList();
                yield return new WaitForEndOfFrame();
            }
            if (nativeCaptureProbe && ((eyeDepthProbe && phase == "front_eyes") ||
                (cheekCompareProbe && phase == "default") || (facePartsProbe && phase == "all") ||
                (faceExpressionProbe && phase == "open") ||
                (skyboxProbe && phase == "skybox_on") ||
                (!eyeDepthProbe && !cheekCompareProbe && !facePartsProbe && !faceExpressionProbe && !skyboxProbe)))
            {
                // Give the external RenderDoc target-control script time to capture
                // the settled production path, with its actual effects enabled.
                Debug.Log("[ShadowSceneProbe] CAPTURE_READY native");
                yield return new WaitForSecondsRealtime(12f);
                yield return new WaitForEndOfFrame();
            }
            // Read the real Player backbuffer after URP and the end-camera
            // force-draw/composite hook have finished; do not issue a secondary
            // camera request or redirect the preview camera to an offscreen RT.
            if (diagnosticTarget != null)
            {
                // Hidden desktop sessions may omit camera rendering entirely.
                // An explicit diagnostic request still invokes the same main
                // camera's URP passes and end-camera compositor.
                if (postCompositeProbe || wardrobeLightingProbe || clothProbe || hairProjectionProbe)
                {
                    // Unity's SingleCameraRequest bypasses the normal camera
                    // loop's Volume update. Use StandardRequest here so each
                    // exposure change is actually applied to the render.
                    RenderPipeline.SubmitRenderRequest(cam, new RenderPipeline.StandardRequest
                    {
                        destination = diagnosticTarget
                    });
                }
                else
                {
                    RenderPipeline.SubmitRenderRequest(cam, new UniversalRenderPipeline.SingleCameraRequest
                    {
                        destination = diagnosticTarget
                    });
                }
            }
            if (eyeClosureProbe)
            {
                var rig = loader.CurrentFaceAnimator;
                Debug.Log($"[EyeClosureProbe] phase={phase} params={rig.GetFloat("EyeLClose"):F3}/{rig.GetFloat("EyeRClose"):F3} " +
                    $"poseT={rig.GetCurrentAnimatorStateInfo(2).normalizedTime:F3}/{rig.GetCurrentAnimatorStateInfo(3).normalizedTime:F3}");
                foreach (var part in loader.CurrentHead.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(r => r.name.StartsWith("eye_hole_", StringComparison.Ordinal) ||
                        r.name.StartsWith("eyelash_", StringComparison.Ordinal) || r.name == "face_close"))
                {
                    Debug.Log($"[EyeClosureProbe] mesh={part.name} current=" + string.Join(",", Enumerable.Range(0, part.sharedMesh.blendShapeCount)
                        .Select(i => (i, w: part.GetBlendShapeWeight(i))).Where(x => x.w > .01f)
                        .Select(x => $"{unchecked((uint)Animator.StringToHash(part.sharedMesh.GetBlendShapeName(x.i)))}:{x.w:F3}")));
                }
            }
            if (postCompositeProbe)
            {
                var queued = RecoveredPrismRendererFeature.LastPrePostCompositeFrame == Time.frameCount;
                var expected = phase is "early_neutral" or "early_exposure";
                if (queued != expected)
                {
                    Debug.LogError($"[PostCompositeProbe] unexpected native route phase={phase} early={queued}");
                    Application.Quit(1);
                    yield break;
                }
                Debug.Log($"[PostCompositeProbe] phase={phase} early={queued} exposure={postProbeExposure.postExposure.value}");
            }
            if (softOverlayProbe)
            {
                var overlay = PrismSoftOverlayPreview.LastCompositeFrame == Time.frameCount;
                var early = RecoveredPrismRendererFeature.LastPrePostCompositeFrame == Time.frameCount;
                var expected = PrismSoftOverlayPreview.Requested;
                Debug.Log($"[SoftOverlayPlayer] phase={phase} early={early} overlay={overlay} levels={PrismSoftOverlayPreview.LastLevelCount}");
                if (overlay != expected || !early || (overlay && offscreenProbe && PrismSoftOverlayPreview.LastLevelCount != 2))
                {
                    Debug.LogError("[SoftOverlayPlayer] Native compositor or pyramid did not use the expected route");
                    Application.Quit(1);
                    yield break;
                }
            }
            if (wardrobeLightingProbe)
            {
                var isOn = phase is "wardrobe_default" or "wardrobe_on";
                var early = RecoveredPrismRendererFeature.LastPrePostCompositeFrame == Time.frameCount;
                var stack = VolumeManager.instance.stack;
                var bloom = stack.GetComponent<Bloom>();
                var vignette = stack.GetComponent<Vignette>().intensity.value;
                var tonemapping = stack.GetComponent<Tonemapping>().mode.value;
                var motionBlur = stack.GetComponent<MotionBlur>().intensity.value;
                var lightDirection = (Vector3)RecoveredPrismShaderGlobals.MainLightPosition;
                var sky = RenderSettings.ambientSkyColor;
                var light = RenderSettings.sun;
                Debug.Log($"[WardrobeLightingPlayer] phase={phase} early={early} post={wardrobeCameraData.renderPostProcessing} " +
                    $"key={lightDirection:F4} keyIntensity={light.intensity:F3} sky={sky:F4} " +
                    $"bloom={bloom?.intensity.value} threshold={bloom?.threshold.value} scatter={bloom?.scatter.value} " +
                    $"highQuality={bloom?.highQualityFiltering.value} vignette={vignette} tonemapping={tonemapping} blur={motionBlur}");
                if (!early || wardrobeCameraData.renderPostProcessing != isOn || cam.allowHDR != isOn ||
                    (!isOn && wardrobeCameraData.volumeLayerMask.value != wardrobePriorMask) ||
                    (isOn && (Mathf.Abs(light.intensity - 1f) > 1e-5f ||
                        (sky - PrismWardrobeLighting.Sky).maxColorComponent > 1e-5f ||
                        bloom == null || Mathf.Abs(bloom.intensity.value - 1f) > 1e-5f ||
                        Mathf.Abs(bloom.threshold.value - 1.2f) > 1e-5f || Mathf.Abs(bloom.scatter.value - .7f) > 1e-5f ||
                        bloom.highQualityFiltering.value || vignette != 0f || tonemapping != TonemappingMode.None || motionBlur != 0f)))
                {
                    Debug.LogError("[WardrobeLightingPlayer] Scene or camera inputs did not match");
                    Application.Quit(1);
                    yield break;
                }
            }
            if (clothProbe)
            {
                var early = RecoveredPrismRendererFeature.LastPrePostCompositeFrame == Time.frameCount;
                var expectedEarly = !phase.EndsWith("_late", StringComparison.Ordinal);
                var bloom = VolumeManager.instance.stack?.GetComponent<Bloom>();
                var expectedBloom = phase.EndsWith("_bloom", StringComparison.Ordinal) ? 1f : 0f;
                if (early != expectedEarly || bloom == null || bloom.intensity.value != expectedBloom)
                {
                    Debug.LogError($"[ClothCompositeProbe] Unexpected route phase={phase} early={early} bloom={bloom?.intensity.value}");
                    Application.Quit(1);
                    yield break;
                }
                Debug.Log($"[ClothCompositeProbe] phase={phase} early={early} bloom={bloom.intensity.value}");
            }
            var previous=RenderTexture.active; RenderTexture.active=diagnosticTarget;
            pixels.ReadPixels(new Rect(0,0,width,height),0,0); pixels.Apply(); RenderTexture.active=previous;
            var rgba=pixels.GetPixels32();
            if (diagnosticTarget != null && SystemInfo.graphicsUVStartsAtTop)
            {
                var upright = new Color32[rgba.Length];
                for (var row = 0; row < height; row++)
                    Array.Copy(rgba, row * width, upright, (height - 1 - row) * width, width);
                rgba = upright;
                pixels.SetPixels32(rgba);
                pixels.Apply();
            }
            File.WriteAllBytes(Path.Combine(output,"shadow_"+phase+".png"),pixels.EncodeToPNG());
            if (oralProbe && phase == "a_all")
            {
                foreach (var part in oralParts)
                {
                    var mat = part.sharedMaterial;
                    Debug.Log($"[OralDetailProbe] renderer={part.name} enabled={part.enabled} material={mat.name} " +
                        $"texture={mat.GetTexture("_MainTex")?.name} queue={mat.renderQueue} " +
                        $"zWrite={mat.GetFloat("_ZWrite")} blend={mat.GetFloat("_BlendSrcFactor")}/{mat.GetFloat("_BlendDstFactor")} " +
                        $"alphaClip={mat.IsKeywordEnabled("_ALPHATEST_ON")} shade={mat.GetFloat("_ShadeOn")}");
                }
            }
            var visiblePixelCount = 0;
            var xMin=width/4; var xMax=width*3/4;
            var yMin=height/10; var yMax=height*9/10;
            for (var y=yMin;y<yMax;y++) for (var x=xMin;x<xMax;x++)
            {
                var c=rgba[y*width+x];
                if (c.r>48 || c.g>48 || c.b>48) visiblePixelCount++;
            }
            Debug.Log($"[ShadowSceneProbe] readback phase={phase} size={width}x{height} centerNonBackgroundPixels={visiblePixelCount}/{(xMax-xMin)*(yMax-yMin)} path={(diagnosticTarget != null ? "camera-target" : "player-backbuffer")}");
            if (skinMasterProbe && (visiblePixelCount < 1000 || !VerifySkinMaster(loader, skinMasterDress)))
            {
                Debug.LogError("[SkinMasterPlayer] Missing palette, original map, or visible rendered model");
                Application.Quit(1);
                yield break;
            }
            if (phase == "off" || phase == "endcamera" || nativeCaptureProbe)
            {
                var skin = loader.CurrentModel.GetComponentsInChildren<Renderer>(true)
                    .SelectMany(r => r.sharedMaterials)
                    .FirstOrDefault(m => m != null && m.HasProperty("_MainTex") && m.GetTexture("_MainTex") != null &&
                        m.GetTexture("_MainTex").name.IndexOf("_bodyskin_", StringComparison.OrdinalIgnoreCase) >= 0);
                Debug.Log("[ShadowSceneProbe] lightState ambientMode=" + RenderSettings.ambientMode +
                          " ambientLight=" + RenderSettings.ambientLight.ToString("F3") +
                          " ambientSky=" + RenderSettings.ambientSkyColor.ToString("F3") +
                          " prismAmbient=" + Shader.GetGlobalVector("_SaturateLightColorAmbientSky").ToString("F3") +
                          " mainPosition=" + RecoveredPrismShaderGlobals.MainLightPosition.ToString("F3") +
                          " mainColor=" + RecoveredPrismShaderGlobals.MainLightColor.ToString("F3"));
                if (skin != null)
                {
                    var main = skin.HasProperty("_MainTex") ? skin.GetTexture("_MainTex") : null;
                    var shade = skin.HasProperty("_ShadeTex") ? skin.GetTexture("_ShadeTex") : null;
                    Debug.Log("[ShadowSceneProbe] skinState name=" + skin.name +
                              " main=" + (main != null ? main.name : "NULL") +
                              " shade=" + (shade != null ? shade.name : "NULL") +
                              " dark=" + skin.GetVector("_DarkColor").ToString("F3") +
                              " bright=" + skin.GetVector("_BrightColor").ToString("F3") +
                              " shadeOn=" + skin.GetFloat("_ShadeOn").ToString("F2") +
                              " shadeEffect=" + skin.GetFloat("_ShadeEffect").ToString("F2") +
                              " lightInfluence=" + skin.GetFloat("_LightInfluence").ToString("F2") +
                              " characterIndex=" + skin.GetFloat("_CharacterIndex").ToString("F2"));
                }
            }
            Debug.Log($"[ShadowSceneProbe] phase={phase} mapValid={PrismCharSelfShadow.MapValidThisFrame} receiverNormalBias={PrismCharSelfShadow.ReceiverNormalBias}");
            foreach(var r in loader.CurrentModel.GetComponentsInChildren<Renderer>(true))
                foreach(var m in r.sharedMaterials)
                    if(m!=null) Debug.Log($"[ShadowSceneProbe] shadow={shadow} renderer={r.name} material={m.name} shader={m.shader.name} receive={m.IsKeywordEnabled("_PRISM_RECEIVE_SELF_SHADOW")} caster={m.FindPass("PRISMSELFSHADOWCASTER")}");
        }
        if (wardrobeLightingProbe)
        {
            wardrobeUi.SetGameWardrobeLighting(true);
            var entry = db.GetGameScenes().First(e => CharacterDatabase.GetSceneContainerPath(e)
                .EndsWith("stage_001701.prefab", StringComparison.OrdinalIgnoreCase));
            loader.LoadScene(entry);
            var sceneDeadline = Time.realtimeSinceStartup + 20f;
            while (loader.IsSceneLoadPending && Time.realtimeSinceStartup < sceneDeadline) yield return null;
            var sceneKey = loader.SceneLighting?.AuthoredKey;
            if (loader.SceneLoadState != PrismSceneLoadState.Loaded || sceneKey == null || RenderSettings.sun != sceneKey ||
                wardrobeCameraData.renderPostProcessing || wardrobeCameraData.volumeLayerMask.value != wardrobePriorMask)
            {
                Debug.LogError("[WardrobeLightingPlayer] Scene did not replace wardrobe lighting: " + loader.SceneLoadMessage);
                Application.Quit(1);
                yield break;
            }
            loader.ClearScene();
            yield return null;
            if (loader.CurrentScene != null || RenderSettings.sun == null || RenderSettings.sun == sceneKey ||
                !wardrobeCameraData.renderPostProcessing || !Mathf.Approximately(RenderSettings.sun.intensity, 1f))
            {
                Debug.LogError("[WardrobeLightingPlayer] Clearing stage did not restore the wardrobe default");
                Application.Quit(1);
                yield break;
            }
            Debug.Log("[WardrobeLightingPlayer] PASS default on, real stage light on with wardrobe Bloom off, clear restored wardrobe");
        }
        if (hairProjectionProbe)
            PrismSceneVisibilityProbe.ProbeSuppressSosFringeShadow = false;
        Destroy(pixels);
        if (diagnosticTarget != null)
        {
            cam.targetTexture = null;
            diagnosticTarget.Release();
            Destroy(diagnosticTarget);
        }
        Debug.Log("[ShadowSceneProbe] COMPLETE " + output);
        Application.Quit(0);
    }

    private static bool VerifySkinMaster(CharacterLoader loader, string dress)
    {
        if (loader.CurrentCharacterId != "24" || !PrismCharacterSkinColors.TryGet(24, out var master))
            return false;
        var body = loader.CurrentModel.GetComponentsInChildren<PRISM.DressMetaComponent>(true)
            .Where(d => d.MeshRenderers != null)
            .SelectMany(d => d.MeshRenderers)
            .Select(r => r != null ? r.sharedMaterial : null)
            .Where(m => m != null && PrismCharacterSkinColors.IsDressSkinPrimary(m.name)).Distinct().ToArray();
        var face = loader.CurrentHead.GetComponentsInChildren<Renderer>(true)
            .Select(r => r.sharedMaterial)
            .Where(m => m != null && m.name is "M_face" or "M_face (Instance)").Distinct().ToArray();
        var main = dress == "0301" ? "00_bodyskin_00_col" : "24_bodyskin_0562_col";
        var bodyShade = dress == "0562" ? "Dress_0462_24MMWC_bs_b" : null;
        bool Verify(Material m, string mainName, string shadeName, Color bright, Color dark)
        {
            var albedo = m.GetTexture("_MainTex")?.name;
            var shade = m.GetTexture("_ShadeTex")?.name;
            Color Encode(Color color) => QualitySettings.activeColorSpace == ColorSpace.Linear ? color.gamma : color;
            var actualBright = m.GetVector("_BrightColor");
            var actualDark = m.GetVector("_DarkColor");
            Debug.Log($"[SkinMasterPlayer] dress={dress} material={m.name} shader={m.shader.name} albedo={albedo} shade={shade} bright={actualBright:F4} dark={actualDark:F4}");
            return m.shader.name == "Anim2D3D/CharacterOutline" && albedo == mainName &&
                (shadeName == null || shade == shadeName) &&
                (actualBright - (Vector4)Encode(bright)).sqrMagnitude < 0.000001f &&
                (actualDark - (Vector4)Encode(dark)).sqrMagnitude < 0.000001f;
        }
        return body.Length > 0 && face.Length > 0 &&
            body.All(m => Verify(m, main, bodyShade, master.BodyBright, master.BodyDark)) &&
            face.All(m => Verify(m, "24_face_00_col", "24_face_sd", master.FaceBright, master.FaceDark));
    }
}
