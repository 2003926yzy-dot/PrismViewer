using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

public sealed partial class PrismSceneVisibilityProbe
{
    SosAlignment _alignment;
    internal static bool ProbeSuppressSosLashDepth { get; private set; }
    internal static bool ProbeSuppressSosFringeShadow { get; set; }

    IEnumerator CaptureSosColorComparison(CharacterLoader loader)
    {
        var output = Environment.GetEnvironmentVariable("PRISM_SOS_COMPARE_OUTPUT");
        Check(!string.IsNullOrWhiteSpace(output), "Set PRISM_SOS_COMPARE_OUTPUT for the captures");
        Directory.CreateDirectory(output);
        SetTargetSize(1280, 720);
        Application.targetFrameRate = 60;
        Time.captureFramerate = 60;
        yield return LoadSosReferenceCostume(loader);
        loader.ToggleSosStageVideo();
        var until = Time.realtimeSinceStartupAsDouble + 35;
        while (!loader.SosTimelineReady && Time.realtimeSinceStartupAsDouble < until)
            yield return null;
        Check(loader.SosTimelineReady && loader.UsesAuthoredSosView, "Could not start SOS: " + loader.SosVideoStatus);

        var opening = loader.CurrentScene.transform.Find(PrismSosSpotlights.RootName)
            .Find(PrismSosSpotlights.Opening);
        var cones = opening.GetComponentsInChildren<ParticleSystemRenderer>(true)
            .Where(r => r.name is "PTL_Spot" or "PTL_Spot_Sub" or "PTL_Spot_Sub_TwoSide").ToArray();
        Check(cones.Length == 3 && cones.All(r => r.enabled), "Could not find the three active spotlight cones");
        Check(loader.CurrentHair.TryGetComponent<PrismHairProjections>(out var projections), "Missing saved hair projections");
        foreach (var slot in projections.Slots)
        {
            var material = slot.Material;
            Debug.Log($"[SosColorComparison] fringe={material.name} shader={material.shader.name} " +
                $"color={material.GetColor("_Color"):F4} offset={material.GetFloat("_FakeShadowOffset"):F4} " +
                $"stencil={material.GetInt("_StencilRef")}/{material.GetInt("_StencilReadMask")}");
        }
        var originalDirection = PrismCharSelfShadow.UseMainLightAsCastShadowDirection;
        var originalAngle = PrismCharSelfShadow.HorizontalShadowAngle;
        const double fps = PrismSosOpeningMotion.FrameRate;
        try
        {
            foreach (int frame in new[] { 311 }.Concat(Enumerable.Range(410, 45)))
            {
                var seconds = frame / fps;
                Check(loader.SeekSosTimeline(seconds, false), "Seek rejected: " + frame);
                yield return WaitForTimelineFrame(loader, seconds);
                Check(loader.SosCameraIndex == 1, "The sample is outside the second camera cut");
                Save(frame, "baseline");
                if (frame != 311 && (frame < 416 || frame > 448 || frame % 2 != 0)) continue;
                var light = RecoveredPrismShaderGlobals.MainLightPosition;
                var shadow = Shader.GetGlobalVector("_PrismSelfShadowLightDirection");
                Debug.Log($"[SosColorComparison] frame={frame} time={seconds:F6} key={light:F4} shadow={shadow:F4}");
                foreach (var cone in cones) cone.enabled = false;
                Save(frame, "no-cones");
                if (frame is 311 or 438)
                {
                    ProbeSuppressSosFringeShadow = true;
                    Save(frame, "no-fringe-or-cones");
                    ProbeSuppressSosFringeShadow = false;
                }
                foreach (var cone in cones) cone.enabled = true;
                PrismCharSelfShadow.UseMainLightAsCastShadowDirection = false;
                PrismCharSelfShadow.HorizontalShadowAngle = 10f;
                Save(frame, "camera-shadow");
                foreach (var cone in cones) cone.enabled = false;
                Save(frame, "camera-shadow-no-cones");
                foreach (var cone in cones) cone.enabled = true;
                PrismCharSelfShadow.UseMainLightAsCastShadowDirection = originalDirection;
                PrismCharSelfShadow.HorizontalShadowAngle = originalAngle;
            }
        }
        finally
        {
            foreach (var cone in cones) cone.enabled = true;
            ProbeSuppressSosFringeShadow = false;
            PrismCharSelfShadow.UseMainLightAsCastShadowDirection = originalDirection;
            PrismCharSelfShadow.HorizontalShadowAngle = originalAngle;
            Time.captureFramerate = 0;
            if (loader.IsSosVideoMode) loader.ToggleSosStageVideo();
        }
        Debug.Log($"[SosColorComparison] COMPLETE colorSpace={QualitySettings.activeColorSpace} output={output}");

        void Save(int frame, string variant)
        {
            CaptureNormalUrpFrame();
            File.WriteAllBytes(Path.Combine(output, $"sos-{frame:D4}-{variant}.png"), readback.EncodeToPNG());
        }
    }

