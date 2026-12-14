using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

public enum PrismAnimationClipRole { Unknown, Humanoid, Generic, Lip }

public static class PrismAnimationClipRoles
{
    static readonly Dictionary<string, PrismAnimationClipRole> roles = new(StringComparer.OrdinalIgnoreCase);
    public static int Revision { get; private set; }
    static string Key(string bundle, string name) => bundle + "|" + PrismBodyAnimationCatalog.MotionName(name);
    public static PrismAnimationClipRole Get(string bundle, string name) =>
        roles.TryGetValue(Key(bundle, name), out var role) ? role : PrismAnimationClipRole.Unknown;
    public static PrismAnimationClipRole Record(string bundle, string name, AnimationClip clip)
    {
        var role = clip == null ? PrismAnimationClipRole.Unknown : clip.humanMotion ? PrismAnimationClipRole.Humanoid :
            PrismLipClipSampler.IsLipClip(clip) ? PrismAnimationClipRole.Lip : PrismAnimationClipRole.Generic;
        var key = Key(bundle, name);
        if (!roles.TryGetValue(key, out var previous) || previous != role) { roles[key] = role; Revision++; }
        return role;
    }
}

// Game Timeline binds its Lip Animation Track to LayerWeightReciever, NOT the
// character Animator. These exact five Transform names were verified against
// the scene and the AnimationClip's serialized CRC32 path bindings.
public static class PrismLipClipSampler
{
    static readonly string[] names = { "LipA", "LipI", "LipU", "LipE", "LipO" };
    static readonly Dictionary<AnimationClip, bool> kinds = new();
    static GameObject receiver;
    static Transform[] channels;
    static Animator animator;
    static bool[] boundChannels;
    static AnimationClip currentClip;
    static PlayableGraph graph;
    static AnimationClipPlayable playable;
    static readonly Vector3 Unbound = new(1234.567f, -4321.25f, 777.125f);

    static void EnsureReceiver()
    {
        if (receiver != null) return;
        receiver = new GameObject("__PrismIsolatedLipReceiver") { hideFlags = HideFlags.HideAndDontSave };
        if (Application.isPlaying) UnityEngine.Object.DontDestroyOnLoad(receiver);
        channels = new Transform[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            channels[i] = new GameObject(names[i]) { hideFlags = HideFlags.HideAndDontSave }.transform;
            channels[i].SetParent(receiver.transform, false);
            channels[i].localPosition = Unbound;
        }
        animator = receiver.AddComponent<Animator>();
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
    }

    static void EnsureGraph(AnimationClip clip)
    {
        if (currentClip == clip && graph.IsValid()) return;
        // A fresh Animator must capture the sentinel as its unbound rest pose.
        // Reusing an Animator remembers the previous clip's default writes and
        // would mistake those resets for bindings in a completely unrelated clip.
        ReleaseReceiver();
        EnsureReceiver();
        graph = PlayableGraph.Create("PrismIsolatedLipPreview");
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        playable = AnimationClipPlayable.Create(graph, clip);
        playable.SetApplyFootIK(false);
        playable.SetApplyPlayableIK(false);
        playable.SetDuration(double.PositiveInfinity);
        var output = AnimationPlayableOutput.Create(graph, "LayerWeightReciever", animator);
        output.SetSourcePlayable(playable);
        graph.Play();
        graph.Evaluate(0f);
        boundChannels = new bool[channels.Length];
        for (var i = 0; i < channels.Length; i++)
            boundChannels[i] = channels[i].localPosition != Unbound;
        currentClip = clip;
    }

    public static bool IsLipClip(AnimationClip clip)
    {
        if (clip == null || clip.humanMotion) return false;
        if (kinds.TryGetValue(clip, out var known)) return known;
        EnsureGraph(clip);
        var bound = false;
        foreach (var channelBound in boundChannels) if (channelBound) { bound = true; break; }
        kinds[clip] = bound;
        return bound;
    }

    public static (float a, float i, float u, float e, float o) Sample(AnimationClip clip, float time)
    {
        EnsureGraph(clip);
        foreach (var channel in channels) channel.localPosition = Vector3.zero;
        playable.SetTime(time);
        graph.Evaluate(0f);
        // AnimatorLayerWeightReceiver.TryGetWeightValue (RVA 0x4914CF0)
        // reads Transform.localPosition.x as its weight.
        return (Weight(0), Weight(1), Weight(2), Weight(3), Weight(4));
    }

    static float Weight(int index) => boundChannels[index] ? channels[index].localPosition.x : 0f;

    static void ReleaseReceiver()
    {
        if (graph.IsValid()) graph.Destroy();
        if (receiver != null)
        {
            animator.enabled = false;
            if (Application.isPlaying) UnityEngine.Object.Destroy(receiver);
            else UnityEngine.Object.DestroyImmediate(receiver);
        }
        receiver = null; channels = null; boundChannels = null; animator = null; currentClip = null;
    }

#if UNITY_EDITOR
    public static void ClearForValidation()
    {
        ReleaseReceiver(); kinds.Clear();
    }
#endif
}
