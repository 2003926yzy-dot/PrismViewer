using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class PrismLipAnimationRegression
{
    public static void Validate()
    {
        var go = new GameObject("__LipRegression");
        var bundles = go.AddComponent<BundleManager>();
        var body = new GameObject("__UnrelatedBodyPose");
        var torso = new GameObject("Spine").transform;
        torso.SetParent(body.transform, false); torso.localPosition = new Vector3(.1f, .9f, .02f);
        torso.localRotation = Quaternion.Euler(12f, 24f, 7f);
        var position = torso.localPosition; var rotation = torso.localRotation;
        var nonLip = new AnimationClip { name = "__GenericSpineOnly" };
        nonLip.SetCurve("Spine", typeof(Transform), "localPosition.x", AnimationCurve.Linear(0f, 0f, 1f, 1f));
        var silentLip = new AnimationClip { name = "__BoundButSilentLipA" };
        silentLip.SetCurve("LipA", typeof(Transform), "localPosition.x", AnimationCurve.Constant(0f, 1f, 0f));
        try
        {
            const string hash = "MFYWJ4AXFNHKITLBZSIVXCOYB4";
            var clip = bundles.LoadWithDeps(hash).LoadAllAssets<AnimationClip>()
                .Single(value => value.name == "s10_31801000_03_0050_18fuyuko");
            var paths = AnimationUtility.GetCurveBindings(clip).Select(binding => binding.path).Distinct().OrderBy(path => path).ToArray();
            Debug.Log($"[LipAnimationValidation] raw humanMotion={clip.humanMotion} legacy={clip.legacy} bindings={string.Join(";", AnimationUtility.GetCurveBindings(clip).Select(binding => binding.path + ":" + binding.propertyName))} isolatedDetected={PrismLipClipSampler.IsLipClip(clip)}");
            // Shipped bundles strip editor curve names; the actual runtime
            // graph must bind the serialized path hashes to the five nodes.
            if (clip.humanMotion || !PrismLipClipSampler.IsLipClip(clip))
                throw new Exception("Reported clip was not recognized as the exact five-channel lip track.");
            var peak = 0f;
            for (var frame = 0; frame <= 60; frame++)
            {
                var value = PrismLipClipSampler.Sample(clip, clip.length * frame / 60f);
                peak = Mathf.Max(peak, value.a + value.i + value.u + value.e + value.o);
                if (torso.localPosition != position || Quaternion.Angle(torso.localRotation, rotation) > .0001f)
                    throw new Exception("Lip sampling modified the unrelated body pose.");
                if (float.IsNaN(value.a + value.i + value.u + value.e + value.o))
                    throw new Exception("Invalid sampled lip values.");
            }
            if (peak < .05f) throw new Exception("Lip channels failed to sample their authored weights.");
            ViewerUI.ValidateLipAnimationCategorization(hash, clip);
            var bodyBundle = bundles.LoadWithDeps("23PFGBJVQID5H6UDMZTZB2JH2Y");
            if (!PrismBodyAnimationCatalog.TryLoadAuthoredClip(bodyBundle, "Mot_s10_32500400_03_PCS_25_01", out var bodyClip) ||
                bodyClip == null || PrismLipClipSampler.IsLipClip(bodyClip)) throw new Exception("Real body clip was misclassified as lip.");
            if (PrismLipClipSampler.IsLipClip(nonLip))
                throw new Exception("Unrelated generic Transform bindings were misclassified as lip.");
            if (!PrismLipClipSampler.IsLipClip(silentLip))
                throw new Exception("A valid all-zero lip binding was missed.");
            var silent = PrismLipClipSampler.Sample(silentLip, .5f);
            if (silent.a != 0f || silent.i != 0f || silent.u != 0f || silent.e != 0f || silent.o != 0f)
                throw new Exception("Unbound lip channels leaked their detection sentinel.");
            var resumed = PrismLipClipSampler.Sample(clip, clip.length * .35f);
            if (float.IsNaN(resumed.a + resumed.i + resumed.u + resumed.e + resumed.o))
                throw new Exception("Switching isolated graphs broke lip sampling.");
            Debug.Log($"[LipAnimationValidation] clip={clip.name} humanMotion=False paths={string.Join(",", paths)} frames=61 peak={peak:F3} bodyPoseUnchanged=True");
            Debug.Log("[LipAnimationValidation] PASS isolatedSampler=True separateLipCategory=True realBodyPreserved=True genericNegative=True silentLip=True graphSwitch=True noPlayerLaunched=True");
        }
        finally
        {
            PrismLipClipSampler.ClearForValidation(); bundles.UnloadAll();
            UnityEngine.Object.DestroyImmediate(nonLip);
            UnityEngine.Object.DestroyImmediate(silentLip);
            UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(body);
        }
    }
}
