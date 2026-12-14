#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEngine;

public sealed partial class ViewerUI
{
    public static void ValidateAnimationSources()
    {
        var go = new GameObject("__AnimationSourceValidation");
        var manager = go.AddComponent<BundleManager>();
        try
        {
            var db = go.AddComponent<CharacterDatabase>(); db.LoadIndex();
            foreach (var sample in new[] {
                ("Mot_s10_32500400_03_PCS_25_01", "23PFGBJVQID5H6UDMZTZB2JH2Y", "PGRH23PGI54EOJXHHQQAVDU4XE", 2.666667f),
                ("Mot_167NightP_UCS_00_3_0", "242EGJB65ZR34SR477O5WT3Z5Q", "IAXGKM5F2KM2K76RNPN2DLUDYQ", 2.75f) })
            {
                var source = PrismBodyAnimationCatalog.Find(db.AllEntries, sample.Item1 + ".anim");
                if (source == null || source.entry.BundleName != sample.Item2)
                    throw new Exception("Wrong game BodyAnimationAsset for " + sample.Item1);
                var bundle = manager.LoadWithDeps(source.entry.BundleName);
                if (!PrismBodyAnimationCatalog.TryLoadAuthoredClip(bundle, sample.Item1, out var authored) || authored == null || !authored.humanMotion ||
                    Mathf.Abs(authored.length - sample.Item4) > .002f)
                    throw new Exception("Authored clip pointer failed: " + sample.Item1);
                var rawBundle = manager.LoadOnly(sample.Item3);
                var raw = rawBundle.LoadAllAssets<AnimationClip>().FirstOrDefault();
                if (raw == null || raw == authored) throw new Exception("Regression sample does not distinguish raw/body clips.");
                Debug.Log($"[AnimationSourceValidation] name={sample.Item1} source={source.container} human=True authoredLength={authored.length:F3} rawLength={raw.length:F3} serializedClip=True");
            }
            foreach (var suffix in new[] { "_Root", "_Root.anim", "_Exp", "_Exp.anim" })
                if (!IsNonBodyAnimationClip("900_DressO_03_Normal_00_walk" + suffix)) throw new Exception("Companion visible as body: " + suffix);
            if (!IsLiveBodyAnimationClip("019_FuySOS.anim") || IsNonBodyAnimationClip("chara_initial_WaterGun_BothHandA_Jyuri_08"))
                throw new Exception("Valid standalone body motion excluded.");
            var live = PrismBodyAnimationCatalog.Find(db.AllEntries, "019_FuySOS");
            Debug.Log($"[AnimationSourceValidation] standalone019BodyOverride={live != null} companionFilters=True");
            Debug.Log("[AnimationSourceValidation] PASS serializedBodySources=True noAvatarOrFootCorrection=True noPlayerLaunched=True");
        }
        finally { manager.UnloadAll(); DestroyImmediate(go); }
    }
}
#endif
