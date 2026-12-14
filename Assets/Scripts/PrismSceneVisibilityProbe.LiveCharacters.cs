using System;
using System.Collections;
using System.Linq;
using UnityEngine;

public sealed partial class PrismSceneVisibilityProbe
{
    IEnumerator VerifyLiveCharacters(CharacterLoader loader, ViewerUI ui, string[] args)
    {
        Check(ui != null, "The character probe requires the wardrobe selection UI");
        var selection = Array.IndexOf(args, "-prismLiveCharacterIds");
        var roster = CharacterDatabase.Instance.ByCharacter.Keys.Where(CharacterDatabase.IsValidCharId)
            .OrderBy(id => int.Parse(id)).ToArray();
        var ids = selection < 0 ? roster : args[selection + 1].Split(',');
        Check(ids.Length > 0 && ids.All(roster.Contains) && roster.Contains("83") && roster.Contains("84"),
            "The character selection index is incomplete");
        var playable = PrismLiveCatalog.Rows.Where(row => row.IsSos || row.IsSolo).ToArray();
        var songs = new[] { PrismLiveCatalog.Sos, PrismLiveCatalog.Find("050_dareso") };
        var passed = 0;
        foreach (var id in ids)
        {
            using var test = new PrismCoroutineBatch(new[] { VerifyLiveCharacter(loader, ui, id, playable, songs) }, concurrency: 1);
            yield return test.Run();
            if (test.Error != null) Debug.LogError($"[LiveCharacterPlayer] FAIL {id} {test.Error.Message}");
            else passed++;
            loader.ClearScene();
            while (loader.IsSceneLoadPending) yield return null;
        }
        Check(passed == ids.Length, $"Live performers passed {passed}/{ids.Length}");
        Debug.Log($"[LiveCharacterPlayer] PASS all {passed} / roster {roster.Length} / {playable.Length} enabled Live rows");
    }

    IEnumerator VerifyLiveCharacter(CharacterLoader loader, ViewerUI ui, string id, PrismLiveCatalog.Row[] playable,
        PrismLiveCatalog.Row[] songs)
    {
        yield return SelectLivePerformer(loader, ui, id);
        Check(playable.All(loader.CanPlayLive), "The current performer cannot open all playable rows");
        var model = loader.CurrentModel;
        foreach (var song in songs)
        {
            loader.ToggleLivePreview(song);
            var until = Time.realtimeSinceStartupAsDouble + 30d;
            while (loader.IsLivePreview && !loader.SosTimelineReady && Time.realtimeSinceStartupAsDouble < until)
                yield return null;
            Check(loader.SosTimelineReady && loader.ActiveLiveKey == song.key && loader.CurrentCharacterId == id &&
                loader.CurrentModel == model && loader.ActiveOriginalStageCamera != null,
                (loader.SosVideoStatus ?? "Live did not start") + " (" + song.key + ")");
            var hand = model.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.RightHand);
            Check(hand != null, "The Live avatar did not bind to the performer's hand");
            Check(loader.SeekSosTimeline(0d, true), "Could not sample the initial pose");
            yield return WaitForTimelineFrame(loader, 0d);
            var position = hand.position;
            var frame = song.IsSos ? 270 : 1565;
            var time = frame / (double)PrismSosOpeningMotion.FrameRate;
            Check(loader.SeekSosTimeline(time, true), "Could not scrub the performer's vocal frame");
            yield return WaitForTimelineFrame(loader, time);
            Check(Vector3.Distance(position, hand.position) > .01f, "The body pose did not follow the playhead");
            var face = loader.CurrentFaceAnimator;
            var lip = LipAtTime(song.lip.Load(), time);
            CheckMouthWeight(face, "Mouth_A", lip.a);
            CheckMouthWeight(face, "Mouth_I", lip.i);
            CheckMouthWeight(face, "Mouth_U", lip.u);
            CheckMouthWeight(face, "Mouth_E", lip.e);
            CheckMouthWeight(face, "Mouth_O", lip.o);
            if (song.IsSos)
            {
                time = 5.2d;
                Check(loader.SeekSosTimeline(time, true), "Could not scrub the performer's eyelid frame");
                yield return WaitForTimelineFrame(loader, time);
                var eyelid = face.GetFloat("EyeLClose");
                Check(eyelid > .6f && eyelid < .9f && loader.SosCameraIndex == 1,
                    "SOS eyelids or actor camera did not follow the playhead");
                if (id == "18")
                {
                    var eyes = loader.CurrentHead.GetComponentsInChildren<PRISM.EyeController>(true);
                    Check(eyes.Length == 2, "SOS is missing authored eyes");
                    var materials = eyes.Select(eye => eye.GetComponent<Renderer>().sharedMaterial).ToArray();
                    const double eyeContact = 449d / PrismSosOpeningMotion.FrameRate;
                    Check(loader.SeekSosTimeline(eyeContact, true), "Could not scrub to the camera gaze");
                    yield return WaitForTimelineFrame(loader, eyeContact);
                    var lookedAtCamera = materials.Select(material => material.GetVector("_IrisUV")).ToArray();
                    Check(lookedAtCamera.All(uv => Mathf.Abs(uv.x) > .025f), "Both eyes should move at the close-up");

                    Check(loader.SeekSosTimeline(time, true), "Could not scrub backwards from the camera gaze");
                    yield return WaitForTimelineFrame(loader, time);
                    Check(materials.Zip(lookedAtCamera, (material, uv) => (material.GetVector("_IrisUV") - uv).magnitude)
                        .Any(delta => delta > .02f), "Scrubbing backwards retained the previous iris positions");

                    Check(loader.SeekSosTimeline(eyeContact, true), "Could not return to the camera gaze");
                    yield return WaitForTimelineFrame(loader, eyeContact);
                    Check(materials.Zip(lookedAtCamera, (material, uv) => (material.GetVector("_IrisUV") - uv).magnitude)
                        .All(delta => delta < .003f), "The same MV frame changed gaze after scrubbing");
                    Debug.Log("[SosGaze] PASS iris motion and forward/backward seek");
                }
            }
            Check(loader.SeekSosTimeline(time, false, resumeAfterSeek: true), "Could not resume the selected performer");
            until = Time.realtimeSinceStartupAsDouble + 10d;
            while (loader.IsLivePreview && (loader.SosTimelinePaused || loader.SosVideoSeconds < time + .15d) &&
                   Time.realtimeSinceStartupAsDouble < until) yield return null;
            Check(loader.IsLivePreview && !loader.SosTimelinePaused && loader.SosVideoSeconds >= time + .15d,
                "Live did not resume from the vocal frame");
            CheckLiveAudioPosition(loader);
            loader.ClearScene();
            while (loader.IsSceneLoadPending) yield return null;
        }
        Debug.Log($"[LiveCharacterPlayer] PASS {id} {CharacterDatabase.CharIdToName(id)}");
    }

    static IEnumerator SelectLivePerformer(CharacterLoader loader, ViewerUI ui, string id)
    {
        ui.QueueCharacterSelection(id);
        var until = Time.realtimeSinceStartupAsDouble + 40d;
        while ((ui.IsCharacterLoadPending || loader.IsSpringPhysicsRefreshPending) &&
               Time.realtimeSinceStartupAsDouble < until)
            yield return null;
        Check(!ui.IsCharacterLoadPending && loader.CurrentCharacterId == id && loader.CurrentModel != null &&
            loader.CurrentHead != null && loader.CurrentHair != null && loader.CurrentFacialController?.IsReady == true,
            "The wardrobe did not assemble a ready performer: " + id);
    }
}
