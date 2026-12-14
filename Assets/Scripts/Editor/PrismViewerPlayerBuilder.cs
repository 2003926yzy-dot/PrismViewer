using System;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class PrismViewerPlayerBuilder
{
    const string DefaultBuildRoot = @"C:\Users\Akuuus\PrismViewer_Build";
    internal const string ExeName = "PrismViewer.exe";
    internal const string BuildNotesName = "README_PRISM_VIEWER.txt";
    internal const string BuildNotesTitle = "PrismViewer standalone player";

    static string NewOutputDir(bool development) => Path.Combine(DefaultBuildRoot,
        (development ? "Windows_Dev_" : "Windows_") + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture));

    [MenuItem("Tools/Prism/Performance/Build Windows Viewer Player", false, 20)]
    public static void BuildWindowsPlayerMenu()
    {
        var output = NewOutputDir(development: false);
        var report = BuildWindowsPlayer(output, development: false);
        EditorUtility.DisplayDialog(
            "PrismViewer Player",
            report.summary.result == BuildResult.Succeeded
                ? $"Build OK:\n{Path.Combine(output, ExeName)}\n\nOpen this exe instead of Editor Play for better performance."
                : $"Build failed: {report.summary.result}\nSee Console / Editor.log",
            "OK");
    }

    [MenuItem("Tools/Prism/Performance/Build Windows Viewer Player (Development)", false, 21)]
    public static void BuildWindowsPlayerDevMenu()
    {
        var output = NewOutputDir(development: true);
        var report = BuildWindowsPlayer(output, development: true);
        EditorUtility.DisplayDialog(
            "PrismViewer Player (Dev)",
            report.summary.result == BuildResult.Succeeded
                ? $"Dev build OK:\n{Path.Combine(output, ExeName)}"
                : $"Build failed: {report.summary.result}",
            "OK");
    }

    public static void BuildWindowsPlayerBatch()
    {
        var outDir = NewOutputDir(development: false);
        var args = System.Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-prismOut" || args[i] == "-output")
                outDir = args[i + 1];
        }

        if (args.Contains("-prismValidateCostumeSets"))
        {
            try
            {
                ViewerUI.ValidateCostumeSetThumbnailIndex();
                ViewerUI.ValidateCostumeSetLoadPlans();
                PrismCharacterPartCatalogRegression.Validate();
                PrismGameResourceDiagnostics.ValidatePaths();
                PrismWardrobeMaterialRegression.Validate();
            }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateAnimations"))
        {
            try { ViewerUI.ValidateAnimationSources(); PrismLipAnimationRegression.Validate(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateOutfitLoading"))
        {
            try { PrismOutfitLoadingRegression.Validate(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateHumanoidCatalog"))
        {
            try { ViewerUI.ValidateHumanoidAnimationCatalog(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateHumanoidPose"))
        {
            try { PrismHumanoidPoseRegression.Validate(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateSkirtCollision"))
        {
            try { PrismSkirtCollisionRegression.Validate(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateLegIK"))
        {
            try { PrismLegIKRegression.Validate(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateFaceRendering"))
        {
            try { PrismFaceRebindRegression.Validate(); PrismProfileBlackRegression.Validate(); PrismCostumeFacePaintRegression.Validate(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateSecondaryBinding"))
        {
            try { PrismSecondaryBindingRegression.Validate(); PrismHairRigBindingRegression.Validate(); PrismGamePhysicsParameterRegression.Validate(); PrismGameSkirtConstraintRegression.Validate(); PrismGameCharacterProportionsRegression.Validate(); PrismGameRootStiffnessRegression.Validate(); PrismGameAngleRestorationRegression.Validate(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateAnimationClock"))
        {
            try { PrismAnimationClockRegression.Validate(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateEyeShader"))
        {
            try { PrismEyeShaderRegression.Run(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateNativeHairColor"))
        {
            try { PrismNativeLightingRegression.Run(); PrismSkinColorRegressionTests.Run(); PrismNativeHairColorRegression.Run(); PrismNativeHairColorRegression.VerifyFaceMeta(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateHoverTooltip"))
        {
            try { PrismHoverTooltipRegression.Validate(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if (args.Contains("-prismValidateSceneSelection"))
        {
            try { PrismSceneSelectionRegression.Validate(); }
            catch (System.Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        var editorColorSpace = PlayerSettings.colorSpace;
        int exitCode;
        try
        {
            if (args.Contains("-prismGameGamma"))
                PlayerSettings.colorSpace = ColorSpace.Gamma;
            Debug.Log("[PrismBuild] Color space: " + PlayerSettings.colorSpace);
            var report = BuildWindowsPlayer(outDir, development: false);
            exitCode = report.summary.result == BuildResult.Succeeded ? 0 : 1;
        }
        finally
        {
            if (PlayerSettings.colorSpace != editorColorSpace)
                PlayerSettings.colorSpace = editorColorSpace;
        }
        EditorApplication.Exit(exitCode);
    }

    public static BuildReport BuildWindowsPlayer(string outputDir, bool development)
    {
        foreach (var item in new[] { "PrismData/prism_stage_media.json", "PrismTools/StageMedia/StageMedia.exe",
            "PrismTools/ffmpeg/ffmpeg.exe", "PrismTools/vgmstream/vgmstream-cli.exe" })
        {
            var path = Path.Combine(Application.streamingAssetsPath, item);
            if (!File.Exists(path)) throw new FileNotFoundException("Missing required playback dependency: " + item, path);
        }
        CharacterLoader.ValidateMaterialCatalogCache();
        try { EnsureIndexCacheForBuild(); }
        catch (System.Exception ex) { Debug.LogWarning("[PrismBuild] Index cache prepare failed: " + ex.Message); }

        Directory.CreateDirectory(outputDir);
        var exePath = Path.Combine(outputDir, ExeName);

        var scenes = EditorBuildSettings.scenes
            .Where(s => s.enabled && !string.IsNullOrEmpty(s.path))
            .Select(s => s.path)
            .ToArray();
        if (scenes.Length == 0)
            scenes = new[] { "Assets/Scenes/SampleScene.unity" };

        var options = BuildOptions.CleanBuildCache;
        if (development)
            options |= BuildOptions.Development | BuildOptions.AllowDebugging;

        var player = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = exePath,
            target = BuildTarget.StandaloneWindows64,
            options = options,
        };

        Debug.Log($"[PrismBuild] Building Windows x64 → {exePath} scenes={string.Join(",", scenes)} dev={development} clean=True");
        var report = BuildPipeline.BuildPlayer(player);
        if(report.summary.result == BuildResult.Succeeded)
            CharacterLoader.VerifyAndStampPackagedMaterialCatalog(outputDir);
        Debug.Log($"[PrismBuild] result={report.summary.result} errors={report.summary.totalErrors} " +
                  $"warnings={report.summary.totalWarnings} sizeMB={report.summary.totalSize / (1024.0 * 1024.0):0.0} " +
                  $"time={report.summary.totalTime}");
        if (WriteBuildNotes(outputDir, report) && report.summary.result == BuildResult.Succeeded)
        {
            var workspace = Directory.GetParent(Application.dataPath).Parent.FullName;
            PrismViewerBuildRetention.Prune(outputDir, new[]
            {
                @"E:\PrismViewer_Build",
                Path.Combine(workspace, "PrismViewer_Build"),
                DefaultBuildRoot
            });
        }
        return report;
    }

    static void EnsureIndexCacheForBuild()
    {
        var go = new GameObject("__CharDB_BuildCache");
        try
        {
            var db = go.AddComponent<CharacterDatabase>();
            var src = Path.Combine(Application.streamingAssetsPath, "prism_asset_index.json");
            var cache = Path.Combine(Application.streamingAssetsPath, "prism_asset_index.cache");
            if (!File.Exists(cache) && File.Exists(src))
            {
                db.useIndexDiskCache = false;
                db.LoadIndex();
            }
            else if (File.Exists(src))
            {
                db.useIndexDiskCache = true;
                db.LoadIndex();
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
        }
    }

    static bool WriteBuildNotes(string outputDir, BuildReport report)
    {
        try
        {
            var note = Path.Combine(outputDir, BuildNotesName);
            File.WriteAllText(note,
                BuildNotesTitle + "\n" +
                "============================\n" +
                $"result: {report.summary.result}\n" +
                $"time: {report.summary.totalTime}\n\n" +
                "Performance tips:\n" +
                "- Run this EXE instead of Unity Editor Play for lower overhead.\n" +
                "- Game assets are read directly from the current user's AppData/LocalLow/BNE/imasscprism/D cache.\n" +
                "- Built-in game assets: C:/DMMGAMES/SONGforPRISM/imasscprism_Data/StreamingAssets/L.\n" +
                "- Original game files are read-only; no external-drive dump is required.\n" +
                "- Optional launch overrides: -prismBundleRoot <download folder> -prismGameRoot <game install folder>.\n" +
                "- First launch may build index cache if missing; later launches use binary cache.\n" +
                "- Native Magica activates in staggered batches; spring physics covers unsupported groups.\n" +
                "- Display settings include independent costume face-paint visibility (not head blush).\n" +
                "- StreamingAssets are next to the EXE under *_Data/StreamingAssets.\n");
            return true;
        }
        catch (IOException ex) { Debug.LogWarning("[PrismBuild] Could not write build notes: " + ex.Message); }
        catch (UnauthorizedAccessException ex) { Debug.LogWarning("[PrismBuild] Could not write build notes: " + ex.Message); }
        return false;
    }
}
