using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;

public sealed partial class PrismSceneVisibilityProbe
{
    IEnumerator VerifyHairRing(CharacterLoader loader, ViewerUI ui, string output)
    {
        Check(ui != null, "The hair-ring probe needs the ordinary wardrobe");
        yield return SelectLivePerformer(loader, ui, "21");
        var model = loader.CurrentModel;
        var head = model.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
        var controller = loader.CurrentHair.GetComponentsInChildren<PRISM.AngelRingController>(true)
            .Single(item => item.isActiveAndEnabled && item.baseObject != null && item.SphereRadius > 0f);
        var reference = controller.baseObject.transform;
        var follower = loader.CurrentHair.GetComponent<PrismHairRigFollower>();
        Check(head != null && follower != null && reference.name == "hair_boneGp" && !follower.LocalBones.Contains(reference),
            "The running fixture did not contain a static hair-group reference");
        Check(follower.TryGetLightingFrame(reference, out var initialFrame), "The hair-group reference was not bound to the head");
        var headLocalCenter = head.InverseTransformPoint(initialFrame.MultiplyPoint3x4(controller.Offset));
        var rawLocalCenter = head.InverseTransformPoint(reference.TransformPoint(controller.Offset));
        CaptureFrame();
        var bufferField = typeof(RecoveredPrismShaderGlobals).GetField("_angelRingBuffer", BindingFlags.Static | BindingFlags.NonPublic);
        var buffer = (GraphicsBuffer)bufferField.GetValue(null);
        var sample = new RecoveredPrismShaderGlobals.AngelRingData[1];

        const string runClip = "chara_initial_run02_lp";
        var player = AnimationPlayer.Instance;
        player.PlayAsync("IIF2BMBLPOABV5XG34UJ2N44CU", runClip, requireHumanoid: true);
        var until = Time.realtimeSinceStartupAsDouble + 15d;
        while ((player.CurrentClip?.name != runClip || !player.IsPreviewActive) && Time.realtimeSinceStartupAsDouble < until)
            yield return null;
        Check(player.CurrentClip?.name == runClip && player.IsPreviewActive, "The running animation did not start");

        var minY = head.position.y;
        var maxY = minY;
        var variation = 0f;
        var maxError = 0f;
        for (var frame = 0; frame < 32; frame++)
        {
            yield return null;
            CaptureFrame();
            buffer.GetData(sample, 0, 0, 1);
            Check(sample[0].Radius > 0f, "The renderer lost the hair-ring slot during animation");
            minY = Mathf.Min(minY, head.position.y);
            maxY = Mathf.Max(maxY, head.position.y);
            variation = Mathf.Max(variation, Vector3.Distance(rawLocalCenter,
                head.InverseTransformPoint(reference.TransformPoint(controller.Offset))));
            maxError = Mathf.Max(maxError, Vector3.Distance(headLocalCenter, head.InverseTransformPoint(sample[0].Center)));
            if (frame % 8 == 0) File.WriteAllBytes(Path.Combine(output, $"hair-run-{frame:00}.png"), readback.EncodeToPNG());
        }
        Check(maxY - minY > .025f && variation > .02f,
            $"The run did not reproduce head bounce against its unbound reference (head={maxY - minY:F4}m, raw={variation:F4}m)");
        Check(maxError < .001f, $"Hair highlight slipped relative to the head by {maxError:F5}m");
        player.Stop();
        Debug.Log($"[HairRingPlayer] PASS headVertical={maxY - minY:F4}m rawReferenceDrift={variation:F4}m ringCenterDrift={maxError:F5}m");
    }
}
