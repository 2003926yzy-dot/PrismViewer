using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

public sealed partial class PrismSceneVisibilityProbe
{
    bool _renderMvRecordingProbe;

    void RenderMvRecordingProbe()
    {
        if (!_renderMvRecordingProbe || probeCamera.targetTexture == null) return;
        RenderPipeline.SubmitRenderRequest(probeCamera,
            new RenderPipeline.StandardRequest { destination = probeCamera.targetTexture });
    }

    IEnumerator VerifyMvRecording(CharacterLoader loader, ViewerUI ui, string output)
    {
        Directory.CreateDirectory(output);
        Application.targetFrameRate = 60;
        var args = Environment.GetCommandLineArgs();
        var localArg = Array.IndexOf(args, "-prismMvVideoLocal");
        PrismMvCameraSettings.TryCreate(640, 360, 0f, 1f, out var wide);
        if (args.Contains("-prismHomeMvProbe"))
        {
            yield return VerifyHomeMv(loader, ui, output);
            yield break;
        }
        if (args.Contains("-prismMvVideoLocalOnly"))
        {
            Check(localArg >= 0, "The local recording probe needs a local MV bundle");
            yield return VerifyLocalMvRecording(loader, output, args[localArg + 1], wide);
            yield break;
        }
        yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_2219_18imcf_00.prefab", "318010");
        loader.ToggleSosStageVideo();
        while (loader.IsLivePreview && !loader.SosTimelineReady) yield return null;
        Check(loader.SosTimelineReady, loader.SosVideoStatus);
        const double Start = 6.7d;
        Check(loader.SeekSosTimeline(Start, false), "Could not pause at the reference MV frame");
        yield return WaitForTimelineFrame(loader, Start);
        var camera = Camera.main;
        var position = camera.transform.position;
        var rotation = camera.transform.rotation;
        PrismMvCameraSettings.TryCreate(640, 360, 0f, 1.5f, out var zoomed);
        PrismMvCameraSettings.TryCreate(1080, 1920, 0f, 1f, out var portrait);
        loader.MvCameraSettings = wide;
        yield return null;
        yield return null;
        var scale = camera.projectionMatrix.m11;
        SaveMvCameraFrame(output, "landscape-100.png");
        loader.MvCameraSettings = zoomed;
        yield return null;
        yield return null;
        Check(Mathf.Abs(camera.projectionMatrix.m11 / scale - 1.5f) < .001f &&
            Vector3.Distance(position, camera.transform.position) < .001f &&
            Quaternion.Angle(rotation, camera.transform.rotation) < .02f, "Zoom moved the camera or did not change the projection");
        SaveMvCameraFrame(output, "landscape-150.png");
        yield return VerifyMvFreeCamera(loader, output, "sos", 13d, .16f);
        Check(loader.SeekSosTimeline(Start, false), "Could not restore the SOS reference frame");
        yield return WaitForTimelineFrame(loader, Start);
        loader.MvCameraSettings = portrait;
        yield return null;
        yield return null;
        Check(camera.targetTexture.width == portrait.Width && camera.targetTexture.height == portrait.Height &&
            Mathf.Abs(camera.aspect - portrait.Aspect) < .001f, "Portrait camera does not render at the applied aspect");
        SaveMvCameraFrame(output, "portrait-before-recording.png");
        try
        {
            _renderMvRecordingProbe = true;
            // Deliberately render fewer host frames than the MP4's frame rate.
            // The recorder must wait for each sample rather than duplicating it.
            Application.targetFrameRate = 24;
            var timeScale = Time.timeScale;
            var captureDelta = Time.captureDeltaTime;
            var fixedDelta = Time.fixedDeltaTime;
            loader.StartMvRecording(output);
            var recorder = loader.MvRecorder;
            Check(recorder.IsBusy, recorder.Status);
            var frames = 3 * PrismMvRecorder.FrameRate;
            while (recorder.IsBusy && recorder.CapturedFrameCount < frames) yield return null;
            recorder.Stop();
            while (recorder.IsBusy) yield return null;
            Check(recorder.LastError == null && File.Exists(recorder.LastVideo) &&
                recorder.CapturedFrameCount == frames &&
                Math.Abs(loader.SosVideoSeconds - (Start + (frames - 1d) / PrismMvRecorder.FrameRate)) < 1e-6d,
                recorder.Status);
            Check(Math.Abs(Time.timeScale - timeScale) < 1e-6f && Math.Abs(Time.captureDeltaTime - captureDelta) < 1e-6f &&
                Math.Abs(Time.fixedDeltaTime - fixedDelta) < 1e-6f,
                FormattableString.Invariant($"Recording did not restore the preview clock: scale={Time.timeScale:R}/{timeScale:R}, capture={Time.captureDeltaTime:R}/{captureDelta:R}, fixed={Time.fixedDeltaTime:R}/{fixedDelta:R}"));
            Debug.Log("[MvVideoProbe] PASS portrait, 1.5x zoom and 180 unique sample times on a 24 fps host: " +
                recorder.LastVideo);

            // The actual 30 fps stage screen is active past 18.266 seconds.
            // Cover the activation boundary and record both samples per movie frame.
            const double movieStart = 18.1d;
            Check(loader.SeekSosTimeline(movieStart, false), "Could not seek the stage screen activation");
            yield return WaitForTimelineFrame(loader, movieStart);
            PrismMvCameraSettings.TryCreate(1920, 1080, 0f, 1f, out var fullHd);
            loader.MvCameraSettings = fullHd;
            var previous = recorder.LastVideo;
            loader.StartMvRecording(output);
            Check(recorder.IsBusy, recorder.Status);
            while (recorder.IsBusy && recorder.CapturedFrameCount < 2 * PrismMvRecorder.FrameRate) yield return null;
            recorder.Stop();
            while (recorder.IsBusy) yield return null;
            Check(recorder.LastError == null && recorder.LastVideo != previous &&
                File.Exists(recorder.LastVideo) && recorder.CapturedFrameCount == 120 &&
                loader.SosVideoDisplayedFrame >= 600,
                "Stage screen recording failed: " + recorder.Status);
            Debug.Log("[MvVideoProbe] PASS 1080p 60 fps across the stage screen activation: " + recorder.LastVideo);
        }
        finally
        {
            _renderMvRecordingProbe = false;
            Application.targetFrameRate = 60;
            if (loader.IsLivePreview) loader.ToggleSosStageVideo();
            loader.MvCameraSettings = default;
        }

        if (localArg < 0) yield break;
        yield return null;
        yield return VerifyLocalMvRecording(loader, output, args[localArg + 1], wide);
    }

