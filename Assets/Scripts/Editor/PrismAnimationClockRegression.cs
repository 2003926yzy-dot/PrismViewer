using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

public static class PrismAnimationClockRegression
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static void Set(AnimationPlayer player, string field, object value) => typeof(AnimationPlayer).GetField(field, Private).SetValue(player, value);
    static T Get<T>(AnimationPlayer player, string field) => (T)typeof(AnimationPlayer).GetField(field, Private).GetValue(player);
    static void Near(double actual, double expected, string label)
    { if (Math.Abs(actual - expected) > .00002) throw new Exception($"Animation clock {label}: {actual:R} != {expected:R}"); }

    public static void Validate()
    {
        foreach (var invalid in new[] { 0f, -1f, float.NaN, float.NegativeInfinity, float.PositiveInfinity })
            Near(PrismAnimationClock.Delta(invalid, false, 1f / 60f), 0, "zero/invalid must not invent elapsed time");
        Near(PrismAnimationClock.Delta(.001f, true, 1f / 30f), 1f / 30f, "fixed capture remains independent");
        Near(PrismAnimationClock.Delta(.001f, true, 0f), .001f, "realtime natural capture");
        Near(PrismAnimationClock.Delta(.5f, false, 0f), .5f, "hitch is elapsed animation time");
        var clock = new PrismAnimationClock();
        Near(clock.Step(500, false, 0), 0, "uninitialized clock");
        clock.Reset(1000); Near(clock.Step(1000, false, 0), 0, "loading excluded");
        Near(clock.Step(1000.001, false, 0), .001, "high FPS realtime stamp");
        Near(clock.Step(double.NaN, false, 0), 0, "invalid timestamp");
        Near(clock.Step(1000.501, false, 0), .5, "hitch elapsed");
        clock.Reset(2000); Near(clock.Step(2000.002, false, 0), .002, "capture resume excludes export");
        Near(clock.Step(1999, false, 0), 0, "clock regression");
        Near(clock.Step(1999.001, true, 1f / 30f), 1f / 30f, "fixed mode independent of realtime");

        var host = new GameObject("__AnimationClockRegression");
        var model = new GameObject("ClockModel");
        var bone = new GameObject("Bone").transform; bone.SetParent(model.transform, false);
        var clip = new AnimationClip { name = "ClockFixture", legacy = true };
        clip.SetCurve("Bone", typeof(Transform), "m_LocalPosition.x", AnimationCurve.Linear(0, 0, 1000, 1000));
        var animator = model.AddComponent<Animator>(); animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        var player = host.AddComponent<AnimationPlayer>();
        var graph = PlayableGraph.Create("ClockRegression"); graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        var tickGraph = typeof(AnimationPlayer).GetMethod("TickPlayableGraph", Private);
        var tickDirect = typeof(AnimationPlayer).GetMethod("TickDirectSampleFallback", Private);
        try
        {
            // The same synthetic curve is also exercised through the native
            // Animator output, not only through a standalone arithmetic helper.
            clip.legacy = false;
            var playable = AnimationClipPlayable.Create(graph, clip); playable.SetSpeed(1);
            AnimationPlayableOutput.Create(graph, "ClockBody", animator).SetSourcePlayable(playable);
            graph.Play();
            Set(player, "_graph", graph); Set(player, "_clipPlayable", playable);
            Set(player, "_currentClip", clip); Set(player, "_playingModel", model); Set(player, "_animator", animator);
            Set(player, "_loopDuration", 1000d); Set(player, "_naturalPreviewBakeCapture", true);
            foreach (var fps in new[] { 5, 15, 30, 60, 120, 240, 360, 480, 1000 })
            {
                var elapsed = 1f / fps; double sum = 0;
                clock.Reset(1000);
                for (var i = 1; i <= fps * 2; i++) sum += clock.Step(1000d + i / (double)fps, false, 0);
                Near(sum, 2, "realtime seconds @" + fps);
                Set(player, "_naturalPreviewBakeStep", elapsed);
                playable.SetTime(0); graph.Evaluate(0);
                for (var i = 0; i < fps * 2; i++) tickGraph.Invoke(player, null);
                Near(playable.GetTime(), 2, "native graph @" + fps);
                Near(bone.localPosition.x, 2, "native sampled pose @" + fps);
                Set(player, "_sampleTime", 0d);
                for (var i = 0; i < fps * 2; i++) tickDirect.Invoke(player, null);
                Near(Get<double>(player, "_sampleTime"), 2, "direct sample @" + fps);
                Near(bone.localPosition.x, 2, "direct sampled pose @" + fps);
                Debug.Log($"[AnimationClockRegression] fps={fps} elapsed={sum:F6} graph={playable.GetTime():F6} direct={Get<double>(player, "_sampleTime"):F6}");
            }
            // A stalled clock must not advance, including the manual graph path.
            Set(player, "_naturalPreviewBakeCapture", false);
            Near(PrismAnimationClock.Delta(0f, false, 0f), 0, "stalled clock");
            // Both the pre-physics hook and LateUpdate fallback may be invoked
            // in a frame, but the body is still advanced only once.
            Set(player, "_naturalPreviewBakeCapture", true); Set(player, "_naturalPreviewBakeStep", 1f / 480f);
            Set(player, "_previewBodySampleFrame", -1);
            var sample = typeof(AnimationPlayer).GetMethod("EvaluatePreviewBodyBeforePhysics", Private | BindingFlags.Public);
            var start = playable.GetTime(); sample.Invoke(player, null); sample.Invoke(player, null);
            Near(playable.GetTime() - start, 1f / 480f, "same-frame duplicate hook");
            // Offline fixed-step capture must still stop at the clip endpoint.
            Set(player, "_loopDuration", .5d); Set(player, "_naturalPreviewBakeStep", .1f);
            playable.SetTime(0); Set(player, "_sampleTime", 0d);
            for (var i = 0; i < 10; i++) { tickGraph.Invoke(player, null); tickDirect.Invoke(player, null); }
            Near(playable.GetTime(), .5d, "capture endpoint graph");
            Near(Get<double>(player, "_sampleTime"), .5d, "capture endpoint direct");
            Debug.Log("[AnimationClockRegression] PASS 5..1000fps=1x nativeGraph=True direct=True invalidDelta=True frameGuard=True fixedCapture=True loadingExcluded=True captureResume=True");
        }
        finally
        {
            if (graph.IsValid()) graph.Destroy();
            UnityEngine.Object.DestroyImmediate(host); UnityEngine.Object.DestroyImmediate(model); UnityEngine.Object.DestroyImmediate(clip);
        }
    }
}
