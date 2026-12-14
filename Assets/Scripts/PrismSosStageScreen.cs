using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;

// The waiting Viewer uses the standalone stage's authored screen image.
// Playback reads the actual ActivationTrack without starting the game director.
internal sealed class PrismSosStageScreen
{
    internal const string OpeningScreenPath = "Stage_000500/MONITOR/MONITOR_Other";
    internal const string OpeningMaterial = "M_Screen_FuySOS";
    internal const string OpeningShader = "Custom/AllinOne(ParticleSystem)";
    internal const string StandbyScreenPath = "Stage_000500/MONITOR/MONITOR_Live";
    internal const string StandbyTexture = "Stage_000500_monitor_02_loop";
    internal const string MovieAPath = "Stage_000500/MONITOR/MONITOR_Movie_A";
    internal const string MovieBPath = "Stage_000500/MONITOR/MONITOR_Movie_B";
    internal const string DotGroupPath = "Stage_000500/Add/Base_ScreenDot_mesh_op";
    internal const string DotMaterialName = "M_Stage_000500_ScreenFrame_light";
    internal const string DotShaderName = "Giken/3d/Texture_Add_Scroll_LightAdjust";
    internal const string DotMaskName = "Stage_effect_dot_01";
    static readonly string[] DotPanels = { "Base_ScreenDot_wallL_mesh_op", "Base_ScreenDot_wallC_mesh_op",
        "Base_ScreenDot_wallR_mesh_op", "Base_ScreenDot_Floor_wall_mesh_op" };
    readonly (double Start, double End)[] _intervals;
    readonly PrismSosSpotlights _spotlights;
    readonly PrismSosSceneLighting _lighting;
    MeshRenderer _previewScreen;
    GameObject _standbyScreen;
    Transform _stage;

    internal MeshRenderer ActiveOpeningScreen =>
        _previewScreen != null && _previewScreen.enabled && _previewScreen.gameObject.activeInHierarchy ? _previewScreen : null;

    PrismSosStageScreen((double Start, double End)[] intervals, PrismSosSpotlights spotlights, PrismSosSceneLighting lighting)
    {
        _intervals = intervals;
        _spotlights = spotlights;
        _lighting = lighting;
    }

    internal static PrismSosStageScreen Read(string bundle, Scene source, Transform stage)
    {
        if (bundle != PrismMvStageCamera.SosBundle) return null;
        var monitor = stage.Find(OpeningScreenPath);
        if (monitor == null || !monitor.TryGetComponent<Renderer>(out var renderer) ||
            renderer.sharedMaterial == null || renderer.sharedMaterial.name != OpeningMaterial)
            throw new InvalidOperationException("找不到《SOS》开场屏幕及其原始材质");

        ActivationTrack activation = null;
        PlayableDirector openingDirector = null;
        TimelineAsset openingTimeline = null;
        foreach (var root in source.GetRootGameObjects())
            foreach (var director in root.GetComponentsInChildren<PlayableDirector>(true))
                if (director.playableAsset is TimelineAsset timeline)
                    foreach (var track in timeline.GetOutputTracks())
                    {
                        if (track is not ActivationTrack candidate || candidate.mutedInHierarchy ||
                            director.GetGenericBinding(candidate) != monitor.gameObject)
                            continue;
                        if (activation != null)
                            throw new InvalidOperationException("《SOS》开场屏幕匹配到多条激活轨");
                        activation = candidate;
                        openingDirector = director;
                        openingTimeline = timeline;
                    }
        if (activation == null)
            throw new InvalidOperationException("找不到《SOS》原时间轴到 MONITOR_Other 的激活绑定");

        var ranges = new List<(double Start, double End)>();
        var coversOpening = false;
        // Timeline's concrete activation clip is internal to its assembly.
        var clipType = typeof(ActivationTrack).Assembly.GetType("UnityEngine.Timeline.ActivationPlayableAsset", true);
        foreach (var clip in activation.GetClips())
        {
            if (!(clip.end > clip.start) || clip.asset?.GetType() != clipType)
                throw new InvalidOperationException("《SOS》屏幕激活片段数据无效");
            ranges.Add((clip.start, clip.end));
            coversOpening |= clip.start == 0d && clip.end > PrismSosOpeningMotion.CutTime;
        }
        if (!coversOpening)
            throw new InvalidOperationException("《SOS》开场屏幕激活范围与运镜预览不匹配");
        return new PrismSosStageScreen(ranges.ToArray(), PrismSosSpotlights.Read(source),
            PrismSosSceneLighting.Read(source, stage, openingDirector, openingTimeline));
    }

