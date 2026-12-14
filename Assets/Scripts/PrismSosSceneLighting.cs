using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;

internal sealed class PrismSosSceneLighting
{
    const string KeyPath = "Directional Light";
    readonly Color Ambient;
    readonly AmbientMode AmbientType;
    readonly TimelineClip[] Directional;
    readonly TimelineClip[] Personal;
    readonly Quaternion KeyRotation;
    readonly double RotationStart;
    Light _key;
    Light _oldSun;
    AmbientMode _oldAmbientMode;
    Quaternion _oldRotation;
    Color _oldAmbient, _oldKey, _oldPersonal, _oldSkin, _lastPersonal;
    float _oldIntensity;
    bool _running;

    PrismSosSceneLighting(Color ambient, AmbientMode ambientType, TimelineClip[] directional,
        TimelineClip[] personal, Quaternion rotation, double rotationStart)
    {
        Ambient = ambient; AmbientType = ambientType; Directional = directional;
        Personal = personal; KeyRotation = rotation; RotationStart = rotationStart;
    }

    internal static PrismSosSceneLighting Read(Scene source, Transform stage, PlayableDirector director, TimelineAsset timeline)
    {
        var normal = timeline.GetRootTracks().Single(track => track.name == "Effect").GetChildTracks()
            .Single(track => track.name == "NormalCamera");
        var lightTrack = normal.GetChildTracks().OfType<PRISM.LightingTrack>().Single();
        var rotationTrack = normal.GetChildTracks().OfType<PRISM.RotationTrack>().Single();
        var character = normal.GetChildTracks().Single(track => track.name == "PersonalLight").GetChildTracks()
            .Single(track => track.name == "Character0");
        var personalTrack = character.GetChildTracks().OfType<PRISM.PersonalLightTrack>().Single();
        var sourceLight = stage.Find(KeyPath)?.GetComponent<Light>();
        if (sourceLight == null || sourceLight.type != LightType.Directional ||
            director.GetGenericBinding(lightTrack) != sourceLight || director.GetGenericBinding(rotationTrack) != sourceLight.transform ||
            lightTrack.mutedInHierarchy || rotationTrack.mutedInHierarchy || personalTrack.mutedInHierarchy)
            throw new InvalidOperationException("《SOS》普通镜头的灯光轨绑定与原场景不一致");
        var lights = lightTrack.GetClips().ToArray();
        var personal = personalTrack.GetClips().ToArray();
        var rotation = rotationTrack.GetClips().Single();
        if (lights.Length != 5 || personal.Length != 5 || !(rotation.end > rotation.start) ||
            lights.Any(c => c.asset is not PRISM.LightingClip { behaviour: not null }) ||
            personal.Any(c => c.asset is not PRISM.PersonalLightClip { behaviour: not null }) ||
            rotation.asset is not PRISM.RotationClip { behaviour: { } settings })
            throw new InvalidOperationException("《SOS》普通镜头灯光片段无法读取");
        var previous = SceneManager.GetActiveScene();
        if (!SceneManager.SetActiveScene(source))
            throw new InvalidOperationException("《SOS》原场景环境色无法读取");
        try
        {
            return new PrismSosSceneLighting(RenderSettings.ambientSkyColor, RenderSettings.ambientMode,
                lights, personal, Quaternion.Euler(settings.eulerRotation), rotation.start);
        }
        finally { SceneManager.SetActiveScene(previous); }
    }

    internal void Bind(Transform stage)
    {
        _key = stage.Find(KeyPath)?.GetComponent<Light>();
        if (_key == null) throw new InvalidOperationException("《SOS》缺少组装后的舞台主光");
    }

    internal void Apply(double? seconds)
    {
        if (!seconds.HasValue)
        {
            if (!_running) return;
            _running = false;
            _key.transform.localRotation = _oldRotation;
            _key.color = _oldKey;
            _key.intensity = _oldIntensity;
            RenderSettings.sun = _oldSun;
            RenderSettings.ambientMode = _oldAmbientMode;
            RenderSettings.ambientSkyColor = _oldAmbient;
            RecoveredPrismShaderGlobals.SetPersonalLight(0, _oldPersonal);
            RecoveredPrismShaderGlobals.SetPersonalLight(3, _oldSkin);
            return;
        }
        if (!_running)
        {
            _running = true;
            _oldSun = RenderSettings.sun;
            _oldAmbientMode = RenderSettings.ambientMode;
            _oldAmbient = RenderSettings.ambientSkyColor;
            _oldRotation = _key.transform.localRotation;
            _oldKey = _key.color;
            _oldIntensity = _key.intensity;
            _oldPersonal = RecoveredPrismShaderGlobals.GetPersonalLight(0);
            _oldSkin = RecoveredPrismShaderGlobals.GetPersonalLight(3);
            _lastPersonal = Color.clear;
            RenderSettings.sun = _key;
            RenderSettings.ambientMode = AmbientType;
            RenderSettings.ambientSkyColor = Ambient;
        }
        var time = seconds.Value;
        _key.transform.localRotation = time < RotationStart ? _oldRotation : KeyRotation;
        var color = Color.clear;
        var strength = 0f;
        foreach (var clip in Directional)
        {
            var weight = Weight(clip, time);
            if (weight == 0) continue;
            var settings = ((PRISM.LightingClip)clip.asset).behaviour;
            color += settings.color * weight;
            strength += settings.intensity * weight;
        }
        _key.color = color;
        _key.intensity = strength;
        color = Color.clear;
        foreach (var clip in Personal)
        {
            var weight = Weight(clip, time);
            if (weight != 0)
                color += ((PRISM.PersonalLightClip)clip.asset).behaviour.color * weight;
        }
        if (_lastPersonal != color)
        {
            // General materials use slot 0; native Fuyuko body and face keep
            // the captured slot 3. A solo performer owns both in this route.
            RecoveredPrismShaderGlobals.SetPersonalLight(0, color);
            RecoveredPrismShaderGlobals.SetPersonalLight(3, color);
            _lastPersonal = color;
        }
    }

    static float Weight(TimelineClip clip, double time) =>
        time >= clip.start && time < clip.end ? clip.EvaluateMixIn(time) * clip.EvaluateMixOut(time) : 0f;
}