    IEnumerator VerifySosCostumeEyes(CharacterLoader loader, ViewerUI ui, string output, string[] args)
    {
        Check(ui != null, "Missing wardrobe UI for the SOS costume eye probe");
        SetTargetSize(1280, 720);
        Debug.Log("[SosCostumeEyes] output=" + output);
        if (args.Contains("-prismSosHeadwearComparison"))
        {
            yield return CaptureSosHeadwearComparison(loader, ui);
            yield break;
        }
        if (args.Contains("-prismSosWithCostumeHistory"))
            yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_2219_18imcf_00.prefab", "318010");
        yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_2164_18anak_00.prefab", "418008");
        ui.enabled = false;
        var verifyIris = args.Contains("-prismSosVerifyIris");
        var faceParts = loader.CurrentHead.GetComponentsInChildren<Renderer>(true);
        var masks = faceParts.Where(r => r.name is "eye_hole_L" or "eye_hole_R" or "mouth_hole").ToArray();
        Check(masks.Length == 3, "The wardrobe eye fixture is missing an authored stencil mesh");
        Debug.Log("[SosCostumeEyes] masks after wardrobe assembly=" +
            string.Join(",", masks.Select(r => $"{r.name}:{r.enabled}")));
        if (verifyIris)
            Check(masks.All(r => !r.enabled && r.gameObject.activeInHierarchy), "Wardrobe re-enabled the eye/mouth stencil meshes as color renderers");
        var eyes = faceParts
            .Where(r => r.name is "eyesclera_L" or "eyesclera_R").Select(r => r.sharedMaterial).ToArray();
        Check(eyes.Length == 2 && eyes.All(mat => mat != null && mat.shader.name == "Prism/EyeBall"),
            "The exact wardrobe fixture did not bind both eye materials");
        foreach (var mat in eyes)
            Debug.Log($"[SosCostumeEyes] {mat.name}: iris={mat.GetTexture("_IrisTex")?.name} high={mat.GetTexture("_HighLightTex")?.name}" +
                $" uv={mat.GetVector("_IrisUV")} bias={mat.GetFloat("_ZBias")} flip={mat.GetFloat("_Flip")} sprite={mat.GetFloat("_UseSpriteAnimation")}" +
                $" emission={mat.GetTexture("_EmissionMap")?.name}/{mat.GetColor("_EmissionColor")} glow={mat.GetFloat("_GlowInDarkness")}");
        loader.ToggleSosStageVideo();
        var limit = Time.realtimeSinceStartupAsDouble + 30d;
        while (loader.IsSosVideoMode && loader.SosVideoSeconds < 0d && Time.realtimeSinceStartupAsDouble < limit)
            yield return null;
        Check(loader.UsesAuthoredSosView, "The costume eye probe could not start SOS: " + loader.SosVideoStatus);
        Application.targetFrameRate = 120;
        try
        {
            var capture = args.Contains("-prismCaptureSosRenderDoc");
            foreach (var time in capture ? new[] { 6.72d } : new[] { 5.18d, 5.8d, 6.5d, 6.9d, 7.3d })
            {
                while (loader.IsSosVideoMode && loader.SosVideoSeconds < time) yield return null;
                Check(loader.SosCameraIndex == 1, "SOS costume eye sample left the close-up");
                var key = time.ToString("0.00", CultureInfo.InvariantCulture);
                Debug.Log($"[SosCostumeEyes] t={loader.SosVideoSeconds:F4} left={loader.CurrentFaceAnimator.GetFloat("EyeLClose"):F3} smile={loader.CurrentFaceAnimator.GetFloat("EyeLSmile"):F3} uv={eyes[0].GetVector("_IrisUV")}/{eyes[1].GetVector("_IrisUV")}");
                if (capture)
                {
                    using var rdc = new PrismRenderDocFrameProbe(target.GetNativeTexturePtr(), SystemInfo.graphicsDeviceType);
                    rdc.Capture(Path.Combine(output, "sos-costume-eyes"), CaptureNormalUrpFrame);
                }
                else
                    CaptureNormalUrpFrame();
                File.WriteAllBytes(Path.Combine(output, $"eyes-{key}-authored.png"), readback.EncodeToPNG());
                if (verifyIris)
                {
                    Check(masks.All(r => !r.enabled), "An eye or mouth stencil renderer was re-enabled during playback");
                    var original = pixels;
                    foreach (var mat in eyes)
                    {
                        Check(mat.GetTexture("_IrisTex")?.name == "18_eye_col", "The 418008 fixture lost its authored iris texture");
                        mat.SetFloat("_EyeDebugMode", 2f);
                        CaptureNormalUrpFrame();
                        var changed = 0;
                        for (var i = 0; i < pixels.Length; i++)
                        {
                            var before = original[i]; var after = pixels[i];
                            if (Mathf.Abs(before.r - after.r) + Mathf.Abs(before.g - after.g) + Mathf.Abs(before.b - after.b) > 18)
                                changed++;
                        }
                        mat.SetFloat("_EyeDebugMode", 0f);
                        Check(changed >= 80, $"Iris {mat.name} contributed only {changed} pixels at {key}s");
                        Debug.Log($"[SosCostumeEyes] visible iris {mat.name} changed={changed} at {key}s");
                    }
                    continue;
                }
                ProbeSuppressSosLashDepth = true;
                CaptureNormalUrpFrame();
                File.WriteAllBytes(Path.Combine(output, $"eyes-{key}-without-lash-depth.png"), readback.EncodeToPNG());
                foreach (var mat in eyes) mat.SetFloat("_EyeDebugMode", 2f);
                CaptureNormalUrpFrame();
                File.WriteAllBytes(Path.Combine(output, $"eyes-{key}-iris-alpha.png"), readback.EncodeToPNG());
                foreach (var mat in eyes) mat.SetFloat("_EyeDebugMode", 0f);
                ProbeSuppressSosLashDepth = false;
            }
            Debug.Log(verifyIris ? "[SosCostumeEyes] PASS both irises rendered with the costume assembled" :
                "[SosCostumeEyes] PASS capture of both draw states and the iris alpha");
        }
        finally
        {
            foreach (var mat in eyes) mat.SetFloat("_EyeDebugMode", 0f);
            ProbeSuppressSosLashDepth = false;
            if (loader.IsSosVideoMode) loader.ToggleSosStageVideo();
        }
    }

