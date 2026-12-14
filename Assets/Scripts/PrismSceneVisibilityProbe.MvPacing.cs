using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MagicaCloth2;
using UnityEngine;
using UnityEngine.Rendering;

public sealed partial class PrismSceneVisibilityProbe
{
    IEnumerator VerifyMvPacing(CharacterLoader loader, ViewerUI ui, bool requireSmoothClock)
    {
        yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_2219_18imcf_00.prefab", "318010");
        SetTargetSize(1600, 900);
        Application.targetFrameRate = 60;
        loader.ToggleSosStageVideo();
        while (loader.IsLivePreview && !loader.SosTimelineReady) yield return null;
        Check(loader.SosTimelineReady, loader.SosVideoStatus ?? "Could not start SOS");
        yield return MeasureMvPacing(loader, "original-60", requireSmoothClock);
        Application.targetFrameRate = -1;
        yield return MeasureMvPacing(loader, "original-uncapped", requireSmoothClock);
        loader.ToggleSosStageVideo();
        Debug.Log("[MvPacing] PASS original outfit with authored SOS camera, soundtrack and video");
    }

    IEnumerator MeasureMvPacing(CharacterLoader loader, string label, bool requireSmoothClock)
    {
        Check(loader.SeekSosTimeline(19d, false, true), "Could not restart the test at the SOS video section");
        while (loader.IsLivePreview && (loader.SosTimelinePaused || loader.SosVideoSeconds < 19.5d)) yield return null;
        Check(loader.IsLivePreview, loader.SosVideoStatus ?? "SOS stopped during the playback test");
        var request = new RenderPipeline.StandardRequest { destination = target };
        var frameTimes = new List<double>();
        var renderTimes = new List<double>();
        var physicsTimes = new List<double>();
        double physicsStart = 0d;
        void BeforePhysics() => physicsStart = Time.realtimeSinceStartupAsDouble;
        void AfterPhysics() => physicsTimes.Add(Time.realtimeSinceStartupAsDouble - physicsStart);
        void Render()
        {
            var start = Time.realtimeSinceStartupAsDouble;
            RenderPipeline.SubmitRenderRequest(probeCamera, request);
            renderTimes.Add(Time.realtimeSinceStartupAsDouble - start);
        }

        AudioSettings.GetDSPBufferSize(out var audioBuffer, out _);
        var startDsp = AudioSettings.dspTime;
        var startTime = Time.realtimeSinceStartupAsDouble;
        var priorWall = startTime;
        var priorSample = loader.SosVideoSeconds;
        var priorDsp = startDsp;
        var heldAnimation = 0;
        var heldDsp = 0;
        var largestJump = 0d;
        MagicaManager.OnPreSimulation += BeforePhysics;
        MagicaManager.OnPostSimulation += AfterPhysics;
        MagicaManager.lastAfterLateUpdateDelegate += Render;
        try
        {
            while (priorWall - startTime < 2.6d && loader.IsLivePreview)
            {
                yield return null;
                var wall = Time.realtimeSinceStartupAsDouble;
                var sample = loader.SosVideoSeconds;
                var dsp = AudioSettings.dspTime;
                if (sample - priorSample < .00005d) heldAnimation++;
                if (dsp - priorDsp < .00005d) heldDsp++;
                largestJump = Math.Max(largestJump, sample - priorSample);
                frameTimes.Add(wall - priorWall);
                priorWall = wall;
                priorSample = sample;
                priorDsp = dsp;
            }
        }
        finally
        {
            MagicaManager.OnPreSimulation -= BeforePhysics;
            MagicaManager.OnPostSimulation -= AfterPhysics;
            MagicaManager.lastAfterLateUpdateDelegate -= Render;
        }
        Check(frameTimes.Count > 80 && renderTimes.Count > 80, "Too few real rendered MV frames");
        var duration = priorWall - startTime;
        var sync = Math.Abs(loader.SosVideoSeconds - loader.LiveAudibleTime);
        Debug.Log($"[MvPacing] {label} frames={frameTimes.Count} fps={frameTimes.Count / duration:F1} " +
            $"heldPose={heldAnimation} heldDSP={heldDsp} dspBlock={1000d * audioBuffer / AudioSettings.outputSampleRate:F2}ms " +
            $"maxPoseStep={largestJump * 1000:F2}ms frame={PacingStats(frameTimes)} URP={PacingStats(renderTimes)} " +
            $"Magica={PacingStats(physicsTimes)} audioError={sync * 1000:F2}ms");
        if (requireSmoothClock)
            Check(heldAnimation <= 1 && sync < .12d && loader.SosVideoDisplayedFrame > 0,
                "The MV pose repeated or lost sync during ordinary playback");
    }

    static string PacingStats(List<double> times)
    {
        if (times.Count == 0) return "n=0";
        times.Sort();
        return $"p50:{times[times.Count / 2] * 1000:F2}/p95:{times[(int)((times.Count - 1) * .95)] * 1000:F2}/" +
               $"max:{times.Last() * 1000:F2}ms";
    }
}