    internal void Bind(GameObject stage)
    {
        var monitor = stage.transform.Find(OpeningScreenPath);
        if (monitor == null || !monitor.TryGetComponent<MeshRenderer>(out var renderer) || !renderer.enabled ||
            !monitor.TryGetComponent<MeshFilter>(out var openingMesh) || openingMesh.sharedMesh == null ||
            openingMesh.sharedMesh.subMeshCount != 1)
            throw new InvalidOperationException("组装后的《SOS》开场屏幕不可用");
        // The two verified assets share the mesh, material, texture and local
        // matrices of MONITOR_1 (standalone) and MONITOR_Live (MV).
        // Runtime capture stays disabled; we only use the serialized image.
        var standby = stage.transform.Find(StandbyScreenPath);
        if (standby == null || !standby.TryGetComponent<MeshFilter>(out var mesh) ||
            mesh.sharedMesh == null || mesh.sharedMesh.name != "MONITOR_1" ||
            !standby.TryGetComponent<Renderer>(out var idleRenderer) || !idleRenderer.enabled ||
            idleRenderer.sharedMaterial == null || idleRenderer.sharedMaterial.name != "M_Screen_1_ScenePreview" ||
            idleRenderer.sharedMaterial.mainTexture == null ||
            idleRenderer.sharedMaterial.mainTexture.name != StandbyTexture)
            throw new InvalidOperationException("《SOS》原舞台待机屏幕图样未能绑定");
        _previewScreen = renderer;
        _standbyScreen = standby.gameObject;
        _stage = stage.transform;
        BindOpeningMaterials(stage, renderer);
        _spotlights.Bind(_stage);
        _lighting.Bind(_stage);
        Apply(null);
    }

    static void BindOpeningMaterials(GameObject stage, Renderer monitor)
    {
        // Unity's scene preview shader only reads one texture. On these four
        // surfaces that drops the stage's real LED mask and its RGB intensity,
        // turning the display into an unmodulated grey wash at the opening.
        var bindings = stage.GetComponent<PrismSceneMaterialBindings>();
        var group = stage.transform.Find(DotGroupPath);
        if (bindings == null || group == null || group.childCount != DotPanels.Length)
            throw new InvalidOperationException("《SOS》屏幕点阵的原始四面网格未找到");
        // Restore the pair together. The compatibility path moved the base
        // panel to 3010, where it overwrote the original additive layer (2120).
        var baseScreen = bindings.GetSource(monitor.sharedMaterial);
        if (baseScreen == null || baseScreen.name != OpeningMaterial || baseScreen.shader == null ||
            baseScreen.shader.name != OpeningShader || !baseScreen.shader.isSupported ||
            baseScreen.renderQueue != 2110)
            throw new InvalidOperationException("《SOS》开场屏幕的原着色器或渲染顺序未通过校验");
        monitor.sharedMaterial = baseScreen;
        foreach (var name in DotPanels)
        {
            var panel = group.Find(name);
            if (panel == null || !panel.TryGetComponent<MeshRenderer>(out var renderer) || renderer.sharedMaterials.Length != 1)
                throw new InvalidOperationException("《SOS》点阵面片无效：" + name);
            var material = bindings.GetSource(renderer.sharedMaterial);
            if (material == null || material.name != DotMaterialName || material.shader == null ||
                material.shader.name != DotShaderName || !material.shader.isSupported ||
                material.GetTexture("_MainTex")?.name != "Stage_000500_ScreenFrame_light" ||
                material.GetTexture("_LightTex")?.name != DotMaskName ||
                material.GetTextureScale("_LightTex") != new Vector2(175, 155) ||
                material.renderQueue != 2120)
                throw new InvalidOperationException("《SOS》点阵材质、原游戏着色器或灯珠贴图未通过校验：" + name);
            renderer.sharedMaterial = material;
        }
    }

    internal PrismSosStageVideo OpenVideo() => new(_stage);
    internal void ApplyExportLight(double time) => _lighting.Apply(time);

    internal bool OpeningVisible(double seconds)
    {
        foreach (var (start, end) in _intervals)
            if (seconds >= start && seconds < end) return true;
        return false;
    }

    internal void Apply(double? seconds, bool movieVisible = false)
    {
        if (_previewScreen == null || _standbyScreen == null) return;
        var active = seconds.HasValue && !movieVisible && OpeningVisible(seconds.Value);
        // These screens share the same geometry; never draw both.
        if (_standbyScreen.activeSelf && seconds.HasValue)
            _standbyScreen.SetActive(false);
        if (_previewScreen.gameObject.activeSelf != active)
            _previewScreen.gameObject.SetActive(active);
        if (!_standbyScreen.activeSelf && !seconds.HasValue)
            _standbyScreen.SetActive(true);
        _spotlights.Apply(seconds);
        _lighting.Apply(seconds);
    }
}