    IEnumerator CaptureSosHeadwearComparison(CharacterLoader loader, ViewerUI ui)
    {
        const string outputVariable = "PRISM_SOS_COMPARE_OUTPUT";
        var output = Environment.GetEnvironmentVariable(outputVariable);
        Check(!string.IsNullOrWhiteSpace(output), "Set " + outputVariable + " for the captures");
        Directory.CreateDirectory(output);
        yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_2219_18imcf_00.prefab", "318010");
        ui.enabled = false;
        var decals = loader.CurrentModel.GetComponentsInChildren<SkinnedMeshRenderer>()
            .Single(r => r.name == "wingopacity" && r.sharedMaterial.GetTexture("_MainTex")?.name ==
                "Acce_02219_18IMCF_18_col_02");
        var material = decals.sharedMaterial;
        var source = BundleManager.Instance.LoadWithDeps("ERA4HV4I2QMZ6YSUYT5AXVS65Y")
            .LoadAllAssets<Material>().Single(m => m.name.StartsWith("M_Acce_02219_18IMCF_18_02",
                StringComparison.Ordinal));
        Debug.Log("[SosHeadwearAlpha] raw " + Describe(source));
        Debug.Log("[SosHeadwearAlpha] equipped " + Describe(material));
        loader.ToggleSosStageVideo();
        var until = Time.realtimeSinceStartupAsDouble + 30;
        while (!loader.SosTimelineReady && Time.realtimeSinceStartupAsDouble < until)
            yield return null;
        Check(loader.SosTimelineReady && loader.UsesAuthoredSosView, "Could not start SOS: " + loader.SosVideoStatus);
        try
        {
            foreach (var time in new[] { 5.8d, 7.3d })
            {
                Check(loader.SeekSosTimeline(time, false), "Headwear seek rejected: " + time);
                yield return WaitForTimelineFrame(loader, time);
                Check(loader.SosCameraIndex == 1, "Expected headwear close-up in cut 2");
                CaptureNormalUrpFrame();
                Debug.Log("[SosHeadwearAlpha] drawn " + Describe(material));
                var label = time.ToString("0.00", CultureInfo.InvariantCulture);
                // Hair takes alpha from the texture and its blend factors.
                // This build of Hair doesn't declare a cutoff or clip keyword.
                Check(material.shader.name == source.shader.name && material.renderQueue == source.renderQueue &&
                    material.renderQueue == 3000 && material.GetTexture("_MainTex") == source.GetTexture("_MainTex") &&
                    material.GetFloat("_BlendSrcFactor") == (float)BlendMode.SrcAlpha &&
                    material.GetFloat("_BlendDstFactor") == (float)BlendMode.OneMinusSrcAlpha &&
                    material.GetFloat("_BlendAlphaSrcFactor") == source.GetFloat("_BlendAlphaSrcFactor") &&
                    material.GetFloat("_BlendAlphaDstFactor") == source.GetFloat("_BlendAlphaDstFactor"),
                    "The accessory lost its authored alpha state after the normal rendering path");
                File.WriteAllBytes(Path.Combine(output, label + "-fixed.png"), readback.EncodeToPNG());
                var fixedPixels = pixels;
                using (new RecoveredPrismClothingRenderState.Scope(material))
                {
                    material.SetFloat("_BlendSrcFactor", (float)BlendMode.One);
                    material.SetFloat("_BlendDstFactor", (float)BlendMode.Zero);
                    material.SetFloat("_BlendAlphaSrcFactor", (float)BlendMode.One);
                    material.SetFloat("_BlendAlphaDstFactor", (float)BlendMode.Zero);
                    material.renderQueue = 2000;
                    RecoveredPrismRendererFeature.InvalidateDrawList();
                    CaptureNormalUrpFrame();
                    File.WriteAllBytes(Path.Combine(output, label + "-opaque-control.png"), readback.EncodeToPNG());
                    var delta = fixedPixels.Zip(pixels, (a,b) =>
                        Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b)).Count(d => d > 12);
                    Check(delta > 100, "The alpha correction did not change the decal render");
                    Debug.Log($"[SosHeadwearAlpha] frame={label}s material={material.name} changedPixels={delta}");
                }
                RecoveredPrismRendererFeature.InvalidateDrawList();
            }
        }
        finally { if (loader.IsSosVideoMode) loader.ToggleSosStageVideo(); }
        Debug.Log("[SosHeadwearAlpha] PASS " + output);