    IEnumerator VerifyHomeMv(CharacterLoader loader, ViewerUI ui, string output)
    {
        PrismMvCameraSettings.TryCreate(960, 540, 0f, 1f, out var settings);
        loader.MvCameraSettings = settings;
        var shaderProbe = Environment.GetCommandLineArgs().Contains("-prismHomeShaderProbe");
        var problems = new List<string>();
        foreach (var scene in PrismHomeMvCatalog.Scenes)
        {
            if (shaderProbe && scene.Key is not ("home_lobby_05" or "home_0202001" or "home_0302001" or "home_0490001"))
                continue;
            var previousIssues = problems.Count;
            var verifyWardrobe = scene == PrismHomeMvCatalog.Scenes[PrismHomeMvCatalog.Scenes.Count - 1];
            var verifyWeatherRecording = scene.Key == "home_0403002";
            var verifyBlinkRecording = scene.Key == "home_0606002";
            var verifyFreeCamera = scene.Key == "home_lobby_05";
            var verifyRecording = verifyWardrobe || verifyWeatherRecording || verifyBlinkRecording ||
                verifyFreeCamera || scene.Key == "home_0707001";
            if (verifyWardrobe)
                yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_2219_18imcf_00.prefab", "318010");
            var wardrobeModel = loader.CurrentModel;
            loader.ToggleHomeMv(scene);
            while (loader.IsHomeMvPreview && !loader.SosTimelineReady) yield return null;
            if (!loader.SosTimelineReady || loader.HomeMvCamera == null || loader.ActiveLiveKey != scene.Key)
            {
                problems.Add(scene.Key + ": " + (loader.SosVideoStatus ?? "Home preview did not open"));
                Debug.LogWarning("[HomeMvProbe] " + problems[^1]);
                continue;
            }
            var models = loader.HomeMvActors.Select(actor => actor.CurrentModel).ToArray();
            Check(models.Length == scene.Actors.Length && (wardrobeModel == null || !wardrobeModel.activeSelf),
                "Home scene cast does not match " + scene.Key);
            var expectsIndoorShoes = scene.IsLobby || scene.Key is "home_0302001" or "home_0505001" or "home_0505001_01";
            foreach (var model in models)
                Check(model.GetComponentsInChildren<Transform>().Any(bone => bone.name == "RoomShoes") ==
                    (expectsIndoorShoes && model.GetComponentsInChildren<PRISM.SwitchModel>(true).Any(component => component.Id == "Shoes")),
                    "Home did not apply the opening shoe state: " + scene.Key + "/" + model.name);
            var stage = loader.HomeMvCamera.transform.root;
            var key = loader.SceneLighting?.AuthoredKey;
            var reflection = loader.HomeReflectionCamera;
            var expectReflection = scene.Key.StartsWith("home_0707001", StringComparison.Ordinal);
            Check((reflection != null) == expectReflection, "Home did not resolve its floor reflection plane: " + scene.Key);
            Check(key != null && key.isActiveAndEnabled && key.transform.IsChildOf(stage) && RenderSettings.sun == key,
                "Home did not use its own directional light: " + scene.Key);
            if (scene.StaticKeyPath == null)
                Check(Mathf.Abs(key.intensity - .9f) < .0001f && key.color == Color.white,
                    "Home did not apply its lighting track: " + scene.Key);
            else
                Check(key.transform == stage.Find(scene.StaticKeyPath), "Home did not preserve its static light: " + scene.Key);
            var renderers = (scene.IsLobby ? stage : stage.Find("Model/BG")).GetComponentsInChildren<MeshRenderer>();
            var scrollers = stage.GetComponentsInChildren<PRISM.UVScroller>(true).Where(source => source.Continuous).ToArray();
            var expectWeather = scene.IsLobby || scene.Key is "home_0302001" or "home_0403002" or "home_0404001" or "home_0490001";
            Check(loader.HomeEnvironment.HasWeather == expectWeather, "Home did not resolve its weather switches: " + scene.Key);
            Check((scrollers.Length > 0) == (expectWeather || scene.Key is "home_0101001" or "home_0103001"),
                "Home did not resolve its scrolling surfaces: " + scene.Key);
            var untextured = renderers.SelectMany(renderer => renderer.sharedMaterials)
                .Where(material => material == null || material.mainTexture == null)
                .Select(material => material != null ? material.name : "<null>").Distinct().ToArray();
            if (untextured.Length > 0) problems.Add(scene.Key + ": unresolved stage material textures");
            Check(loader.SeekSosTimeline(2d, false), "Home scene could not be scrubbed");
            yield return null;
            var hips = models.Select(model => model.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips)).ToArray();
            var first = hips.Select(hip => hip.position).ToArray();
            var heads = models.Select(model => model.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head)).ToArray();
            var opening = heads.Select(head => probeCamera.WorldToViewportPoint(head.position)).ToArray();
            var rotations = heads.Select(head => head.rotation).ToArray();
            var prop = scene.HasAnimatedProp ? stage.Find("Model/Prop").GetComponentsInChildren<Transform>() : Array.Empty<Transform>();
            var propPositions = prop.Select(bone => bone.localPosition).ToArray();
            var propRotations = prop.Select(bone => bone.localRotation).ToArray();
            SaveMvCameraFrame(output, scene.Key + "-2s.png");
            if (shaderProbe)
            {
                var outline = GameRenderParity.OutlineEnabled;
                var shadow = PrismCharSelfShadow.Enabled;
                try
                {
                    GameRenderParity.OutlineEnabled = false;
                    SaveMvCameraFrame(output, scene.Key + "-no-outline.png");
                    GameRenderParity.OutlineEnabled = outline;
                    PrismCharSelfShadow.Enabled = false;
                    SaveMvCameraFrame(output, scene.Key + "-no-self-shadow.png");
                }
                finally
                {
                    GameRenderParity.OutlineEnabled = outline;
                    PrismCharSelfShadow.Enabled = shadow;
                    loader.ToggleHomeMv(scene);
                }
                yield return null;
                continue;
            }
            if (expectReflection)
                Check(!reflection.enabled && reflection.targetTexture != null && reflection.targetTexture.IsCreated(),
                    "Home floor reflection was not rendered offscreen: " + scene.Key);
            var nextTime = scene.IsLobby ? 3d : 12d;
            Check(loader.SeekSosTimeline(nextTime, false), "Home scene could not seek to its next pose");
            yield return null;
            var later = heads.Select(head => probeCamera.WorldToViewportPoint(head.position)).ToArray();
            SaveMvCameraFrame(output, $"{scene.Key}-{nextTime:0}s.png");
            VerifyHomeScrollers(scrollers, (float)nextTime);
            if (expectWeather)
                yield return VerifyHomeWeather(loader, stage, scrollers, output, scene.Key, nextTime);
            var moving = hips.Select((hip, i) =>
                Vector3.Distance(hip.position, first[i]) > .01f || Quaternion.Angle(heads[i].rotation, rotations[i]) > .5f).ToArray();
            if (scene.HasAnimatedProp)
            {
                // Nichika's authored phone track stays hidden at the opening samples.
                Check(loader.SeekSosTimeline(80d, false), "Home scene could not seek to its prop action");
                yield return null;
                if (!prop.Select((bone, i) => Vector3.Distance(bone.localPosition, propPositions[i]) > .001f ||
                    Quaternion.Angle(bone.localRotation, propRotations[i]) > .1f).Any(changed => changed))
                    problems.Add(scene.Key + ": prop did not move when scrubbing");
                SaveMvCameraFrame(output, scene.Key + "-80s.png");
            }
            if (verifyBlinkRecording)
                yield return VerifyHomeBlink(loader, output);
            Check(loader.SeekSosTimeline(2d, false), "Home scene could not seek backward");
            yield return null;
            VerifyHomeScrollers(scrollers, 2f);
            if (!hips.Select((hip, i) => Vector3.Distance(hip.position, first[i])).All(distance => distance < .015f))
                problems.Add(scene.Key + ": actor poses depend on scrub history");
            if (moving.Any(value => !value)) problems.Add(scene.Key + ": one or more actors did not move");
            bool InFrame(Vector3 point) => point.z > 0f && point.x > 0f && point.x < 1f && point.y > 0f && point.y < 1f;
            var castVisible = scene.IsLobby
                ? opening.Concat(later).All(point => InFrame(point) && point.y < .9f)
                : opening.Concat(later).Any(InFrame);
            if (!castVisible)
                problems.Add(scene.Key + ": cast is outside the authored camera");
            var status = previousIssues == problems.Count ? "PASS" : "FAIL";
            Debug.Log($"[HomeMvProbe] {status} {scene.Key} duration={loader.LiveDuration:F3} " +
                $"cast={string.Join(",", models.Select(model => model.name))} camera={probeCamera.transform.position:F3} " +
                $"opening={string.Join(";", opening.Select(point => point.ToString("F3")))} later={string.Join(";", later.Select(point => point.ToString("F3")))} " +
                $"moving={string.Join(",", moving)} noTexture={string.Join(",", untextured)} " +
                $"key={key.intensity:F3}/{key.color} urpMain={RecoveredPrismShaderGlobals.MainLightColor:F3}");
            if (verifyRecording)
            {
                var orbit = probeCamera.GetComponent<OrbitCamera>();
                if (verifyFreeCamera)
                {
                    yield return VerifyMvFreeCamera(loader, output, scene.Key, 3d, .55f);
                    ui.VerifyMvCameraTimelineShortcut();
                    Check(loader.SeekSosTimeline(2d, false), "Home could not restore the reference time");
                }
                loader.ToggleSosTimelinePause();
                yield return null;
                yield return null;
                Check(!loader.SosTimelinePaused && loader.SosVideoSeconds > 2d, "Home preview did not resume");
                Check(loader.SeekSosTimeline(2d, false), "Home preview did not park for recording");
                if (verifyWeatherRecording)
                {
                    var snow = Array.FindIndex(loader.HomeEnvironment.WeatherOptions, choice => choice.Id == "Snow");
                    Check(loader.SetHomeEnvironment(PrismHomeEnvironment.Noon, snow, 1, 1), "Home could not activate snow and holiday decor for recording");
                }
                if (verifyFreeCamera)
                {
                    Check(orbit.SetMvFreeFly(true) &&
                        orbit.MoveMvFreeFly(-probeCamera.transform.right * .55f, new Vector2(7f, 0f)),
                        "Home could not set a free camera angle for recording");
                    yield return null;
                }
                _renderMvRecordingProbe = true;
                try
                {
                    loader.StartMvRecording(output);
                    var recorder = loader.MvRecorder;
                    Check(recorder.IsBusy, recorder.Status);
                    if (verifyFreeCamera)
                        Check(!orbit.SetMvFreeFly(false) && !orbit.MoveMvFreeFly(Vector3.one, Vector2.one),
                            "Home free camera accepted input during recording");
                    if (verifyWeatherRecording)
                        Check(!loader.SetHomeEnvironment(0, 0, 1, 0), "Home allowed changing the environment across a recording");
                    const int frames = PrismMvRecorder.FrameRate / 2;
                    var blinkFace = verifyBlinkRecording ? loader.HomeMvActors.First().CurrentFaceAnimator : null;
                    var eye = Animator.StringToHash("EyeLClose");
                    var minBlink = 1f;
                    var maxBlink = 0f;
                    while (recorder.IsBusy && recorder.CapturedFrameCount < frames)
                    {
                        yield return null;
                        if (blinkFace == null) continue;
                        var weight = blinkFace.GetFloat(eye);
                        minBlink = Mathf.Min(minBlink, weight);
                        maxBlink = Mathf.Max(maxBlink, weight);
                    }
                    recorder.Stop();
                    while (recorder.IsBusy) yield return null;
                    if (verifyBlinkRecording)
                        Check(minBlink < .01f && maxBlink > .99f, "Home recording did not sample both eyelid states");
                    Check(recorder.LastError == null && File.Exists(recorder.LastVideo) &&
                        recorder.CapturedFrameCount == frames &&
                        Math.Abs(loader.SosVideoSeconds - (2d + (frames - 1d) / PrismMvRecorder.FrameRate)) < 1e-6d,
                        recorder.Status);
                }
                finally { _renderMvRecordingProbe = false; }
            }
            loader.ToggleHomeMv(scene);
            yield return null;
            Check(!loader.IsLivePreview && models.All(model => model == null) && stage == null && key == null &&
                reflection == null && !probeCamera.GetComponent<OrbitCamera>().IsMvFreeFly &&
                (wardrobeModel == null || wardrobeModel.activeSelf), "Home preview did not restore wardrobe after stop");
        }
        Check(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    IEnumerator VerifyMvFreeCamera(CharacterLoader loader, string output, string name, double seekTime, float offsetSize)
    {
        var camera = probeCamera;
        var orbit = camera.GetComponent<OrbitCamera>();
        var position = camera.transform.position;
        var rotation = camera.transform.rotation;
        var projection = camera.projectionMatrix.m11;
        var firstCut = loader.SosCameraIndex;
        Check(orbit.SetMvFreeFly(true), "Could not enter MV free camera");
        yield return null;
        Check(Vector3.Distance(position, camera.transform.position) < .001f &&
            Quaternion.Angle(rotation, camera.transform.rotation) < .05f &&
            Mathf.Abs(camera.projectionMatrix.m11 - projection) < .001f, "Entering free camera changed the MV framing");
        var shift = (-camera.transform.right - camera.transform.forward * .5f) * offsetSize;
        Check(orbit.MoveMvFreeFly(shift, new Vector2(7f, 0f)), "The MV free camera could not move");
        Check(loader.SeekSosTimeline(seekTime, false), "The MV timeline stopped responding in free camera");
        yield return WaitForTimelineFrame(loader, seekTime);
        var freePosition = camera.transform.position;
        Check(Vector3.Distance(position + shift, freePosition) < .001f &&
            Quaternion.Angle(rotation, camera.transform.rotation) > 6f &&
            Mathf.Abs(camera.projectionMatrix.m11 - projection) < .001f && loader.CanRecordMv,
            "Scrubbing reset the free camera pose, lens or recorder");
        Check(firstCut < 0 || loader.SosCameraIndex != firstCut, "The authored shot did not advance behind the free camera");
        SaveMvCameraFrame(output, name + "-free-camera.png");
        Check(orbit.SetMvFreeFly(false), "Could not restore the authored MV camera");
        yield return null;
        Check(Math.Abs(loader.SosVideoSeconds - seekTime) < 1e-5d &&
            Vector3.Distance(camera.transform.position, freePosition) > .05f,
            "Returning to the authored camera did not preserve the playhead");
        SaveMvCameraFrame(output, name + "-original-camera.png");
        Debug.Log("[MvFreeCameraProbe] PASS " + name);
    }

    IEnumerator VerifyHomeBlink(CharacterLoader loader, string output)
    {
        var actor = loader.HomeMvActors.First();
        var face = actor.CurrentFaceAnimator;
        Check(face != null, "Home blink check needs a face animator");
        var left = Animator.StringToHash("EyeLClose");
        var right = Animator.StringToHash("EyeRClose");
        float Weight() => Mathf.Min(face.GetFloat(left), face.GetFloat(right));
        double closed = 0d;
        for (double t = 1.5d; t < 3.75d; t += 1d / 60d)
        {
            Check(loader.SeekSosTimeline(t, false), "Home could not sample a blink");
            if (Weight() < .99f) continue;
            closed = t;
            break;
        }
        Check(closed > 0d, "Home did not close both eyes at a sampled frame");
        yield return new WaitForSecondsRealtime(.35f);
        Check(Weight() >= .99f, "Home blink advanced while playback was paused");
        SaveMvCameraFrame(output, "home-timeline-eyes-closed.png");
        Check(loader.SeekSosTimeline(closed - .2d, false) && Weight() < .01f, "Home could not rewind to open eyes");
        yield return null;
        SaveMvCameraFrame(output, "home-timeline-eyes-open.png");
        Check(loader.SeekSosTimeline(closed, false) && Weight() >= .99f, "Home blink changed after seeking back");
        Debug.Log($"[HomeBlinkProbe] PASS actor={actor.CurrentCharacterId} closed={closed:F4}");
    }

    IEnumerator VerifyHomeWeather(CharacterLoader loader, Transform stage, PRISM.UVScroller[] scrollers, string output, string key, double restoreTime)
    {
        var switches = stage.GetComponentsInChildren<PRISM.SwitchObject>();
        var sky = switches.Single(source => source.name == "Office_Sky_Group");
        var window = switches.Single(source => source.name == "Office_Window_Group");
        var decor = switches.Single(source => source.name == "Season_Objects");
        var environment = loader.HomeEnvironment;
        var capture = key == "home_0403002";
        var uniqueSkies = new HashSet<GameObject>();
        Check(loader.SeekSosTimeline(2.35d, false), "Home could not seek for the environment test");
        for (int hour = 1; hour < PrismHomeEnvironment.Hours.Length; hour++)
        {
            Check(loader.SetHomeEnvironment(hour, 0, 1, 0), "Home could not select its time of day: " + key);
            var options = environment.WeatherOptions;
            for (int weather = 0; weather < options.Length; weather++)
            {
                Check(loader.SetHomeEnvironment(hour, weather, 1, 0), "Home could not select its weather: " + key);
                var active = ActiveHomeSwitch(sky);
                Check(active == options[weather].Root && active.GetComponentsInChildren<MeshRenderer>()
                    .All(mesh => mesh.sharedMaterials.All(mat => mat != null && mat.mainTexture != null)),
                    "Home chose an incorrect weather layer: " + active.name);
                uniqueSkies.Add(active);
                if (options[weather].Id == "Snow")
                    Check(ActiveHomeSwitch(window).name == "Wood_Winter_04", "Home did not select snowy trees");
                VerifyHomeScrollers(scrollers, 2.35f);
                if (!capture) continue;
                yield return null;
                SaveMvCameraFrame(output, $"{key}-{PrismHomeEnvironment.Hours[hour].Id}-{options[weather].Id}.png");
            }
        }
        Check(uniqueSkies.Count == 17, "Home did not expose all 17 authored skies: " + key);
        for (int season = 0; season < PrismHomeEnvironment.Seasons.Length; season++)
        {
            Check(loader.SetHomeEnvironment(PrismHomeEnvironment.Noon, 0, season, 0), "Home could not select its season");
            Check(ActiveHomeSwitch(window).name == $"Wood_{PrismHomeEnvironment.Seasons[season].Id}_01", "Home chose an incorrect season");
            if (!capture) continue;
            yield return null;
            SaveMvCameraFrame(output, $"{key}-season-{season}.png");
        }
        Check(environment.Decorations.Length == 17, "Home did not expose all 17 authored decorations: " + key);
        for (int choice = 0; choice < environment.Decorations.Length; choice++)
        {
            Check(loader.SetHomeEnvironment(PrismHomeEnvironment.Noon, 0, 1, choice), "Home could not select its decoration");
            Check(ActiveHomeSwitch(decor) == environment.Decorations[choice].Root &&
                environment.Decorations[choice].Root.GetComponentsInChildren<Renderer>().Length > 0,
                "Home chose an incorrect or empty decoration: " + environment.Decorations[choice].Label);
            if (!capture) continue;
            yield return null;
            SaveMvCameraFrame(output, $"{key}-decor-{choice}.png");
        }
        Check(loader.SetHomeEnvironment(0, 0, 1, 0) && ActiveHomeSwitch(sky).name == "Sky_ScatteredClouds_Group" &&
            ActiveHomeSwitch(window).name == "Wood_Summer_01" && ActiveHomeSwitch(decor).name == "Office_Living_obj00",
            "Home did not restore its authored environment");
        Check(loader.SeekSosTimeline(restoreTime, false), "Home could not restore the test time");
        yield return null;
    }

    static GameObject ActiveHomeSwitch(PRISM.SwitchObject source) =>
        source.Entries.Select(entry => entry.objectsRoot).Distinct().Single(root => root.activeSelf);

    static void VerifyHomeScrollers(IEnumerable<PRISM.UVScroller> scrollers, float time)
    {
        var property = Shader.PropertyToID("_MainTex_ST");
        var properties = new MaterialPropertyBlock();
        foreach (var source in scrollers.Where(source => source.gameObject.activeInHierarchy))
        {
            var renderer = source.GetComponent<Renderer>();
            renderer.GetPropertyBlock(properties);
            var transform = properties.GetVector(property);
            var expected = renderer.sharedMaterial.mainTextureOffset + source.Speed * time;
            Check(Vector2.Distance(new Vector2(transform.z, transform.w), expected) < 1e-5f,
                "Home weather animation did not follow the timeline: " + source.name);
        }
    }

    IEnumerator VerifyLocalMvRecording(CharacterLoader loader, string output, string path, PrismMvCameraSettings wide)
    {
        loader.OpenLocalMv(path);
        while (loader.IsLocalMvPreview && !loader.SosTimelineReady) yield return null;
        Check(loader.SosTimelineReady, loader.SosVideoStatus);
        loader.MvCameraSettings = wide;
        Check(loader.SeekSosTimeline(2d, false), "Could not seek the local MV reference frame");
        yield return WaitForTimelineFrame(loader, 2d);
        yield return VerifyMvFreeCamera(loader, output, "local-mv", 1d, .3f);
        Check(loader.SeekSosTimeline(Math.Max(0d, loader.LiveDuration - 1.8d), false), "Could not seek the local MV tail");
        try
        {
            var previousVideo = loader.MvRecorder?.LastVideo;
            loader.StartMvRecording(output);
            var recorder = loader.MvRecorder;
            Check(recorder.IsBusy, recorder.Status);
            _renderMvRecordingProbe = true;
            while (recorder.IsBusy) yield return null;
            Check(recorder.LastError == null && recorder.LastVideo != previousVideo && File.Exists(recorder.LastVideo) &&
                loader.SosVideoSeconds >= loader.LiveDuration - 1d / PrismMvRecorder.FrameRate - 1e-6d,
                "The local MV did not finish and save automatically: " + recorder.Status);
            Debug.Log("[MvVideoProbe] PASS local MV auto-stop: " + recorder.LastVideo);
        }
        finally
        {
            _renderMvRecordingProbe = false;
            if (loader.IsLocalMvPreview) loader.ToggleSosStageVideo();
            loader.MvCameraSettings = default;
        }
    }

    void SaveMvCameraFrame(string folder, string name)
    {
        var camera = Camera.main;
        var frame = camera.targetTexture;
        RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = frame });
        var previous = RenderTexture.active;
        var image = new Texture2D(frame.width, frame.height, TextureFormat.RGBA32, false);
        try
        {
            RenderTexture.active = frame;
            image.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0);
            image.Apply();
            File.WriteAllBytes(Path.Combine(folder, name), image.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active = previous;
            Destroy(image);
        }
    }
}