// The game director's Effect Always Track points outside the cloned stage subtree.
// Trigger times come from its two EffectPlayMarkers; each EffectController's
// lifetime matches the duration of its original non-looping Animator clip.
internal sealed class PrismSosSpotlights
{
    internal const string RootName = "SosAuthoredSpotlights";
    internal const string Opening = "ef_Lv_019_Light_Spot_A01_OnLoopOff_000";
    internal const string Reprise = "ef_Lv_019_Light_Spot_A01_OnLoopOff_001";
    internal const double OpeningTime = 1d / 60d;
    internal const double RepriseTime = 63.2d;
    readonly Cue[] _cues;

    sealed class Cue
    {
        internal Transform Source;
        internal GameObject Copy;
        internal Animator Animator;
        internal ParticleSystem[] Particles;
        internal double Time;
        internal float Duration;
        internal double Previous = -1;
    }

    PrismSosSpotlights(Cue[] cues) => _cues = cues;

    internal static PrismSosSpotlights Read(Scene scene)
    {
        var root = Array.Find(scene.GetRootGameObjects(), go => go.name == "EffectPlayer");
        var group = root != null ? root.transform.Find("Effect_019") : null;
        if (group == null)
            throw new InvalidOperationException("《SOS》找不到时间轴绑定的 EffectPlayer/Effect_019");
        Cue ReadCue(string name, double time, float duration)
        {
            var source = group.Find(name);
            var controller = source != null ? source.GetComponent<Animator>()?.runtimeAnimatorController : null;
            var clips = controller != null ? controller.animationClips : null;
            if (clips?.Length != 1 || clips[0].name != "an" + name.Substring(2) || clips[0].isLooping ||
                Mathf.Abs(clips[0].length - duration) > .001f || source.gameObject.activeSelf)
                throw new InvalidOperationException("《SOS》舞台聚光动画资源与原轨道记录不一致：" + name);
            return new Cue { Source = source, Time = time, Duration = duration };
        }
        return new PrismSosSpotlights(new[] { ReadCue(Opening, OpeningTime, 548f / 30f), ReadCue(Reprise, RepriseTime, 414f / 30f) });
    }

    internal void Bind(Transform stage)
    {
        var group = new GameObject(RootName).transform;
        group.SetParent(stage, false);
        foreach (var cue in _cues)
        {
            cue.Copy = PrismStageSky.CopyWorldGeometry(group, cue.Source, cue.Source.name, false);
            cue.Source = null;
            cue.Animator = cue.Copy.GetComponent<Animator>();
            cue.Animator.speed = 0f;
            cue.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            cue.Particles = cue.Copy.GetComponentsInChildren<ParticleSystem>(true);
            if (cue.Particles.Length != 9)
                throw new InvalidOperationException("《SOS》舞台聚光粒子层不完整：" + cue.Copy.name);
            foreach (var particle in cue.Particles)
            {
                var main = particle.main;
                main.playOnAwake = false;
                var renderer = particle.GetComponent<ParticleSystemRenderer>();
                if (!renderer.enabled) continue;
                var material = renderer.sharedMaterial;
                if (material == null || material.shader == null || !material.shader.isSupported ||
                    material.shader.name != "Prism/Particles/Standard Unlit" || material.mainTexture == null ||
                    (renderer.renderMode == ParticleSystemRenderMode.Mesh && renderer.mesh == null))
                    throw new InvalidOperationException("《SOS》舞台聚光缺少原始网格或材质：" + particle.name);
            }
        }
    }

    internal void Apply(double? seconds)
    {
        foreach (var cue in _cues)
        {
            var elapsed = seconds.HasValue ? seconds.Value - cue.Time : -1d;
            if (elapsed < 0d || elapsed >= cue.Duration)
            {
                if (cue.Copy.activeSelf) cue.Copy.SetActive(false);
                cue.Previous = -1;
                continue;
            }
            if (elapsed == cue.Previous) continue;
            var restart = elapsed < cue.Previous || cue.Previous < 0d;
            if (!cue.Copy.activeSelf)
            {
                cue.Copy.SetActive(true);
                cue.Animator.Rebind();
            }
            cue.Animator.Play(0, 0, (float)(elapsed / cue.Duration));
            cue.Animator.Update(0f);
            var delta = (float)(restart ? elapsed : elapsed - cue.Previous);
            foreach (var particle in cue.Particles)
                particle.Simulate(delta, withChildren: false, restart: restart, fixedTimeStep: false);
            cue.Previous = elapsed;
        }
    }
}