        static string Describe(Material m) =>
            $"{m.name} shader={m.shader.name} queue={m.renderQueue} " +
            $"blend={m.GetFloat("_BlendSrcFactor")}/{m.GetFloat("_BlendDstFactor")} " +
            $"alphaBlend={m.GetFloat("_BlendAlphaSrcFactor")}/{m.GetFloat("_BlendAlphaDstFactor")}";
    }

    sealed class SosAlignment
    {
        internal CharacterLoader Loader;
        internal string Output;
        internal StreamWriter Trace;
        internal Matrix4x4 Reference;
        internal Vector3 Position;
        internal Quaternion Rotation;
        internal float Fov, Near, Far;
        internal double CaptureTime = double.NaN;
        internal bool CaptureRdc, ReportHairRig, Complete;
        internal Exception Failure;
    }

    static IEnumerator LoadSosReferenceCostume(CharacterLoader loader)
    {
        var db = CharacterDatabase.Instance;
        var needsHead = loader.CurrentCharacterId != "18" || loader.CurrentHead == null;
        var body = db.GetDresses("18").Single(e => e.BundleName == "NZUZ7OCEJ7N2HNEWYV7YUN5XWI");
        var hair = db.GetHairs("18").Single(e => e.BundleName == "HTH3DDIQBVTMM7YUNPTCAQSNXY");
        yield return loader.PrefetchPartAsync(body);
        loader.LoadBody(body);
        yield return null;
        if (needsHead)
        {
            var head = db.GetHeads("18").Single(e => e.BundleName == "6RSREOSPEZX7TUOQCQ3LDESBTU");
            yield return loader.PrefetchPartAsync(head);
            loader.LoadHead(head);
            yield return null;
        }
        yield return loader.PrefetchPartAsync(hair);
        loader.LoadHair(hair);
        yield return null;
        Check(loader.CurrentCharacterId == "18" && loader.CurrentHead != null, "The SOS reference requires Fuyuko");
    }

    IEnumerator VerifySosAlignment(CharacterLoader loader, string output, string[] args)
    {
        Check(SystemInfo.usesReversedZBuffer && QualitySettings.activeColorSpace == ColorSpace.Gamma,
            "The original RDC matrix probe requires Windows reversed Z and a Gamma build");
        var referenceArg = Array.IndexOf(args, "-prismSosAlignmentProbe");
        Check(referenceArg + 1 < args.Length, "Supply the native GPU view-projection matrix file");
        string[] fields = File.ReadAllText(args[referenceArg + 1]).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        Check(fields.Length == 16, "Expected 16 values in RenderDoc register/column order");
        var native = new Matrix4x4();
        for (var i = 0; i < fields.Length; i++)
            native[i] = float.Parse(fields[i], CultureInfo.InvariantCulture);
        var shot = FromSosReference(native);
        shot.Loader = loader;
        shot.Output = output;
        var timeArg = Array.IndexOf(args, "-prismSosAlignmentTime");
        if (timeArg >= 0)
        {
            Check(timeArg + 1 < args.Length, "Supply the measured viewer time in seconds");
            shot.CaptureTime = double.Parse(args[timeArg + 1], CultureInfo.InvariantCulture);
            Check(shot.CaptureTime >= PrismSosOpeningMotion.CutTime && shot.CaptureTime <= 10d,
                "A reference time outside the initial motion is not supported by this probe");
        }
        shot.CaptureRdc = args.Contains("-prismCaptureSosRenderDoc");
        shot.ReportHairRig = args.Contains("-prismSosReportHairRig");
        Check(!shot.CaptureRdc || !double.IsNaN(shot.CaptureTime), "A capture requires an aligned time");

        SetTargetSize(1280, 720);
        Debug.Log($"[SosAlign] output={output} referencePosition={shot.Position:F6} fov={shot.Fov:F6} near={shot.Near:F6} far={shot.Far:F6}");
        yield return LoadSosReferenceCostume(loader);
        loader.ToggleSosStageVideo();
        var startDeadline = Time.realtimeSinceStartupAsDouble + 30;
        while (loader.IsSosVideoMode && loader.SosVideoSeconds < 0 && Time.realtimeSinceStartupAsDouble < startDeadline)
            yield return null;
        Check(loader.IsSosVideoMode && loader.ActiveOriginalStageCamera != null && loader.SosVideoSeconds >= 0,
            "Failed to start the SOS reference: " + loader.SosVideoStatus);

        Application.targetFrameRate = 120;
        using var trace = new StreamWriter(Path.Combine(output, "sos-camera-alignment.csv"));
        trace.WriteLine("time,cut,rotation_degrees,position_metres,fov,near,far,x,y,z");
        shot.Trace = trace;
        _alignment = shot;
        try
        {
            while (loader.IsSosVideoMode && !shot.Complete) yield return null;
            if (shot.Failure != null) throw new InvalidOperationException("SOS alignment probe failed", shot.Failure);
            Check(shot.Complete, "MV stopped before alignment finished");
        }
        finally
        {
            _alignment = null;
            if (loader.IsSosVideoMode) loader.ToggleSosStageVideo();
        }
        Debug.Log("[SosAlign] PASS mode=" + (double.IsNaN(shot.CaptureTime) ? "trace" : "aligned frame"));
    }

    static SosAlignment FromSosReference(Matrix4x4 m)
    {
        Vector3 right = m.GetRow(0), down = m.GetRow(1), depth = m.GetRow(2), forward = m.GetRow(3);
        Check(Mathf.Abs(forward.magnitude - 1) < .0001f &&
            Mathf.Abs(down.magnitude / right.magnitude - 16f / 9) < .0001f &&
            Mathf.Abs(Vector3.Dot(right.normalized, down.normalized)) < .0001f &&
            Mathf.Abs(Vector3.Dot(forward.normalized, down.normalized)) < .0001f &&
            Mathf.Abs(Vector3.Dot(forward.normalized, right.normalized)) < .0001f,
            "Expected a centered perspective matrix in the original 16:9 render texture convention");
        var position = -right.normalized * (m.m03 / right.magnitude) - down.normalized * (m.m13 / down.magnitude)
            - forward.normalized * m.m33;
        var slope = Vector3.Dot(depth, forward);
        var intercept = m.m23 + Vector3.Dot(depth, position);
        var near = intercept / (1 - slope);
        var far = -intercept / slope;
        Check(near > 0 && far > near && !float.IsInfinity(far), "Invalid reversed-Z clipping planes");
        return new SosAlignment
        {
            Reference = m, Position = position, Rotation = Quaternion.LookRotation(forward, -down),
            Fov = Mathf.Atan(1 / down.magnitude) * (2 * Mathf.Rad2Deg), Near = near, Far = far,
        };
    }

    void LateUpdate()
    {
        var shot = _alignment;
        if (shot == null || shot.Complete) return;
        try
        {
            var time = shot.Loader.SosVideoSeconds;
            var cut = shot.Loader.SosCameraIndex;
            if (cut < 0 || time < 0) return;
            var t = probeCamera.transform;
            var p = t.position;
            var rotationError = Quaternion.Angle(t.rotation, shot.Rotation);
            var positionError = Vector3.Distance(p, shot.Position);
            shot.Trace.WriteLine(FormattableString.Invariant($"{time:F9},{cut + 1},{rotationError:F6},{positionError:F6},{probeCamera.fieldOfView:F6},{probeCamera.nearClipPlane:F6},{probeCamera.farClipPlane:F6},{p.x:F6},{p.y:F6},{p.z:F6}"));
            if (double.IsNaN(shot.CaptureTime))
            {
                shot.Complete = time >= 10d;
                return;
            }
            if (time < shot.CaptureTime) return;
            Check(cut == 1 && Math.Abs(time - shot.CaptureTime) < .045d,
                $"Did not reach the requested second-cut time ({time:F6}/{shot.CaptureTime:F6}, cut {cut + 1})");
            if (time >= 310d / 60d && time < 320d / 60d)
            {
                var face = shot.Loader.CurrentFaceAnimator;
                Check(face != null && AnimationPlayer.Instance.HasAuthoredSosEyelids, "Missing authored SOS eyelids");
                var expected = .6f + .4f * (float)((time * 60d - 310d) / 10d);
                var left = face.GetFloat("EyeLClose");
                var right = face.GetFloat("EyeRClose");
                Check(Mathf.Abs(left - expected) < .002f && Mathf.Abs(right - expected) < .002f,
                    $"The original frame-310 eyelid transition was not applied: {left:F3}/{right:F3}, expected {expected:F3}");
                Debug.Log($"[SosAlign] authored eyelids={left:F4}/{right:F4} expected={expected:F4}");
            }
            if (Environment.GetCommandLineArgs().Contains("-prismVerifySosGaze"))
            {
                // The matching Fuyuko draw pair in game capture 29213 is
                // R EID3280 and L EID3286. Allow for sub-frame pose timing.
                Check(Math.Abs(time - 7.476d) < .025d, "Gaze verification requires the 7.476-second fixture");
                var eyes = shot.Loader.CurrentHead.GetComponentsInChildren<PRISM.EyeController>(true);
                Check(eyes.Length == 2, "The reference character lost its eye bindings");
                foreach (var eye in eyes)
                {
                    var uv = eye.GetComponent<Renderer>().sharedMaterial.GetVector("_IrisUV");
                    var expected = eye.left ? -.1308531f : -.0757358f;
                    Check(Mathf.Abs(uv.x - expected) < .02f && Mathf.Abs(uv.y) < .001f &&
                        Mathf.Abs(uv.z - uv.x) < .0001f && Mathf.Abs(uv.w) < .001f,
                        $"SOS iris/highlight offsets for {eye.name} do not match the reference: {uv:F6}");
                    Debug.Log($"[SosAlign] gaze {eye.name} uv={uv:F6} originalX={expected:F6}");
                }
            }
            if (shot.ReportHairRig)
                ReportSosHairRig(shot.Loader.CurrentHair);
            // Run the same per-frame URP lighting setup as a normal window.
            // SingleCameraRequest skips it and can leave Linear intensity on
            // for a Gamma build, contaminating the captured native colors.
            CaptureNormalUrpFrame();
            Check(!GraphicsSettings.lightsUseLinearIntensity, "URP did not select Gamma light intensity for this capture");
            File.WriteAllBytes(Path.Combine(shot.Output, "sos-time-aligned-normal.png"), readback.EncodeToPNG());
            var rotation = t.rotation;
            var near = probeCamera.nearClipPlane;
            var far = probeCamera.farClipPlane;
            var fov = probeCamera.fieldOfView;
            try
            {
                t.SetPositionAndRotation(shot.Position, shot.Rotation);
                probeCamera.nearClipPlane = shot.Near;
                probeCamera.farClipPlane = shot.Far;
                probeCamera.fieldOfView = shot.Fov;
                probeCamera.ResetProjectionMatrix();
                var m = GL.GetGPUProjectionMatrix(probeCamera.projectionMatrix, true) * probeCamera.worldToCameraMatrix;
                var error = 0f;
                for (var i = 0; i < 16; i++) error = Mathf.Max(error, Mathf.Abs(m[i] - shot.Reference[i]));
                Check(error < .0001f, $"Reference camera reconstruction error {error:G8}");
                if (shot.CaptureRdc)
                {
                    using var rdc = new PrismRenderDocFrameProbe(target.GetNativeTexturePtr(), SystemInfo.graphicsDeviceType);
                    rdc.Capture(Path.Combine(shot.Output, "sos-exact-native-camera"), CaptureNormalUrpFrame);
                }
                else CaptureNormalUrpFrame();
                File.WriteAllBytes(Path.Combine(shot.Output, "sos-exact-native-camera.png"), readback.EncodeToPNG());
                Debug.Log($"[SosAlign] sampled={time:F6} rotationDelta={rotationError:F4}d positionDelta={positionError:F5}m cameraMatrixError={error:G8}");
            }
            finally
            {
                t.SetPositionAndRotation(p, rotation);
                probeCamera.nearClipPlane = near;
                probeCamera.farClipPlane = far;
                probeCamera.fieldOfView = fov;
                probeCamera.ResetProjectionMatrix();
            }
            shot.Complete = true;
        }
        catch (Exception error) { shot.Failure = error; shot.Complete = true; }
    }

    static void ReportSosHairRig(GameObject hair)
    {
        Check(hair != null, "Missing original SOS hair for the rig probe");
        foreach (var skin in hair.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var mesh = skin.sharedMesh;
            if (mesh == null) continue;
            // These shipped meshes are GPU-only in the Player. The index
            // counts and bound bone names identify the draw without reading
            // its vertex or index buffers through the Unity CPU Mesh API.
            var indexCounts = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetIndexCount);
            Debug.Log($"[SosHairRig] renderer={skin.name} mesh={mesh.name} indices={string.Join(",", indexCounts)} " +
                $"active={skin.gameObject.activeInHierarchy} bones={string.Join(",", skin.bones.Select(b => b?.name))}");
        }
        foreach (var cloth in hair.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true))
        {
            var valid = cloth.IsValid();
            var roots = cloth.SerializeData.rootBones.Select(b => b?.name);
            if (!valid)
            {
                Debug.Log($"[SosHairRig] cloth={cloth.name} active={cloth.isActiveAndEnabled} valid=False roots={string.Join(",", roots)}");
                continue;
            }
            var team = MagicaCloth2.MagicaManager.Team.GetTeamDataRef(cloth.Process.TeamId);
            Debug.Log($"[SosHairRig] cloth={cloth.name} active={cloth.isActiveAndEnabled} running={cloth.Process.IsRunning()} " +
                $"time={team.time:F3} timeScale={team.nowTimeScale:F3} particles={team.particleChunk.dataLength} roots={string.Join(",", roots)}");
        }
    }
}
