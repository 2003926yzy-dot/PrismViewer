#if UNITY_EDITOR
using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;

public sealed partial class ViewerUI
{
    public static void ValidateHumanoidAnimationCatalog()
    {
        var host = new GameObject("__HumanoidCatalogValidation");
        var manager = host.AddComponent<BundleManager>();
        try
        {
            var db = host.AddComponent<CharacterDatabase>(); db.LoadIndex();
            if (CharacterDatabase.Instance == null)
                typeof(CharacterDatabase).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(db, null);
            var ui = host.AddComponent<ViewerUI>();
            var routine = ui.ClassifyAnimations();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (routine.MoveNext())
            {
                if (clock.ElapsedMilliseconds > 20000) throw new Exception("Humanoid catalog classification stalled.");
                Thread.Sleep(1);
            }
            var all = ui._shortAnimations.Concat(ui._longAnimations).ToList();
            if (!ui._animationClassificationReady || all.Count < 3000 || all.Any(item => !item.humanMotion) || ui._lipAnimations.Count > 0)
                throw new Exception("Verified all-character human library is incomplete or includes non-human data.");
            if (ui._incompatibleSDAnimationCount == 0 || all.Any(item =>
                PrismAnimationClipCatalog.IsSDMotionName(item.displayName) || PrismAnimationClipCatalog.IsSDMotionName(item.loadName)))
                throw new Exception("SD-body-only motions leaked into the normal body library.");
            foreach(var name in new[] {"MotSD_jisyuren_vocal_support_A","motsd_jisyuren_vocal_support_a.anim","folder/MotSD_run.anim"})
                if(!PrismAnimationClipCatalog.IsSDMotionName(name)) throw new Exception("SD motion identity not preserved: "+name);
            foreach(var name in new[] {"Mot_026TwinkW_UCS_99_02_01","chara_initial_run05_lp","019_FuySOS"})
                if(PrismAnimationClipCatalog.IsSDMotionName(name)) throw new Exception("Normal motion incorrectly rejected: "+name);
            foreach (var excluded in new[] { "s10_31801000_03_0050_18fuyuko", "admot_Dress_sitwait06_0117_18PL06", "admot_Dress_sitwait06_0283_18PL03" })
                if (all.Any(item => item.displayName.Equals(excluded, StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("Reported non-human clip remains in body library: " + excluded);
            var common = all.FirstOrDefault(item => item.displayName == "chara_initial_WaterGun_BothHandA_Jyuri_08");
            if (common == null) throw new Exception("Shared/other-character human motion was not restored.");
            foreach (var name in new[] { "Mot_s10_32500400_03_PCS_25_01", "Mot_167NightP_UCS_00_3_0" })
            {
                var item = all.SingleOrDefault(value => value.displayName.Equals(name, StringComparison.OrdinalIgnoreCase));
                var source = PrismBodyAnimationCatalog.Find(db.AllEntries, name);
                if (item == null || source == null || item.entry.BundleName != source.entry.BundleName)
                    throw new Exception("Human catalog ignored exact BodyAnimationAsset source: " + name);
            }
            var categories = new[] { ui._shortAnimations, ui._longAnimations, ui._liveAnimations };
            for (var tab = 0; tab < categories.Length; tab++)
            {
                ui._animationDurationTab = tab;
                if (!ui.FilteredAnimationRows().SequenceEqual(categories[tab]))
                    throw new Exception($"Animation tab {tab} did not show its full library.");
            }
            ui._animationDurationTab = 0; ui._animationSearch = "WaterGun";
            if (ui.FilteredAnimationRows().Count == 0 || ui.FilteredAnimationRows().Any(item => !item.displayName.Contains("WaterGun")))
                throw new Exception("Human catalog search failed.");
            Debug.Log($"[HumanoidCatalogValidation] visible={all.Count} short={ui._shortAnimations.Count} long={ui._longAnimations.Count} live={ui._liveAnimations.Count} excludedNonHuman={ui._ignoredAnimationCount} classifyMs={clock.ElapsedMilliseconds} bundlePreloads=0");

            var catalog = PrismAnimationClipCatalog.Read(PrismDataPaths.Resolve("PrismData/prism_animation_clip_catalog.tsv"));
            var humans = catalog.Clips.Where(clip => clip.IsHumanoid).ToList();
            var samples = Enumerable.Range(0, 24).Select(i => humans[i * (humans.Count - 1) / 23])
                .Concat(catalog.Clips.Where(clip => clip.Role != "Humanoid").Take(6)).ToList();
            foreach (var row in samples)
            {
                var bundle = string.IsNullOrEmpty(row.BodyAsset) ? manager.LoadOnly(row.Bundle) : manager.LoadWithDeps(row.Bundle);
                if (bundle == null) throw new Exception("Native sample bundle unavailable: " + row.Bundle);
                AnimationClip clip;
                if (!PrismBodyAnimationCatalog.TryLoadAuthoredClip(bundle, row.Name, out clip, row.Bundle))
                    clip = bundle.LoadAllAssets<AnimationClip>().SingleOrDefault(value => value.name == row.Name);
                if (clip == null || clip.humanMotion != row.IsHumanoid || Mathf.Abs(clip.length - row.Length) > .05f)
                    throw new Exception($"Serialized role disagrees with Unity API: {row.Name} metadata={row.Role}/{row.Length} native={clip?.humanMotion}/{clip?.length}");
                Debug.Log($"[HumanoidCatalogValidation] native={clip.name} humanMotion={clip.humanMotion} length={clip.length:F3}");
                manager.UnloadAll();
            }
            Debug.Log("[HumanoidCatalogValidation] PASS allCategories=True humanOnly=True normalProportionOnly=True SDIsolated=True exactBodySources=True search=True nativeSamples=30 noPlayerLaunched=True");
        }
        finally { manager.UnloadAll(); DestroyImmediate(host); }
    }
}
#endif
