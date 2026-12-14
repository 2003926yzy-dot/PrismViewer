using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

public sealed partial class PrismSceneVisibilityProbe
{
    IEnumerator VerifyLocalMv(CharacterLoader loader, string[] args, string output)
    {
        var index = Array.IndexOf(args, "-prismLocalMvProbe");
        Check(index + 1 < args.Length, "Supply the original Local MV test bundle.");
        var bundle = args[index + 1];
        loader.OpenLocalMv(bundle + ".missing");
        Check(!loader.IsLivePreview && loader.SosVideoStatus?.Contains("未找到") == true,
            "Missing local bundle did not report an error");

        loader.OpenLocalMv(bundle);
        Check(loader.IsLocalMvPreview && !loader.SosTimelineReady, "Loading was exposed as a playable MV");
        loader.ClearScene();
        var limit = Time.realtimeSinceStartupAsDouble + 20;
        while (!loader.CanOpenLocalMv && Time.realtimeSinceStartupAsDouble < limit) yield return null;
        Check(loader.CanOpenLocalMv && !loader.IsLivePreview, "Canceled load did not release the bundle");

        loader.OpenLocalMv(bundle);
        limit = Time.realtimeSinceStartupAsDouble + 20;
        while (loader.IsLivePreview && !loader.SosTimelineReady && Time.realtimeSinceStartupAsDouble < limit) yield return null;
        Check(loader.IsLocalMvPreview && loader.SosTimelineReady && !loader.IsSosVideoMode && loader.LocalMvPerformerCount == 2 &&
            Math.Abs(loader.LiveDuration - 3d) < .001d && Math.Abs(loader.LiveAudioDuration - 3d) < .001d,
            loader.SosVideoStatus ?? "The local MV did not open with two bound performers and the full soundtrack");

        var root = loader.LocalMvCamera.transform.parent.parent;
        var copper = root.Find("Copper/Head");
        var teal = root.Find("Teal/Head");
        var copperMouth = copper.Find("Mouth").GetComponent<SkinnedMeshRenderer>();
        var tealMouth = teal.Find("Mouth").GetComponent<SkinnedMeshRenderer>();

        Check(loader.SeekSosTimeline(.75d, true), "First scrub was rejected");
        yield return WaitForTimelineFrame(loader, .75d);
        var firstCamera = probeCamera.transform.position;
        var firstCopper = copper.localPosition.y;
        var firstTeal = teal.localPosition.y;
        Check(loader.SosTimelinePaused && loader.LiveAudibleTime < 0d, "Scrub did not pause the soundtrack");
        Check(Vector3.Distance(firstCamera, loader.LocalMvCamera.transform.position) < .001f &&
            Vector3.Distance(firstCamera, new Vector3(-.325f, 1.3f, -6f)) < .01f &&
            Mathf.Abs(probeCamera.fieldOfView - 38f) < .001f,
            $"The viewer camera did not follow its authored track (viewer={firstCamera:F4}, " +
            $"source={loader.LocalMvCamera.transform.position:F4}, fov={probeCamera.fieldOfView:F3})");
        Check(firstCopper > 1.7f && firstTeal < 1.7f &&
            Mathf.Abs(copperMouth.GetBlendShapeWeight(0) - 20f) < .02f &&
            Mathf.Abs(tealMouth.GetBlendShapeWeight(0) - 57.5f) < .02f,
            "The two animation and mouth tracks did not independently move on the same frame");
        CaptureFrame();
        File.WriteAllBytes(Path.Combine(output, "local-mv-pair.png"), readback.EncodeToPNG());
        var copperPixels = pixels.Count(pixel => pixel.r > pixel.g + 25 && pixel.r > pixel.b + 25);
        var tealPixels = pixels.Count(pixel => pixel.g > pixel.r + 25 && pixel.b > pixel.r + 20);
        Check(copperPixels > 400 && tealPixels > 400,
            $"Both authored performers must be visible (pixels={copperPixels}/{tealPixels}, " +
            $"camera={firstCamera:F3}, heads={probeCamera.WorldToViewportPoint(copper.position):F3}/" +
            $"{probeCamera.WorldToViewportPoint(teal.position):F3}, mask={probeCamera.cullingMask})");

        Check(loader.SeekSosTimeline(1.5d, true), "Forward scrub was rejected");
        yield return WaitForTimelineFrame(loader, 1.5d);
        Check(copper.localPosition.y > firstCopper && teal.localPosition.y < firstTeal &&
            Vector3.Distance(firstCamera, probeCamera.transform.position) > .2f &&
            Mathf.Abs(copperMouth.GetBlendShapeWeight(0) - 40f) < .02f,
            "The next scrub did not update motion, camera, and mouth weights");

        Check(loader.SeekSosTimeline(.75d, false), "Backward scrub was rejected");
        yield return WaitForTimelineFrame(loader, .75d);
        Check(Vector3.Distance(firstCamera, probeCamera.transform.position) < .001f &&
            Mathf.Abs(copper.localPosition.y - firstCopper) < .001f && Mathf.Abs(teal.localPosition.y - firstTeal) < .001f &&
            Mathf.Abs(tealMouth.GetBlendShapeWeight(0) - 57.5f) < .02f,
            "A subsequent visit to the same frame changed the animation, mouth weight, or camera");

        Check(loader.SeekSosTimeline(1.5d, false, resumeAfterSeek: true), "Resume from scrub was rejected");
        limit = Time.realtimeSinceStartupAsDouble + 5;
        while (loader.IsLivePreview && loader.SosVideoSeconds < 1.7d && Time.realtimeSinceStartupAsDouble < limit) yield return null;
        Check(loader.SosVideoSeconds >= 1.7d && !loader.SosTimelinePaused && loader.LiveAudibleTime >= 1.5d,
            "Timeline and audio did not resume from the scrubbed position");
        CheckLiveAudioPosition(loader);
        Check(loader.SeekSosTimeline(loader.LiveDuration, false), "End seek was rejected");
        yield return WaitForTimelineFrame(loader, 3d);
        loader.ToggleSosTimelinePause();
        Check(!loader.SosTimelinePaused && loader.SosVideoSeconds == 0d, "Play at the end did not restart at frame zero");

        loader.ClearScene();
        yield return null;
        Check(!loader.IsLivePreview && !loader.SosTimelineReady && loader.LocalMvCamera == null &&
            GameObject.Find("PrismLocalMv") == null && loader.LiveAudibleTime < 0d,
            "Leaving MV did not release the stage, soundtrack, and camera");
        Debug.Log("[LocalMvPlayer] PASS two performers, two mouth tracks, camera, audio, scrub, replay, canceled load and teardown");
    }
}
