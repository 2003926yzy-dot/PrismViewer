#if UNITY_EDITOR
using System;
using UnityEngine;

public sealed partial class ViewerUI
{
    public static void ValidateLipAnimationCategorization(string bundle, AnimationClip clip)
    {
        var go = new GameObject("__LipListValidation");
        try
        {
            var ui = go.AddComponent<ViewerUI>();
            var item = new ClassifiedAnimation { entry = new CharacterDatabase.BundleEntry { file = bundle },
                displayName = clip.name, loadName = clip.name, humanMotion = true };
            ui._shortAnimations.Add(item);
            PrismAnimationClipRoles.Record(bundle, clip.name, clip);
            ui.MoveVerifiedLipAnimations();
            if (ui._shortAnimations.Count != 0 || ui._lipAnimations.Count != 1 || ui._lipAnimations[0] != item)
                throw new Exception("Verified lip motion remained in the body list.");
        }
        finally { DestroyImmediate(go); }
    }
}
#endif
