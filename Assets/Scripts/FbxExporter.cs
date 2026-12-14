using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Formats.Fbx.Exporter;
#endif

public static partial class FbxExporter
{
    private const string PrefKeyUseDefault = "PrismViewer.Export.UseDefaultPath";
    private const string PrefKeyCustomFolder = "PrismViewer.Export.CustomFolder";
    private const string PrefKeyBakeFull = "PrismViewer.Export.BakeFullAnimation";
    private const string PrefKeyIncludeAnimation = "PrismViewer.Export.IncludeAnimation";
    private const string PrefKeyBakeFps = "PrismViewer.Export.BakeFps";
    private const string PrefKeyBakePhysics = "PrismViewer.Export.BakePhysics";
    private const float StaticSceneCoordinateLimit = 10000f;
    /// <summary>When BakeFullAnimation is false, only bake this many seconds.</summary>
    public const float QuickBakeSeconds = 20f;

    static bool _prefsLoaded;
    static bool _useDefaultPath = true;
    static string _customOutputFolder = "";
    static bool _exportBusy;
    static bool _includeAnimation;
    static bool _bakeFullAnimation = true;
    static int _bakeFps = 60;
    static bool _bakePhysics = true;

    /// <summary>Last export status for in-game Settings UI.</summary>
    public static string LastStatus { get; private set; } = "Idle";
    public static string LastOutputPath { get; private set; } = "";
    public static bool IsExportBusy => _exportBusy;

    /// <summary>0..1 overall export progress for UI bar.</summary>
    public static float Progress01 { get; private set; }
    /// <summary>Current step within phase (e.g. bake frame index).</summary>
    public static int ProgressCurrent { get; private set; }
    /// <summary>Total steps within phase (e.g. bake frame count).</summary>
    public static int ProgressTotal { get; private set; }
    /// <summary>Short phase label: 纹理 / 烘焙 / 写文件 …</summary>
    public static string ProgressPhase { get; private set; } = "";
    /// <summary>ETA seconds for current phase (0 if unknown).</summary>
    public static float ProgressEtaSeconds { get; private set; }

    public static void SetStatus(string status)
    {
        LastStatus = string.IsNullOrEmpty(status) ? "Idle" : status;
    }

    /// <summary>
    /// Report overall progress. phaseStart/phaseEnd are 0..1 weights of this phase in the whole job.
    /// </summary>
    public static void ReportProgress(
        string phase,
        float overall01,
        int current = 0,
        int total = 0,
        float etaSeconds = 0f)
    {
        ProgressPhase = phase ?? "";
        Progress01 = Mathf.Clamp01(overall01);
        ProgressCurrent = Mathf.Max(0, current);
        ProgressTotal = Mathf.Max(0, total);
        ProgressEtaSeconds = Mathf.Max(0f, etaSeconds);

        if (total > 0)
        {
            LastStatus = etaSeconds > 0.05f
                ? $"{phase} {current}/{total}  {Progress01 * 100f:0.0}%  ETA {etaSeconds:0.0}s"
                : $"{phase} {current}/{total}  {Progress01 * 100f:0.0}%";
        }
        else
        {
            LastStatus = $"{phase}  {Progress01 * 100f:0.0}%";
        }
    }

    public static void ClearProgress()
    {
        Progress01 = 0f;
        ProgressCurrent = 0;
        ProgressTotal = 0;
        ProgressPhase = "";
        ProgressEtaSeconds = 0f;
    }

    public static bool IncludeAnimation
    {
        get
        {
            EnsurePrefsLoaded();
            return _includeAnimation;
        }
        set
        {
            EnsurePrefsLoaded();
            if (_includeAnimation == value) return;
            _includeAnimation = value;
            PlayerPrefs.SetInt(PrefKeyIncludeAnimation, value ? 1 : 0);
            PlayerPrefs.Save();
        }
    }

    internal static bool ShouldExportAnimation(GameObject model) =>
        IncludeAnimation && AnimationPlayer.Instance?.HasBodyPreview(model) == true;

    /// <summary>
    /// true = bake the full active clip (may take several minutes for Live songs).
    /// false = bake only the first QuickBakeSeconds (fast preview).
    /// </summary>
    public static bool BakeFullAnimation
    {
        get
        {
            EnsurePrefsLoaded();
            return _bakeFullAnimation;
        }
        set
        {
            EnsurePrefsLoaded();
            if (_bakeFullAnimation == value)
                return;
            _bakeFullAnimation = value;
            PlayerPrefs.SetInt(PrefKeyBakeFull, value ? 1 : 0);
            PlayerPrefs.Save();
        }
    }

    /// <summary>
    /// Sample rate for runtime animation bake (clamped 10–60). Lower = smaller FBX.
    /// </summary>
    public static int BakeFps
    {
        get
        {
            EnsurePrefsLoaded();
            return _bakeFps;
        }
        set
        {
            EnsurePrefsLoaded();
            var next = Mathf.Clamp(value, 10, 60);
            if (_bakeFps == next)
                return;
            _bakeFps = next;
            PlayerPrefs.SetInt(PrefKeyBakeFps, next);
            PlayerPrefs.Save();
        }
    }

    /// <summary>
    /// When true, run the secondary-bone spring solver while sampling the FBX
    /// animation.  When false, export the authored animation pose only.
    /// </summary>
    public static bool BakePhysics
    {
        get
        {
            EnsurePrefsLoaded();
            return _bakePhysics;
        }
        set
        {
            EnsurePrefsLoaded();
            if (_bakePhysics == value)
                return;
            _bakePhysics = value;
            PlayerPrefs.SetInt(PrefKeyBakePhysics, value ? 1 : 0);
            PlayerPrefs.Save();
        }
    }

    /// <summary>Built-in default: Desktop\exported_fbx</summary>
    public static string BuiltinDefaultOutputFolder =>
        Path.Combine(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.DesktopDirectory),
            "exported_fbx");

    /// <summary>When true, always write under BuiltinDefaultOutputFolder.</summary>
    public static bool UseDefaultOutputPath
    {
        get
        {
            EnsurePrefsLoaded();
            return _useDefaultPath;
        }
        set
        {
            EnsurePrefsLoaded();
            if (_useDefaultPath == value)
                return;
            _useDefaultPath = value;
            PlayerPrefs.SetInt(PrefKeyUseDefault, value ? 1 : 0);
            PlayerPrefs.Save();
        }
    }

    /// <summary>Custom folder used when UseDefaultOutputPath is false.</summary>
    public static string CustomOutputFolder
    {
        get
        {
            EnsurePrefsLoaded();
            return _customOutputFolder;
        }
        set
        {
            EnsurePrefsLoaded();
            var next = value ?? "";
            if (_customOutputFolder == next)
                return;
            _customOutputFolder = next;
            PlayerPrefs.SetString(PrefKeyCustomFolder, next);
            PlayerPrefs.Save();
        }
    }

    /// <summary>Resolved export directory (default or custom).</summary>
    public static string OutputFolder
    {
        get
        {
            EnsurePrefsLoaded();
            if (_useDefaultPath || string.IsNullOrWhiteSpace(_customOutputFolder))
                return BuiltinDefaultOutputFolder;
            return _customOutputFolder.Trim().TrimEnd('\\', '/');
        }
    }

    static void EnsurePrefsLoaded()
    {
        if (_prefsLoaded)
            return;
        _prefsLoaded = true;
        _includeAnimation = PlayerPrefs.GetInt(PrefKeyIncludeAnimation, 1) != 0;
        // Default ON so existing users keep Desktop\exported_fbx unless they opt out.
        _useDefaultPath = PlayerPrefs.GetInt(PrefKeyUseDefault, 1) != 0;
        _customOutputFolder = PlayerPrefs.GetString(PrefKeyCustomFolder, "");
        // Default OFF so long Live clips do not freeze the player into "Not Responding"
        // for many minutes. Quick 20s bake + complete skeleton is enough for most users;
        // the Settings panel exposes the full-clip toggle for offline / editor use.
        // Migrate: previous builds stored 1 by default — force that to 0 on first
        // load so existing installations also stop freezing.
        const string FullBakeForcedOffKey = "PrismViewer.Export.BakeFullAnimation.ForcedOff";
        if (PlayerPrefs.GetInt(FullBakeForcedOffKey, 0) == 0)
        {
            PlayerPrefs.SetInt(PrefKeyBakeFull, 0);
            PlayerPrefs.SetInt(FullBakeForcedOffKey, 1);
            PlayerPrefs.Save();
        }
        _bakeFullAnimation = PlayerPrefs.GetInt(PrefKeyBakeFull, 0) != 0;
        _bakeFps = Mathf.Clamp(PlayerPrefs.GetInt(PrefKeyBakeFps, 60), 10, 60);
        _bakePhysics = PlayerPrefs.GetInt(PrefKeyBakePhysics, 1) != 0;
    }

    public static void ExportCurrentModel(GameObject model)
    {
        if (model == null)
        {
            LastStatus = "No model";
            Debug.LogWarning("[FbxExporter] No model to export");
            return;
        }

        // Never drain the frame-sliced routine on the main thread — that freezes
        // Windows into "Not Responding". Batch/editor tools that need sync export
        // use TryFbxExport below (Editor only).
#if UNITY_EDITOR
        var outputFolder = OutputFolder;
        try
        {
            if (!Directory.Exists(outputFolder))
                Directory.CreateDirectory(outputFolder);
        }
        catch (System.Exception ex)
        {
            LastStatus = "Cannot create output folder: " + ex.Message;
            Debug.LogWarning($"[FbxExporter] {LastStatus}");
            return;
        }

        var safeName = SanitizeFileName(model.name);
        var rawCharacterExport = IsRawCharacterExport(model);
        if (rawCharacterExport)
            safeName += "_raw";
        LogExportRootSummary(model);
        LastStatus = "Exporting textures...";
        ExportAllRawTextures(model, safeName);

        GameObject exportClone = null;
        var exported = false;
        try
        {
            exportClone = Object.Instantiate(model);
            exportClone.name = model.name;
            exported = TryFbxExport(exportClone, safeName, rawCharacterExport);
        }
        finally
        {
            if (exportClone != null)
                Object.DestroyImmediate(exportClone);
        }

        if (exported)
        {
            LastOutputPath = Path.Combine(OutputFolder, safeName + ".fbx");
            LastStatus = "FBX OK -> " + LastOutputPath;
            return;
        }

        if (IsStaticSceneName(safeName))
        {
            Debug.LogWarning($"[FbxExporter] Static scene export failed for '{safeName}'. Not falling back to unitypackage.");
            LastStatus = "Static scene FBX/OBJ failed";
            UnityEditor.EditorUtility.DisplayDialog("Export Failed",
                $"Static scene FBX/OBJ export failed:\n{safeName}\n\nCheck Editor.log for [FbxExporter] details.", "OK");
            return;
        }

        FallbackExport(model, safeName);
        LastOutputPath = OutputFolder;
        LastStatus = "Fallback package -> " + OutputFolder;
#else
        LastStatus = "Use ViewerUI Export (async). Sync ExportCurrentModel is disabled in Player.";
        Debug.LogError("[FbxExporter] ExportCurrentModel() called in Player — refused (would freeze). Use ExportCurrentModelRoutine via ViewerUI.");
#endif
    }

    /// <summary>
    /// Frame-sliced export for Viewer UI (Editor Play + Player).
    /// Always yield between heavy steps so OnGUI can paint the progress bar.
    /// </summary>
    public static IEnumerator ExportCurrentModelRoutine(GameObject model, bool exportAnimation = false)
        => ExportCurrentModelRoutine(model, OutputFolder, exportAnimation);

    internal static IEnumerator ExportCurrentModelRoutine(
        GameObject model, string outputFolder, bool exportAnimation = false, PrismMvExport mv = null)
    {
        if (_exportBusy)
        {
            LastStatus = "Export already running";
            yield break;
        }

        if (model == null)
        {
            LastStatus = "No model";
            Debug.LogWarning("[FbxExporter] No model to export");
            yield break;
        }

        _exportBusy = true;
        LastOutputPath = "";
        ClearProgress();
        ReportProgress("准备导出", 0.01f);
        yield return null;
        try
        {
            try
            {
                if (!Directory.Exists(outputFolder))
                    Directory.CreateDirectory(outputFolder);
            }
            catch (System.Exception ex)
            {
                LastStatus = "Cannot create output folder: " + ex.Message;
                Debug.LogWarning($"[FbxExporter] {LastStatus}");
                yield break;
            }

            var safeName = SanitizeFileName(mv == null ? model.name : "MV_" + mv.Key);
            var rawCharacterExport = IsRawCharacterExport(model);
            var characterExport = rawCharacterExport || model == CharacterLoader.Instance?.CurrentModel;
            var exportNeutralPose = characterExport && !exportAnimation;
            if (exportNeutralPose)
                safeName += "_TPose";
            else if (characterExport && AnimationPlayer.Instance?.HasBodyPreview(model) != true)
            {
                LastOutputPath = "";
                LastStatus = "导出失败：没有正在预览的身体动作";
                yield break;
            }
            LogExportRootSummary(model);
            yield return null;

            // This SDK FBX is only an intermediate: its face still uses a separate
            // armature. Keep it out of the user-facing folder so it cannot be
            // mistaken for the finished file while Blender is merging the rigs.
            var runtimeDirectory = rawCharacterExport
                ? Path.Combine(outputFolder, ".PrismBakeCache")
                : outputFolder;
            if (!Directory.Exists(runtimeDirectory))
                Directory.CreateDirectory(runtimeDirectory);
            if (rawCharacterExport)
            {
                try
                {
                    File.SetAttributes(runtimeDirectory,
                        File.GetAttributes(runtimeDirectory) | FileAttributes.Hidden);
                }
                catch { /* hiding the cache is cosmetic */ }
            }

            var runtimeName = rawCharacterExport ? safeName + "_raw" : safeName;
            var runtimeFbxPath = Path.Combine(runtimeDirectory, runtimeName + ".fbx");
            string mvManifest = null;
            string stagePath = null;
            string stageMaterialsPath = null;
#if UNITY_EDITOR || FBXSDK_RUNTIME
            if (mv != null)
            {
                const string stageName = "Stage";
                stagePath = Path.Combine(runtimeDirectory, stageName + ".fbx");
                var stageMaterials = new BlenderMaterialExport(stagePath + ".materials.json");
                stageMaterialsPath = stageMaterials.Path;
                var stageTextures = ExportAllRawTexturesRoutine(mv.Stage, stageName, outputFolder, stageMaterials);
                while (stageTextures.MoveNext()) yield return stageTextures.Current;
                bool stageOk = false;
                string stageStatus = "";
                var stageExport = RuntimeFbxSdkExporter.ExportRoutine(mv.Stage, stagePath,
                    Path.Combine(outputFolder, stageName + "_Textures"),
                    (success, summary) => { stageOk = success; stageStatus = summary; },
                    singleSkeleton: true, blenderMaterials: stageMaterials, prepareScene: mv.PrepareStage);
                while (stageExport.MoveNext()) yield return stageExport.Current;
                if (!stageOk) throw new System.InvalidOperationException("MV 舞台导出失败：" + stageStatus);
                mvManifest = Path.Combine(runtimeDirectory, "mv-scene.json");
            }
#endif
            var textureFolder = Path.Combine(outputFolder, safeName + "_Textures");
            var blenderMaterials = new BlenderMaterialExport(runtimeFbxPath + ".materials.json");
            var textureExport = ExportAllRawTexturesRoutine(model, safeName, outputFolder, blenderMaterials);
            while (textureExport.MoveNext())
                yield return textureExport.Current;

            // Runtime export uses a lightweight spring clone and advances one
            // physics sample per coroutine frame; it never starts Magica jobs.
            BakeSecondaryPhysics = true;
            ReportProgress(exportNeutralPose ? "准备原点 T-Pose" : "烘焙动画", 0.10f);
            yield return null;

            var ok = false;
            var runtimeSummary = "FBX export failed";

#if UNITY_EDITOR || FBXSDK_RUNTIME
            var bake = RuntimeFbxSdkExporter.ExportRoutine(
                model, runtimeFbxPath, textureFolder,
                (success, summary) =>
                {
                    ok = success;
                    runtimeSummary = summary;
                }, singleSkeleton: false, blenderMaterials: blenderMaterials, exportNeutralPose: exportNeutralPose,
                mv: exportAnimation ? mv : null);
            while (bake.MoveNext())
                yield return bake.Current;
#else
            LastStatus = "Runtime FBX SDK not enabled (FBXSDK_RUNTIME)";
            Debug.LogError("[FbxExporter] " + LastStatus);
            yield break;
#endif

            if (ok)
            {
                if (mv != null)
                {
                    var manifest = mv.WriteManifest(mvManifest, stagePath, stageMaterialsPath, outputFolder);
                    while (manifest.MoveNext()) yield return manifest.Current;
                }
                Debug.Log($"[FbxExporter] Intermediate FBX export OK: {runtimeFbxPath} ({runtimeSummary})");

                var finalFbxPath = rawCharacterExport
                    ? Path.Combine(outputFolder, safeName + ".fbx")
                    : Path.Combine(outputFolder, safeName + "_BlenderReady.fbx");
                var finalBlendPath = rawCharacterExport
                    ? Path.Combine(outputFolder, safeName + ".blend")
                    : Path.Combine(outputFolder, safeName + "_BlenderReady.blend");
                var conversionOk = false;
                var conversionSummary = "Blender conversion failed";
                var conversion = BlenderReadyConversionRoutine(
                    runtimeFbxPath, finalFbxPath, finalBlendPath, blenderMaterials.Path,
                    (success, summary) =>
                    {
                        conversionOk = success;
                        conversionSummary = summary;
                    }, mvManifest);
                while (conversion.MoveNext())
                    yield return conversion.Current;

                if (conversionOk)
                {
                    LastOutputPath = mv != null ? finalBlendPath : finalFbxPath;
                    ReportProgress("完成", 1f);
                    LastStatus = (mv != null ? "MV 场景已导出 -> " : exportNeutralPose ? "静态 T-Pose 已导出 -> " : "FBX 和 Blender 工程已完成 -> ") + finalBlendPath;
                    Debug.Log($"[FbxExporter] Final Blender-ready FBX: {finalFbxPath} ({conversionSummary})");
                }
                else
                {
                    if (mv != null) throw new System.InvalidOperationException("MV 场景导出失败：" + conversionSummary);
                    LastOutputPath = runtimeFbxPath;
                    ReportProgress("面部合并失败", 1f);
                    LastStatus = conversionSummary + "；中间文件 -> " + runtimeFbxPath;
                    Debug.LogWarning($"[FbxExporter] Blender-ready conversion failed: {conversionSummary}");
                }
            }
            else if (exportNeutralPose || mv != null)
            {
                LastOutputPath = "";
                LastStatus = (mv != null ? "MV 角色导出失败：" : "T-Pose 导出失败：") + runtimeSummary;
                Debug.LogWarning("[FbxExporter] " + LastStatus);
            }
            else
            {
                ReportProgress("FBX失败，写OBJ回退", 0.92f);
                yield return null;
                if (TryExportRuntimeObj(model, safeName, out var objPath))
                {
                    LastOutputPath = objPath;
                    ReportProgress("完成(OBJ)", 1f);
                    LastStatus = "FBX failed; OBJ fallback -> " + objPath;
                }
                else
                {
                    LastStatus = "Runtime FBX/OBJ export failed (see Player.log)";
                    Debug.LogWarning("[FbxExporter] Runtime FBX and OBJ export failed");
                }
            }
        }
        finally
        {
            _exportBusy = false;
        }
    }

    /// <summary>
    /// Blender's FBX importer does not bind an imported Action to the armature
    /// automatically. When Blender is installed locally, make the result
    /// one-open-and-play by importing the just-written FBX in background mode,
    /// assigning its sole action, merging the face rig, and writing the final
    /// user-facing FBX. This routine remains part of export progress so the UI
    /// cannot report success before the face is actually attached.
    /// </summary>
    static IEnumerator BlenderReadyConversionRoutine(
        string fbxPath,
        string correctedFbxPath,
        string blendPath,
        string materialPath,
        System.Action<bool, string> onComplete,
        string mvManifest = null)
    {
        if (!TryStartBlenderReadyConversion(
                fbxPath, correctedFbxPath, blendPath, materialPath, mvManifest,
                out var process, out var startError))
        {
            Debug.LogWarning("[FbxExporter] " + startError);
            onComplete?.Invoke(false, startError);
            yield break;
        }

        var exitCode = -1;
        try
        {
            var startedAt = Time.realtimeSinceStartup;
            while (!process.HasExited)
            {
                var elapsed = Mathf.Max(0f, Time.realtimeSinceStartup - startedAt);
                ReportProgress(mvManifest == null ? "生成 Blender 骨架和材质" : "合成 MV Blender 场景", 0.97f,
                    Mathf.FloorToInt(elapsed), 0);
                yield return null;
            }
            exitCode = process.ExitCode;
        }
        finally
        {
            process.Dispose();
        }

        var hasFbx = File.Exists(correctedFbxPath);
        var hasBlend = File.Exists(blendPath);
        var success = exitCode == 0 && hasFbx && hasBlend;
        var summary = success
            ? "Blender rig and materials ready"
            : $"Blender conversion exit={exitCode}, fbx={hasFbx}, blend={hasBlend}";
        onComplete?.Invoke(success, summary);
        Debug.Log($"[FbxExporter] Blender-ready conversion exit={exitCode}: {blendPath}");
    }

    static bool TryStartBlenderReadyConversion(
        string fbxPath,
        string correctedFbxPath,
        string blendPath,
        string materialPath,
        string mvManifest,
        out System.Diagnostics.Process process,
        out string error)
    {
        process = null;
        error = null;
        try
        {
            var streamingScript = Path.Combine(Application.streamingAssetsPath, "BlenderReadyImport.py");
            var materialScript = Path.Combine(Application.streamingAssetsPath, "PrismBlenderMaterials.py");
            if (!File.Exists(streamingScript) || !File.Exists(materialScript) || !File.Exists(materialPath))
            {
                error = $"Blender helper or material description missing: {streamingScript}, {materialScript}, {materialPath}";
                return false;
            }

            // Never allow an old successful file to make a failed conversion
            // look successful. The previous implementation only checked whether
            // correctedFbxPath existed, so Blender could fail and the UI would
            // silently return yesterday's broken FBX.
            if (File.Exists(correctedFbxPath))
                File.Delete(correctedFbxPath);
            if (File.Exists(blendPath))
                File.Delete(blendPath);

            var directory = Path.GetDirectoryName(fbxPath);
            var stem = Path.GetFileNameWithoutExtension(fbxPath);
            var scriptPath = Path.Combine(directory, stem + "_BlenderReady.py");
            File.Copy(streamingScript, scriptPath, true);
            File.Copy(materialScript, Path.Combine(directory, Path.GetFileName(materialScript)), true);
            if (mvManifest != null)
            {
                const string mvScript = "PrismBlenderMv.py";
                File.Copy(Path.Combine(Application.streamingAssetsPath, mvScript), Path.Combine(directory, mvScript), true);
            }

            var blender = FindBlenderExecutable();
            if (string.IsNullOrEmpty(blender))
            {
                error = "Blender executable not found; helper script: " + scriptPath;
                return false;
            }

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = blender,
                // Run the conversion with a clean Blender preference set. This
                // avoids user add-ons from the 4.x install changing the FBX
                // operators or failing during Blender 3.6 background startup.
                Arguments = "--factory-startup --background --python-exit-code 1 --python " + QuoteProcessArg(scriptPath) +
                            " -- --fbx " + QuoteProcessArg(fbxPath) +
                            " --blend " + QuoteProcessArg(blendPath) +
                            " --fbx-out " + QuoteProcessArg(correctedFbxPath) +
                            " --materials " + QuoteProcessArg(materialPath) +
                            " --action " + QuoteProcessArg("Default Take") +
                            (mvManifest == null ? "" : " --mv-scene " + QuoteProcessArg(mvManifest)),
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            };
            process = System.Diagnostics.Process.Start(psi);
            if (process == null)
            {
                error = "Could not start Blender conversion";
                return false;
            }

            Debug.Log($"[FbxExporter] Blender-ready conversion started: {blendPath}");
            return true;
        }
        catch (System.Exception ex)
        {
            if (process != null)
                process.Dispose();
            process = null;
            error = "Blender-ready conversion failed: " + ex.Message;
            return false;
        }
    }

    static string FindBlenderExecutable()
    {
        var candidates = new List<string>();
        var env = System.Environment.GetEnvironmentVariable("PRISM_BLENDER_EXE");
        if (!string.IsNullOrWhiteSpace(env))
            candidates.Add(env.Trim().Trim('"'));

        var desktop = System.Environment.GetFolderPath(System.Environment.SpecialFolder.DesktopDirectory);
        var programFiles = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = System.Environment.GetEnvironmentVariable("ProgramFiles(x86)");
        // Blender 3.6 LTS is the compatibility target for the generated
        // Blender-ready files. Prefer the installed 3.6 build before any 4.x
        // Blender/Goo Engine fallback so the export result is reproducible.
        // This is the 3.6.2 installation used on the development machine.
        candidates.Add(Path.Combine("E:\\creative", "blender 3.6", "blender.exe"));
        candidates.Add(Path.Combine(desktop, "goo-engine-stable", "goo-engine-stable", "blender.exe"));
        candidates.Add(Path.Combine(programFiles, "Blender Foundation", "Blender 3.6", "blender.exe"));
        if (!string.IsNullOrEmpty(programFilesX86))
            candidates.Add(Path.Combine(programFilesX86, "Blender Foundation", "Blender 3.6", "blender.exe"));
        candidates.Add(Path.Combine(desktop, "Goo-Engine 4.4", "Goo-Engine 4.4", "blender.exe"));
        candidates.Add(Path.Combine(programFiles, "Blender Foundation", "Blender", "blender.exe"));
        if (!string.IsNullOrEmpty(programFilesX86))
            candidates.Add(Path.Combine(programFilesX86, "Blender Foundation", "Blender", "blender.exe"));

        foreach (var candidate in candidates)
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
                return candidate;

        try
        {
            if (Directory.Exists(desktop))
            {
                var portable = Directory.GetFiles(desktop, "blender.exe", SearchOption.AllDirectories)
                    .FirstOrDefault(File.Exists);
                if (!string.IsNullOrEmpty(portable))
                    return portable;
            }
        }
        catch { /* inaccessible folders are not fatal to FBX export */ }
        return null;
    }

    static string QuoteProcessArg(string value)
    {
        return "\"" + (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>When true, dump all textures via EncodeToPNG (slow, can freeze UI).</summary>
    public static bool ExportTexturesWithModel = false;

    /// <summary>When true, simulate export-safe secondary motion during bake.</summary>
    public static bool BakeSecondaryPhysics = true;

    /// <summary>
    /// Player-safe mesh dump: bake SMR/MF to one multi-object OBJ + mtl.
    /// </summary>
    static bool TryExportRuntimeObj(GameObject model, string safeName, out string objPath)
    {
        objPath = Path.Combine(OutputFolder, safeName + "_runtime.obj");
        var mtlPath = Path.ChangeExtension(objPath, ".mtl");
        var texFolderName = safeName + "_Textures";
        var texFolder = Path.Combine(OutputFolder, texFolderName);

        try
        {
            var obj = new StringBuilder(1024 * 256);
            var mtl = new StringBuilder(64 * 1024);
            var matNames = new Dictionary<Material, string>();
            var vertexOffset = 1;
            var normalOffset = 1;
            var uvOffset = 1;
            var objectCount = 0;

            obj.AppendLine("# PrismViewer runtime export (player build)");
            obj.AppendLine("# True FBX requires Unity Editor; this is baked mesh OBJ.");
            obj.AppendLine("mtllib " + Path.GetFileName(mtlPath));
            mtl.AppendLine("# PrismViewer runtime MTL");

            // Skinned meshes →bake current pose
            foreach (var smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null || smr.sharedMesh == null || smr.sharedMesh.vertexCount == 0)
                    continue;
                if (!smr.enabled || !smr.gameObject.activeInHierarchy)
                    continue;

                var baked = new Mesh { name = smr.sharedMesh.name + "_baked" };
                smr.BakeMesh(baked, true);
                if (AppendRuntimeMeshToObj(obj, mtl, baked, smr.sharedMaterials, smr.gameObject.name,
                        smr.transform.localToWorldMatrix, texFolderName, matNames,
                        ref vertexOffset, ref normalOffset, ref uvOffset))
                    objectCount++;
                Object.Destroy(baked);
            }

            // Static mesh filters
            foreach (var mf in model.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount == 0)
                    continue;
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr != null && (!mr.enabled || !mr.gameObject.activeInHierarchy))
                    continue;
                var mats = mr != null ? mr.sharedMaterials : null;
                if (AppendRuntimeMeshToObj(obj, mtl, mf.sharedMesh, mats, mf.gameObject.name,
                        mf.transform.localToWorldMatrix, texFolderName, matNames,
                        ref vertexOffset, ref normalOffset, ref uvOffset))
                    objectCount++;
            }

            if (objectCount == 0)
            {
                Debug.LogWarning("[FbxExporter] Runtime export: zero mesh objects");
                return false;
            }

            File.WriteAllText(objPath, obj.ToString(), Encoding.UTF8);
            File.WriteAllText(mtlPath, mtl.ToString(), Encoding.UTF8);

            var readme = Path.Combine(OutputFolder, safeName + "_README.txt");
            File.WriteAllText(readme,
                "PrismViewer runtime export\r\n" +
                "OBJ: " + objPath + "\r\n" +
                "MTL: " + mtlPath + "\r\n" +
                "Textures: " + texFolder + "\r\n" +
                "Note: Player builds cannot use Unity FBX Exporter. Import OBJ into Blender.\r\n" +
                "Skinned meshes are baked in the current pose (no bones in OBJ).\r\n",
                Encoding.UTF8);

            Debug.Log($"[FbxExporter] Runtime OBJ objects={objectCount} path={objPath}");
            return true;
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[FbxExporter] Runtime OBJ failed: {ex.Message}");
            return false;
        }
    }

    static bool AppendRuntimeMeshToObj(
        StringBuilder obj,
        StringBuilder mtl,
        Mesh mesh,
        Material[] materials,
        string objectName,
        Matrix4x4 localToWorld,
        string textureFolderName,
        Dictionary<Material, string> matNames,
        ref int vertexOffset,
        ref int normalOffset,
        ref int uvOffset)
    {
        if (mesh == null || mesh.vertexCount == 0)
            return false;

        var vertices = mesh.vertices;
        if (vertices == null || vertices.Length == 0)
            return false;

        obj.AppendLine();
        obj.AppendLine("o " + SanitizeObjName(objectName));

        for (int i = 0; i < vertices.Length; i++)
        {
            var v = localToWorld.MultiplyPoint3x4(vertices[i]);
            obj.Append("v ").Append(F(v.x)).Append(' ').Append(F(v.y)).Append(' ').Append(F(v.z)).AppendLine();
        }

        var normals = mesh.normals;
        var hasNormals = normals != null && normals.Length == vertices.Length;
        if (hasNormals)
        {
            for (int i = 0; i < normals.Length; i++)
            {
                var n = localToWorld.MultiplyVector(normals[i]);
                if (n.sqrMagnitude > 1e-8f) n.Normalize();
                else n = Vector3.up;
                obj.Append("vn ").Append(F(n.x)).Append(' ').Append(F(n.y)).Append(' ').Append(F(n.z)).AppendLine();
            }
        }

        var uvs = mesh.uv;
        var hasUvs = uvs != null && uvs.Length == vertices.Length;
        if (hasUvs)
        {
            for (int i = 0; i < uvs.Length; i++)
            {
                var uv = uvs[i];
                obj.Append("vt ").Append(F(uv.x)).Append(' ').Append(F(uv.y)).AppendLine();
            }
        }

        var subMeshCount = Mathf.Max(1, mesh.subMeshCount);
        for (int sub = 0; sub < subMeshCount; sub++)
        {
            var mat = materials != null && sub < materials.Length ? materials[sub] : null;
            var matName = GetRuntimeObjMaterialName(mat, matNames, mtl, textureFolderName);
            obj.AppendLine("usemtl " + matName);

            int[] tris;
            try { tris = mesh.GetTriangles(sub); }
            catch { continue; }
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                obj.Append("f ");
                AppendObjFace(obj, tris[i + 2], vertexOffset, hasUvs, uvOffset, hasNormals, normalOffset);
                obj.Append(' ');
                AppendObjFace(obj, tris[i + 1], vertexOffset, hasUvs, uvOffset, hasNormals, normalOffset);
                obj.Append(' ');
                AppendObjFace(obj, tris[i], vertexOffset, hasUvs, uvOffset, hasNormals, normalOffset);
                obj.AppendLine();
            }
        }

        vertexOffset += vertices.Length;
        if (hasNormals) normalOffset += normals.Length;
        if (hasUvs) uvOffset += uvs.Length;
        return true;
    }

    static string GetRuntimeObjMaterialName(Material mat, Dictionary<Material, string> matNames, StringBuilder mtl, string textureFolderName)
    {
        if (mat == null)
            return "Default";

        if (matNames.TryGetValue(mat, out var existing))
            return existing;

        var name = SanitizeObjName(mat.name);
        if (string.IsNullOrEmpty(name))
            name = "Material_" + matNames.Count;
        if (matNames.ContainsValue(name))
            name += "_" + matNames.Count;

        matNames[mat] = name;
        var color = Color.white;
        if (mat.HasProperty("_BaseColor")) color = mat.GetColor("_BaseColor");
        else if (mat.HasProperty("_Color")) color = mat.GetColor("_Color");

        mtl.AppendLine();
        mtl.AppendLine("newmtl " + name);
        mtl.Append("Kd ").Append(F(Mathf.Clamp01(color.r))).Append(' ')
            .Append(F(Mathf.Clamp01(color.g))).Append(' ')
            .Append(F(Mathf.Clamp01(color.b))).AppendLine();
        mtl.Append("d ").Append(F(Mathf.Clamp01(color.a))).AppendLine();
        mtl.AppendLine("illum 2");

        var texture = FindRuntimeDiffuseTexture(mat);
        if (texture != null)
        {
            var matName = string.IsNullOrEmpty(mat.name) ? "unnamed" : mat.name;
            var texName = string.IsNullOrEmpty(texture.name) ? "texture" : texture.name;
            // Match ExportAllRawTextures naming: {mat}_{prop}_{tex}.png 鈥?try common props.
            var props = new[] { "_BaseMap", "_MainTex", "_BaseTex", "_IrisTex", "_ColorMap" };
            string fileName = null;
            foreach (var prop in props)
            {
                if (!mat.HasProperty(prop)) continue;
                if (mat.GetTexture(prop) != texture) continue;
                fileName = $"{matName}_{prop}_{texName}.png";
                break;
            }
            fileName ??= $"{matName}_tex_{texName}.png";
            foreach (var c in Path.GetInvalidFileNameChars())
                fileName = fileName.Replace(c, '_');
            mtl.AppendLine("map_Kd " + textureFolderName + "/" + fileName);
        }
        return name;
    }

    static Texture FindRuntimeDiffuseTexture(Material mat)
    {
        if (mat == null) return null;
        var props = new[] { "_BaseMap", "_MainTex", "_BaseTex", "_Albedo", "_IrisTex", "_ColorMap", "_ColorTex" };
        foreach (var prop in props)
        {
            if (!mat.HasProperty(prop)) continue;
            var tex = mat.GetTexture(prop);
            if (tex != null) return tex;
        }
        return mat.mainTexture;
    }

    static void LogExportRootSummary(GameObject model)
    {
        if (model == null) return;

        var renderers = model.GetComponentsInChildren<Renderer>(true);
        var meshFilters = model.GetComponentsInChildren<MeshFilter>(true);
        var smrs = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var uniqueMats = new HashSet<Material>();
        foreach (var renderer in renderers)
        {
            foreach (var mat in renderer.sharedMaterials)
                if (mat != null)
                    uniqueMats.Add(mat);
        }

        Debug.Log($"[FbxExporter] Export root '{model.name}': renderers={renderers.Length}, SMR={smrs.Length}, MF={meshFilters.Length}, materials={uniqueMats.Count}");
    }

    static bool IsRawCharacterExport(GameObject model)
    {
        foreach (var smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (smr.rootBone != null && smr.rootBone.name == "Hips")
                return true;
        return false;
    }

    internal static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var result = name;
        foreach (var c in invalid)
            result = result.Replace(c, '_');
        return result;
    }

    static bool IsStaticSceneName(string safeName)
    {
        return !string.IsNullOrEmpty(safeName) && safeName.StartsWith("Scene_", System.StringComparison.OrdinalIgnoreCase);
    }

    static void ExportAllRawTextures(GameObject model, string safeName)
    {
        // Sync wrapper for editor / fallback paths.
        var e = ExportAllRawTexturesRoutine(model, safeName);
        while (e.MoveNext()) { }
    }

    /// <summary>
    /// EncodeToPNG is expensive; yield so the progress bar can repaint.
    /// Progress window: ~4% → 9%.
    /// </summary>
    internal static IEnumerator ExportAllRawTexturesRoutine(
        GameObject model, string safeName, string outputDirectory = null, BlenderMaterialExport blenderMaterials = null)
    {
        if (model == null) yield break;

        var texFolder = Path.Combine(outputDirectory ?? OutputFolder, $"{safeName}_Textures");
        try
        {
            if (!Directory.Exists(texFolder))
                Directory.CreateDirectory(texFolder);
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[FbxExporter] Could not create texture folder: {ex.Message}");
            yield break;
        }

        ReportProgress("导出纹理", 0.04f);
        yield return null;

        int exported = 0;
        int scanned = 0;
        var renderers = model.GetComponentsInChildren<Renderer>(true);
        var exportedPaths = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        // Rough upper bound so the bar moves during the scan.
        var estimate = Mathf.Max(1, renderers.Length * 2);

        foreach (var renderer in renderers)
        {
            if (renderer == null) continue;
            foreach (var mat in renderer.sharedMaterials)
            {
                if (mat == null) continue;

                string[] texProps;
                try { texProps = mat.GetTexturePropertyNames(); }
                catch { continue; }

                foreach (var prop in texProps)
                {
                    var tex = mat.GetTexture(prop);
                    if (tex == null) continue;

                    var tex2d = tex as Texture2D;
                    if (tex2d == null) continue;

                    scanned++;
                    var matName = string.IsNullOrEmpty(mat.name) ? "unnamed" : mat.name;
                    var texName = string.IsNullOrEmpty(tex2d.name) ? "texture" : tex2d.name;

                    var fileName = $"{matName}_{prop}_{texName}.png";
                    foreach (var c in Path.GetInvalidFileNameChars())
                        fileName = fileName.Replace(c, '_');

                    var filePath = Path.Combine(texFolder, fileName);

                    if (!exportedPaths.Add(filePath)) continue;

                    try
                    {
                        WriteMaterialTexture(tex2d, filePath);
                        blenderMaterials?.RecordWrittenTexture(tex2d, filePath);
                        exported++;
                    }
                    catch (System.Exception e)
                    {
                        Debug.LogWarning($"[FbxExporter] Failed to save raw texture {texName}: {e.Message}");
                    }

                    // Yield every texture write — EncodeToPNG can stall the UI for seconds each.
                    var t = 0.04f + 0.05f * Mathf.Clamp01(scanned / (float)estimate);
                    ReportProgress($"导出纹理 {exported}", t, scanned, estimate);
                    yield return null;
                }
            }
        }

        ReportProgress($"导出纹理 {exported}", 0.09f);
        Debug.Log($"[FbxExporter] Exported {exported} raw textures to {texFolder}");
        yield return null;
    }

    internal static void WriteMaterialTexture(Texture2D source, string path)
    {
        var previousTarget = RenderTexture.active;
        var previousSrgbWrite = GL.sRGBWrite;
        var target = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32,
            source.isDataSRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
        Texture2D readable = null;
        try
        {
            // Re-encode color after GPU sampling. Linear data maps stay linear.
            GL.sRGBWrite = target.sRGB;
            Graphics.Blit(source, target);
            RenderTexture.active = target;
            readable = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true);
            readable.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
            File.WriteAllBytes(path, readable.EncodeToPNG());
        }
        finally
        {
            if (readable != null) Object.Destroy(readable);
            GL.sRGBWrite = previousSrgbWrite;
            RenderTexture.active = previousTarget;
            RenderTexture.ReleaseTemporary(target);
        }
    }

    internal static void WriteEyeSurfaceTexture(Material material, string filePath)
    {
        var pass = material.FindPass("ExportAlbedo");
        if (pass < 0)
            throw new System.InvalidOperationException("Eye material is missing its export pass: " + material.name);

        var width = 1;
        var height = 1;
        foreach (var property in new[] { "_BaseTex", "_IrisTex", "_HighLightTex", "_EmissionMap" })
        {
            var texture = material.GetTexture(property);
            if (texture == null) continue;
            width = Mathf.Max(width, texture.width);
            height = Mathf.Max(height, texture.height);
        }

        var previous = RenderTexture.active;
        var previousSrgbWrite = GL.sRGBWrite;
        var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        Texture2D readable = null;
        try
        {
            GL.sRGBWrite = target.sRGB;
            Graphics.Blit(null, target, material, pass);
            RenderTexture.active = target;
            readable = new Texture2D(width, height, TextureFormat.RGBA32, false);
            readable.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            File.WriteAllBytes(filePath, readable.EncodeToPNG());
        }
        finally
        {
            if (readable != null) Object.Destroy(readable);
            GL.sRGBWrite = previousSrgbWrite;
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
        }
    }

    static Texture2D MakeReadable(Texture2D source)
    {
        if (source == null) return null;

        if (source.isReadable && !IsCompressedFormat(source.format))
            return source;

        RenderTexture rt = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.Default, RenderTextureReadWrite.Linear);
        Graphics.Blit(source, rt);
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = rt;
        Texture2D readableTex = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
        readableTex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        readableTex.Apply();
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(rt);
        return readableTex;
    }

    /// <summary>
    /// Ensure the texture is in an EncodeToPNG-compatible format (RGBA32).
    /// Compressed formats (DXT/BCn/ASTC/ETC) cause EncodeToPNG to return null.
    /// </summary>
    static Texture2D EnsureRgba32ForEncoding(Texture2D tex)
    {
        if (tex == null) return null;
        if (!IsCompressedFormat(tex.format) && tex.isReadable)
            return tex;

        var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.Default, RenderTextureReadWrite.Linear);
        Graphics.Blit(tex, rt);
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        var rgba = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
        rgba.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        rgba.Apply();
        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(rt);
        return rgba;
    }

    static bool IsCompressedFormat(TextureFormat format)
    {
        return format == TextureFormat.DXT1  || format == TextureFormat.DXT1Crunched ||
               format == TextureFormat.DXT5  || format == TextureFormat.DXT5Crunched ||
               format == TextureFormat.BC4  || format == TextureFormat.BC5  ||
               format == TextureFormat.BC6H || format == TextureFormat.BC7  ||
               format == TextureFormat.ASTC_4x4       || format == TextureFormat.ASTC_5x5    ||
               format == TextureFormat.ASTC_6x6       || format == TextureFormat.ASTC_8x8    ||
               format == TextureFormat.ASTC_10x10      || format == TextureFormat.ASTC_12x12   ||
               format == TextureFormat.ETC_RGB4        || format == TextureFormat.ETC_RGB4Crunched ||
               format == TextureFormat.ETC2_RGB        || format == TextureFormat.ETC2_RGBA1   ||
               format == TextureFormat.ETC2_RGBA8      || format == TextureFormat.PVRTC_RGB2   ||
               format == TextureFormat.PVRTC_RGB4      || format == TextureFormat.PVRTC_RGBA2  ||
               format == TextureFormat.PVRTC_RGBA4;
    }

    // Shared by Editor FBX path and Player runtime OBJ path.
    static void AppendObjFace(StringBuilder obj, int index, int vertexOffset, bool hasUvs, int uvOffset, bool hasNormals, int normalOffset)
    {
        var v = index + vertexOffset;
        var vt = index + uvOffset;
        var vn = index + normalOffset;
        obj.Append(v);
        if (hasUvs || hasNormals)
        {
            obj.Append('/');
            if (hasUvs) obj.Append(vt);
            if (hasNormals)
                obj.Append('/').Append(vn);
        }
    }

    static string SanitizeObjName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "unnamed";
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' ? ch : '_');
        return sb.ToString();
    }

    static string F(float value)
    {
        return SanitizeFloat(value).ToString("0.######", CultureInfo.InvariantCulture);
    }

    static float SanitizeFloat(float value)
    {
        if (!IsFinite(value)) return 0f;
        return Mathf.Clamp(value, -StaticSceneCoordinateLimit, StaticSceneCoordinateLimit);
    }

    static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }

#if UNITY_EDITOR
    static bool TryFbxExport(GameObject model, string safeName, bool rawCharacterExport)
    {
        Debug.Log("[FbxExporter] TryFbxExport starting...");
        var fbxPath = Path.Combine(OutputFolder, safeName + ".fbx");
        if (File.Exists(fbxPath))
        {
            try { File.Delete(fbxPath); }
            catch (System.Exception ex) { Debug.LogWarning($"[FbxExporter] Could not delete stale FBX: {ex.Message}"); }
        }

        // ---- 1. Persist textures & materials so FBX exporter can embed/reference them ----
        var tempFolderName = $"_FbxTex_{safeName}_{System.Guid.NewGuid().ToString("N").Substring(0, 6)}";
        var tempFolder = $"Assets/{tempFolderName}";
        try
        {
            if (!AssetDatabase.IsValidFolder(tempFolder))
                AssetDatabase.CreateFolder("Assets", tempFolderName);
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[FbxExporter] Could not create temp folder: {ex.Message}");
            return false;
        }

        // ---- 璇婃柇锛氬鍑哄墠鎵撳嵃鎵€鏈夋覆鏌撳櫒鐘舵€?----
        var allSmrs = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        Debug.Log($"[FbxExporter] Found {allSmrs.Length} SkinnedMeshRenderers:");
        foreach (var smr in allSmrs)
        {
            var path = GetTransformPath(smr.transform, model.transform);
            var meshName = smr.sharedMesh ? smr.sharedMesh.name : "NULL";
            var vCount = smr.sharedMesh ? smr.sharedMesh.vertexCount : 0;
            var boneCount = smr.bones != null ? smr.bones.Length : 0;
            var nullBones = 0;
            if (smr.bones != null)
                foreach (var b in smr.bones) if (b == null) nullBones++;
            Debug.Log($"[FbxExporter]   SMR: {path} | mesh={meshName} verts={vCount} bones={boneCount}(null={nullBones}) rootBone={(smr.rootBone ? smr.rootBone.name : "NULL")}");
        }

        var allMfs = model.GetComponentsInChildren<MeshFilter>(true);
        Debug.Log($"[FbxExporter] Found {allMfs.Length} MeshFilters:");
        foreach (var mf in allMfs)
        {
            var path = GetTransformPath(mf.transform, model.transform);
            var meshName = mf.sharedMesh ? mf.sharedMesh.name : "NULL";
            var vCount = mf.sharedMesh ? mf.sharedMesh.vertexCount : 0;
            Debug.Log($"[FbxExporter]   MF: {path} | mesh={meshName} verts={vCount}");
        }

        var smrs = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var renderers = model.GetComponentsInChildren<Renderer>(true);

        // Backup original sharedMaterials so we can restore later
        var originalMaterials = new Dictionary<Renderer, Material[]>();
        foreach (var renderer in renderers)
            originalMaterials[renderer] = (Material[])renderer.sharedMaterials.Clone();

        var materialToSaved = new Dictionary<Material, Material>();
        var uniqueMats = new HashSet<Material>();
        foreach (var renderer in renderers)
            foreach (var mat in renderer.sharedMaterials)
                if (mat != null) uniqueMats.Add(mat);

        int texIndex = 0;
        var savedPngPaths = new List<string>();
        foreach (var mat in uniqueMats)
        {
            var newMat = new Material(mat);
            var matPath = $"{tempFolder}/Mat_{texIndex}_{safeName}.mat";
            AssetDatabase.CreateAsset(newMat, matPath);

            var props = mat.GetTexturePropertyNames();
            foreach (var prop in props)
            {
                var tex = mat.GetTexture(prop);
                if (tex is Texture2D t2d)
                {
                    var savedPath = SaveTexture(tempFolder, t2d, texIndex, safeName);
                    if (!string.IsNullOrEmpty(savedPath))
                    {
                        var importedTex = AssetDatabase.LoadAssetAtPath<Texture>(savedPath);
                        if (importedTex != null)
                        {
                            newMat.SetTexture(prop, importedTex);
                            EditorUtility.SetDirty(newMat);
                        }
                        savedPngPaths.Add(savedPath);
                    }
                }
            }
            materialToSaved[mat] = newMat;
            texIndex++;
        }
        AssetDatabase.SaveAssets();

        // Remap model materials to the saved persistent ones.
        foreach (var renderer in renderers)
        {
            var mats = renderer.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] != null && materialToSaved.TryGetValue(mats[i], out var saved))
                    mats[i] = saved;
            }
            renderer.sharedMaterials = mats;
        }

        // ---- 鎸佷箙鍖?Mesh锛氳繍琛屾椂 sharedMesh 鏉ヨ嚜 AssetBundle 鍐呭瓨瀵硅薄锛屽繀椤诲瓨涓?.asset 鍚﹀垯 prefab 搴忓垪鍖栧悗寮曠敤涓㈠け ----
        // SMR meshes
        var originalMeshes = new Dictionary<SkinnedMeshRenderer, Mesh>();
        int meshIdx = 0;
        foreach (var smr in smrs)
        {
            if (smr.sharedMesh == null)
            {
                Debug.LogWarning($"[FbxExporter] SMR '{smr.gameObject.name}' has NULL sharedMesh 鈥?will be skipped by FBX exporter");
                continue;
            }

            originalMeshes[smr] = smr.sharedMesh;

            var meshPath = $"{tempFolder}/Mesh_{meshIdx}_{safeName}.asset";
            SaveReadableMeshAsset(smr.sharedMesh, meshPath);
            smr.sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            meshIdx++;
        }

        // MeshFilter meshes锛堝ご鍙戠瓑閮ㄤ欢鍙兘浣跨敤 MeshFilter 鑰岄潪 SMR锛?        // 璺宠繃 MaterialHolder / Blush 绛夎緟鍔╃壒鏁堣妭鐐癸紝鍙繚鐣欑湡姝ｇ殑缃戞牸閮ㄤ欢
        var originalMfMeshes = new Dictionary<MeshFilter, Mesh>();
        var meshFilters = model.GetComponentsInChildren<MeshFilter>(true);
        foreach (var mf in meshFilters)
        {
            if (mf.sharedMesh == null) continue;

            var pathLower = GetTransformPath(mf.transform, model.transform).ToLower();
            if (pathLower.Contains("materialholder") || pathLower.Contains("blush"))
            {
                Debug.Log($"[FbxExporter] Skipping auxiliary MF: {mf.gameObject.name} at {pathLower}");
                mf.gameObject.SetActive(false);
                continue;
            }

            originalMfMeshes[mf] = mf.sharedMesh;

            var meshPath = $"{tempFolder}/MF_Mesh_{meshIdx}_{safeName}.asset";
            SaveReadableMeshAsset(mf.sharedMesh, meshPath);
            mf.sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            meshIdx++;
        }
        AssetDatabase.SaveAssets();
        Debug.Log($"[FbxExporter] Persisted {originalMeshes.Count} SMR meshes + {originalMfMeshes.Count} MF meshes as readable .asset files");

        var forceStaticSceneExport = IsStaticSceneName(safeName);
        if (forceStaticSceneExport)
            Debug.Log($"[FbxExporter] Force static scene export by name: {safeName}, SMR={smrs.Length}, MF={originalMfMeshes.Count}");

        if ((smrs.Length == 0 || forceStaticSceneExport) && originalMfMeshes.Count > 0)
        {
            var exportedStaticScene = TryExportStaticMeshScene(model, safeName, fbxPath, savedPngPaths, originalMaterials, originalMfMeshes);
            if (exportedStaticScene)
            {
                foreach (var kvp in originalMeshes)
                    if (kvp.Key != null) kvp.Key.sharedMesh = kvp.Value;
                if (UnityEditor.AssetDatabase.IsValidFolder(tempFolder))
                    UnityEditor.AssetDatabase.DeleteAsset(tempFolder);
                UnityEditor.AssetDatabase.Refresh();
                return true;
            }

            if (forceStaticSceneExport)
            {
                Debug.LogWarning($"[FbxExporter] Forced static scene export failed: {safeName}");
                foreach (var kvp in originalMeshes)
                    if (kvp.Key != null) kvp.Key.sharedMesh = kvp.Value;
                if (UnityEditor.AssetDatabase.IsValidFolder(tempFolder))
                    UnityEditor.AssetDatabase.DeleteAsset(tempFolder);
                UnityEditor.AssetDatabase.Refresh();
                return false;
            }
        }

        GameObject exportObject;
        if (rawCharacterExport)
        {
            // Runtime meshes/materials were copied byte-for-byte to persistent assets above.
            // Keep the complete runtime hierarchy. Hair-card decoration nodes may not occur in an
            // SMR.bones array but still depend on their original prefab parenting, so pruning or
            // reconnecting apparently unreferenced nodes changes their motion in the exported FBX.
            NormalizeHairExportNames(model);
            var attachedHairHelperRoots = AttachHairHelperChainsToAcce(model);
            RemoveUnreferencedExportEmpties(model, attachedHairHelperRoots);
            LogHairSkinningCoverage(model);
            exportObject = model;
            Debug.Log("[FbxExporter] RAW character export: weights, bindposes, scales and live hierarchy preserved; unreferenced empty helpers removed and hair names normalized on export clone");
        }
        else
        {
            PrepareUnifiedCharacterSkeleton(model);
            BakeAndNormalizeScales(model);
            RemoveMissingScripts(model);
            var tempPrefabPath = $"{tempFolder}/{safeName}.prefab";
            PrefabUtility.SaveAsPrefabAsset(model, tempPrefabPath);
            exportObject = AssetDatabase.LoadAssetAtPath<GameObject>(tempPrefabPath);
        }

        if (exportObject == null)
        {
            Debug.LogWarning("[FbxExporter] Failed to prepare export object");
            foreach (var kvp in originalMaterials)
                if (kvp.Key != null) kvp.Key.sharedMaterials = kvp.Value;
            AssetDatabase.DeleteAsset(tempFolder);
            return false;
        }

        AnimationClip bakedExportClip = null;
        if (rawCharacterExport)
            bakedExportClip = BakeCurrentPreviewAnimation(exportObject, tempFolder);

        // ---- 2. Build options: embed textures + binary format ----
        var exportOptions = new ExportModelOptions();
        exportOptions.ExportFormat = ExportFormat.Binary;
        exportOptions.EmbedTextures = true;
        exportOptions.ModelAnimIncludeOption = Include.ModelAndAnim;
        exportOptions.AnimateSkinnedMesh = bakedExportClip != null;

        // ---- 3. Export directly (no reflection) ----
        bool exported = false;
        try
        {
            string result = ModelExporter.ExportObject(fbxPath, exportObject, exportOptions);
            if (!string.IsNullOrEmpty(result) || File.Exists(fbxPath))
            {
                Debug.Log($"[FbxExporter] FBX exported (embed textures) to: {fbxPath}");
                exported = true;
            }
            else
            {
                Debug.LogWarning("[FbxExporter] ExportObject returned null, no FBX file created");
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[FbxExporter] FBX export with options failed: {e.Message}");
            // Retry without options
            try
            {
                string result2 = ModelExporter.ExportObject(fbxPath, exportObject);
                if (!string.IsNullOrEmpty(result2) || File.Exists(fbxPath))
                {
                    Debug.Log($"[FbxExporter] FBX exported (no options) to: {fbxPath}");
                    exported = true;
                }
                else
                {
                    Debug.LogWarning("[FbxExporter] ExportObject (no options) returned null, no FBX file created");
                }
            }
            catch (System.Exception e2)
            {
                Debug.LogWarning($"[FbxExporter] FBX export failed: {e2.Message}");
            }
        }

        // ---- 3. Copy textures to the same folder as the FBX so Blender can find them ----
        if (exported)
        {
            int copied = 0;
            foreach (var pngRelPath in savedPngPaths)
            {
                try
                {
                    var src = Path.GetFullPath(pngRelPath);
                    var dest = Path.Combine(OutputFolder, Path.GetFileName(pngRelPath));
                    if (File.Exists(src))
                    {
                        File.Copy(src, dest, true);
                        copied++;
                    }
                }
                catch (System.Exception e)
                {
                    Debug.LogWarning($"[FbxExporter] Failed to copy texture {pngRelPath}: {e.Message}");
                }
            }
            Debug.Log($"[FbxExporter] Copied {copied} textures to {OutputFolder}");
            UnityEditor.EditorUtility.DisplayDialog("Export Complete",
                $"FBX exported to:\n{fbxPath}\n\nCopied {copied} textures to the same folder.", "OK");
        }

        // Cleanup: restore runtime materials & meshes, then delete temp folder
        foreach (var kvp in originalMaterials)
            if (kvp.Key != null) kvp.Key.sharedMaterials = kvp.Value;
        foreach (var kvp in originalMeshes)
            if (kvp.Key != null) kvp.Key.sharedMesh = kvp.Value;
        foreach (var kvp in originalMfMeshes)
            if (kvp.Key != null) kvp.Key.sharedMesh = kvp.Value;

        if (UnityEditor.AssetDatabase.IsValidFolder(tempFolder))
            UnityEditor.AssetDatabase.DeleteAsset(tempFolder);
        UnityEditor.AssetDatabase.Refresh();
        return exported;
    }

    static AnimationClip BakeCurrentPreviewAnimation(GameObject exportRoot, string tempFolder)
    {
        var sourceClip = AnimationPlayer.Instance != null ? AnimationPlayer.Instance.CurrentClip : null;
        if (sourceClip == null || sourceClip.length <= 0f || exportRoot == null)
        {
            Debug.Log("[FbxExporter] No active animation selected; exporting model without animation");
            return null;
        }

        var animator = exportRoot.GetComponent<Animator>();
        if (animator == null || animator.avatar == null || !animator.avatar.isValid)
        {
            Debug.LogWarning($"[FbxExporter] Cannot bake '{sourceClip.name}': export clone has no valid Animator Avatar");
            return null;
        }

        var hips = animator.avatar.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        var animatedTransforms = new HashSet<Transform> { exportRoot.transform };
        foreach (var smr in exportRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null) continue;
            if (smr.rootBone != null) animatedTransforms.Add(smr.rootBone);
            if (smr.bones == null) continue;
            foreach (var bone in smr.bones)
                if (bone != null)
                    animatedTransforms.Add(bone);
        }
        if (animator.avatar.isHuman)
        {
            for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var bone = animator.GetBoneTransform((HumanBodyBones)i);
                if (bone != null) animatedTransforms.Add(bone);
            }
        }

        // Curves need every parent between an animated bone and the FBX root.
        foreach (var transform in animatedTransforms.ToArray())
        {
            for (var parent = transform.parent; parent != null; parent = parent.parent)
            {
                animatedTransforms.Add(parent);
                if (parent == exportRoot.transform) break;
            }
        }

        var rootRest = new Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)>();
        if (hips != null)
        {
            for (var transform = hips.parent; transform != null; transform = transform.parent)
            {
                rootRest[transform] = (transform.localPosition, transform.localRotation, transform.localScale);
                if (transform == exportRoot.transform) break;
            }
        }
        var hipsRestPosition = hips != null ? hips.localPosition : Vector3.zero;
        var hipsRestScale = hips != null ? hips.localScale : Vector3.one;
        Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> exportRestPose = null;

        void LockPreviewRoot()
        {
            foreach (var pair in rootRest)
            {
                if (pair.Key == null) continue;
                pair.Key.localPosition = pair.Value.position;
                pair.Key.localRotation = pair.Value.rotation;
                pair.Key.localScale = pair.Value.scale;
            }
            if (hips != null)
            {
                // Keep pelvis translation from the source humanoid clip.  Locking
                // Hips localPosition fights Unity FootIK and bakes visible foot
                // sliding into exported FBX animations.
                hips.localScale = hipsRestScale;
            }
        }

        var recorder = new GameObjectRecorder(exportRoot);
        foreach (var transform in animatedTransforms)
            if (transform != null)
                recorder.BindComponent(transform);

        var graph = PlayableGraph.Create("PrismFbxAnimationBake");
        var springPhysics = exportRoot.GetComponent<SimpleSpringBonePhysics>();
        GameFootPlantIK bakeFootPlant = null;
        var exportRootStartPosition = exportRoot.transform.localPosition;
        var exportRootStartRotation = exportRoot.transform.localRotation;
        var bakedGameRootAnimation = false;
        var bakedClip = new AnimationClip
        {
            name = SanitizeFileName(sourceClip.name),
            frameRate = Mathf.Clamp(sourceClip.frameRate, 1f, 30f),
            wrapMode = WrapMode.Loop
        };
        var fps = bakedClip.frameRate;
        var frameCount = Mathf.Max(1, Mathf.CeilToInt(sourceClip.length * fps));

        try
        {
            animator.enabled = true;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.Rebind();
            animator.Update(0f);
            rootRest.Clear();
            if (hips != null)
            {
                for (var transform = hips.parent; transform != null; transform = transform.parent)
                {
                    rootRest[transform] = (transform.localPosition, transform.localRotation, transform.localScale);
                    if (transform == exportRoot.transform) break;
                }
                hipsRestPosition = hips.localPosition;
                hipsRestScale = hips.localScale;
            }
            exportRestPose = CaptureLocalPose(animatedTransforms);

            var bakePhysics = BakePhysics;
            if (bakePhysics && springPhysics != null && springPhysics.SegmentCount == 0)
                springPhysics.Rebuild();
            if (bakePhysics)
                springPhysics?.PrepareForBake();
            else if (springPhysics != null)
                springPhysics.enabled = false;

            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var playable = AnimationClipPlayable.Create(graph, sourceClip);
            var hasHumanoidAvatar = sourceClip.humanMotion &&
                animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman;
            // Keep Unity's generic guessed FootIK off. Enable PlayableIK only
            // when PRISM's original HumanoidIKTarget data is actually present,
            // so FBX bake follows the game IK path instead of Unity inventing
            // foot targets and folding the legs.
            var useHumanoidIk = ConfigureGameHumanoidIKForBake(exportRoot, animator, sourceClip);
            var useFootPlantFallback = false;
            playable.SetApplyFootIK(false);
            playable.SetApplyPlayableIK(useHumanoidIk);
            var output = AnimationPlayableOutput.Create(graph, "BakedCharacter", animator);
            output.SetSourcePlayable(playable);
            graph.Play();

            playable.SetTime(0d);
            graph.Evaluate(0f);
            LockPreviewRoot();
            bakedGameRootAnimation |= TryApplyGameRootAnimationForBake(
                sourceClip,
                exportRoot.transform,
                0d,
                exportRootStartPosition,
                exportRootStartRotation);
            if (useFootPlantFallback && hasHumanoidAvatar)
            {
                bakeFootPlant = exportRoot.GetComponent<GameFootPlantIK>();
                if (bakeFootPlant == null)
                    bakeFootPlant = exportRoot.AddComponent<GameFootPlantIK>();
                bakeFootPlant.Configure(animator, true);

                // Re-evaluate frame zero after the foot-plant component has
                // captured the clip pose.  This bakes the post-IK pose instead
                // of the raw humanoid curves.
                playable.SetTime(0d);
                graph.Evaluate(0f);
                LockPreviewRoot();
                bakedGameRootAnimation |= TryApplyGameRootAnimationForBake(
                    sourceClip,
                    exportRoot.transform,
                    0d,
                    exportRootStartPosition,
                    exportRootStartRotation);
            }
            recorder.TakeSnapshot(0f);

            var previousTime = 0f;
            for (var frame = 1; frame <= frameCount; frame++)
            {
                var time = Mathf.Min(frame / fps, sourceClip.length);
                playable.SetTime(time);
                graph.Evaluate(0f);
                LockPreviewRoot();
                bakedGameRootAnimation |= TryApplyGameRootAnimationForBake(
                    sourceClip,
                    exportRoot.transform,
                    time,
                    exportRootStartPosition,
                    exportRootStartRotation);
                if (bakePhysics)
                    springPhysics?.SimulateStep(time - previousTime);
                recorder.TakeSnapshot(time - previousTime);
                previousTime = time;

                if (frame % 120 == 0 || frame == frameCount)
                    EditorUtility.DisplayProgressBar("Bake FBX Animation",
                        $"{sourceClip.name}: {frame}/{frameCount}", frame / (float)frameCount);
            }

            recorder.SaveToClip(bakedClip, fps);
            SanitizeBakedFbxClip(bakedClip, bakedGameRootAnimation);
            bakedClip.legacy = true;
            var bindings = AnimationUtility.GetCurveBindings(bakedClip);
            if (bindings == null || bindings.Length == 0)
            {
                Debug.LogWarning($"[FbxExporter] Animation bake produced no curves: {sourceClip.name}");
                Object.DestroyImmediate(bakedClip);
                return null;
            }

            var clipPath = $"{tempFolder}/Baked_{SanitizeFileName(sourceClip.name)}.anim";
            AssetDatabase.CreateAsset(bakedClip, clipPath);
            AssetDatabase.SaveAssets();
            bakedClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);

            var legacyAnimation = exportRoot.GetComponent<Animation>();
            if (legacyAnimation == null)
                legacyAnimation = exportRoot.AddComponent<Animation>();
            legacyAnimation.playAutomatically = false;
            legacyAnimation.AddClip(bakedClip, bakedClip.name);
            legacyAnimation.clip = bakedClip;

            Debug.Log($"[FbxExporter] Baked animation '{sourceClip.name}': length={sourceClip.length:F2}s, " +
                       $"fps={fps:F0}, frames={frameCount}, transforms={animatedTransforms.Count}, curves={bindings.Length}, " +
                       $"gameRootAnimation={bakedGameRootAnimation}, " +
                       $"footPlantIK={useHumanoidIk && bakeFootPlant != null && bakeFootPlant.IsConfigured}");
            return bakedClip;
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[FbxExporter] Animation bake failed for '{sourceClip.name}': {ex.Message}");
            if (bakedClip != null && !AssetDatabase.Contains(bakedClip))
                Object.DestroyImmediate(bakedClip);
            return null;
        }
        finally
        {
            if (bakeFootPlant != null)
                bakeFootPlant.DisablePlanting();
            if (graph.IsValid()) graph.Destroy();
            EditorUtility.ClearProgressBar();
            RestoreLocalPose(exportRestPose);
            LockPreviewRoot();
        }
    }

    static Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> CaptureLocalPose(IEnumerable<Transform> transforms)
    {
        var pose = new Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)>();
        if (transforms == null)
            return pose;

        foreach (var transform in transforms)
        {
            if (transform == null || pose.ContainsKey(transform))
                continue;
            pose[transform] = (transform.localPosition, transform.localRotation, transform.localScale);
        }

        return pose;
    }

    static void RestoreLocalPose(Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> pose)
    {
        if (pose == null)
            return;

        foreach (var pair in pose)
        {
            if (pair.Key == null)
                continue;
            pair.Key.localPosition = pair.Value.position;
            pair.Key.localRotation = pair.Value.rotation;
            pair.Key.localScale = pair.Value.scale;
        }
    }

    static bool ConfigureGameHumanoidIKForBake(GameObject exportRoot, Animator animator, AnimationClip sourceClip)
    {
        if (exportRoot == null || animator == null || sourceClip == null ||
            !sourceClip.humanMotion ||
            animator.avatar == null || !animator.avatar.isValid || !animator.avatar.isHuman)
            return false;

        var ikEvent = exportRoot.GetComponent<PRISM.HumanoidIKEvent>();
        if (ikEvent == null)
            ikEvent = exportRoot.AddComponent<PRISM.HumanoidIKEvent>();

        var active = ikEvent.ConfigureForBake(exportRoot, 0);
        Debug.Log($"[FbxExporter] Game HumanoidIK bake for '{sourceClip.name}': active={active}, " +
                  $"target={(ikEvent != null ? ikEvent.ActiveTargetPath : "<none>")}");
        return active;
    }

    static bool TryApplyGameRootAnimationForBake(
        AnimationClip sourceClip,
        Transform target,
        double time,
        Vector3 startPosition,
        Quaternion startRotation)
    {
        var player = AnimationPlayer.Instance;
        if (player == null || sourceClip == null || target == null)
            return false;

        return player.TryApplyGameRootAnimationTo(
            sourceClip,
            target,
            time,
            startPosition,
            startRotation,
            forceTranslation: true,
            forceRotation: true);
    }

    static void SanitizeBakedFbxClip(AnimationClip clip, bool keepRootTransformCurves)
    {
        if (clip == null)
            return;

        var bindings = AnimationUtility.GetCurveBindings(clip);
        var removed = 0;
        foreach (var binding in bindings)
        {
            var property = binding.propertyName ?? "";
            var remove =
                (!keepRootTransformCurves && string.IsNullOrEmpty(binding.path)) ||
                property.IndexOf("m_LocalScale", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                property.IndexOf("localScale", System.StringComparison.OrdinalIgnoreCase) >= 0;
            if (!remove)
                continue;

            AnimationUtility.SetEditorCurve(clip, binding, null);
            removed++;
        }

        clip.EnsureQuaternionContinuity();
        if (removed > 0)
            Debug.Log($"[FbxExporter] Sanitized baked FBX clip: removed root/scale curves={removed}, " +
                      $"keepRootTransformCurves={keepRootTransformCurves}");
    }

    static bool TryExportStaticMeshScene(
        GameObject model,
        string safeName,
        string fbxPath,
        List<string> savedPngPaths,
        Dictionary<Renderer, Material[]> originalMaterials,
        Dictionary<MeshFilter, Mesh> originalMfMeshes)
    {
        var cleanRoot = new GameObject(safeName + "_StaticExport");
        var exportedMeshes = 0;
        try
        {
            foreach (var mf in model.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null)
                    continue;

                var srcRenderer = mf.GetComponent<MeshRenderer>();
                if (srcRenderer == null)
                    continue;
                if (!IsStaticSceneExportRendererVisible(srcRenderer))
                    continue;

                var path = GetTransformPath(mf.transform, model.transform);
                var go = new GameObject(string.IsNullOrEmpty(path) ? mf.gameObject.name : path.Replace('/', '_'));
                go.transform.SetParent(cleanRoot.transform, false);

                var dstMf = go.AddComponent<MeshFilter>();
                originalMfMeshes.TryGetValue(mf, out var originalMesh);
                dstMf.sharedMesh = CreateWorldSpaceMesh(mf, originalMesh);
                if (dstMf.sharedMesh == null)
                {
                    dstMf.sharedMesh = originalMesh != null ? originalMesh : mf.sharedMesh;
                    if (dstMf.sharedMesh == null)
                    {
                        Object.DestroyImmediate(go);
                        continue;
                    }

                    go.transform.SetPositionAndRotation(mf.transform.position, mf.transform.rotation);
                    go.transform.localScale = mf.transform.lossyScale;
                    Debug.LogWarning($"[FbxExporter] Using original unreadable mesh for FBX exporter: {path} mesh={dstMf.sharedMesh.name} verts={dstMf.sharedMesh.vertexCount}");
                }
                else
                {
                    go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    go.transform.localScale = Vector3.one;
                }

                var dstRenderer = go.AddComponent<MeshRenderer>();
                dstRenderer.sharedMaterials = srcRenderer.sharedMaterials;
                dstRenderer.enabled = srcRenderer.enabled;
                dstRenderer.shadowCastingMode = srcRenderer.shadowCastingMode;
                dstRenderer.receiveShadows = srcRenderer.receiveShadows;
                exportedMeshes++;
            }

            if (exportedMeshes == 0)
            {
                Debug.LogWarning("[FbxExporter] Static scene clone has no MeshFilters to export");
                return false;
            }

            LogStaticExportRootSummary(cleanRoot);

            var exportOptions = new ExportModelOptions
            {
                ExportFormat = ExportFormat.Binary,
                EmbedTextures = true
            };

            var result = ModelExporter.ExportObject(fbxPath, cleanRoot, exportOptions);
            var exported = !string.IsNullOrEmpty(result) || File.Exists(fbxPath);
            if (!exported)
            {
                Debug.LogWarning("[FbxExporter] Static scene FBX export returned null, no FBX file created");
                return false;
            }

            var copied = CopySavedTexturesToOutput(savedPngPaths, safeName);
            var objPath = Path.Combine(OutputFolder, safeName + ".obj");
            var objExported = TryExportStaticSceneObj(cleanRoot, safeName, objPath, safeName + "_Textures");
            Debug.Log($"[FbxExporter] Static scene FBX exported: meshes={exportedMeshes}, copiedTextures={copied}, path={fbxPath}, obj={objPath}");
            UnityEditor.EditorUtility.DisplayDialog("Export Complete",
                $"Static scene exported to:\n{fbxPath}\n{objPath}\n\nCopied {copied} textures.", "OK");
            return true;
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[FbxExporter] Static scene FBX export failed: {ex.Message}");
            return false;
        }
        finally
        {
            foreach (var kvp in originalMaterials)
                if (kvp.Key != null) kvp.Key.sharedMaterials = kvp.Value;
            foreach (var kvp in originalMfMeshes)
                if (kvp.Key != null) kvp.Key.sharedMesh = kvp.Value;
            Object.DestroyImmediate(cleanRoot);
        }
    }

    static bool IsStaticSceneExportRendererVisible(Renderer renderer)
    {
        if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
            return false;

        if (!IsReasonableStaticSceneBounds(renderer.bounds))
        {
            Debug.LogWarning($"[FbxExporter] Skipping renderer with unreasonable bounds: {GetTransformPath(renderer.transform, null)} bounds={renderer.bounds}");
            return false;
        }

        return true;
    }

    static void LogStaticExportRootSummary(GameObject cleanRoot)
    {
        var filters = cleanRoot.GetComponentsInChildren<MeshFilter>(true);
        var objects = 0;
        var verts = 0;
        var tris = 0;
        var bounds = new Bounds();
        var hasBounds = false;

        foreach (var mf in filters)
        {
            var mesh = mf.sharedMesh;
            if (mesh == null || mesh.vertexCount == 0)
                continue;

            objects++;
            verts += mesh.vertexCount;
            try
            {
                for (int i = 0; i < mesh.subMeshCount; i++)
                    tris += mesh.GetTriangles(i).Length / 3;
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[FbxExporter] Could not count triangles for '{mesh.name}': {ex.Message}");
            }

            if (!hasBounds)
            {
                bounds = mesh.bounds;
                hasBounds = true;
            }
            else
            {
                bounds.Encapsulate(mesh.bounds);
            }
        }

        Debug.Log($"[FbxExporter] Static export clean root: objects={objects}, verts={verts}, tris={tris}, boundsCenter={bounds.center}, boundsSize={bounds.size}");
    }

    static int CopySavedTexturesToOutput(List<string> savedPngPaths, string safeName)
    {
        int copied = 0;
        var textureFolder = Path.Combine(OutputFolder, safeName + "_Textures");
        if (!Directory.Exists(textureFolder))
            Directory.CreateDirectory(textureFolder);

        foreach (var pngRelPath in savedPngPaths)
        {
            try
            {
                var src = Path.GetFullPath(pngRelPath);
                var dest = Path.Combine(textureFolder, Path.GetFileName(pngRelPath));
                if (File.Exists(src))
                {
                    File.Copy(src, dest, true);
                    copied++;
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[FbxExporter] Failed to copy texture {pngRelPath}: {e.Message}");
            }
        }
        return copied;
    }

    static bool TryExportStaticSceneObj(GameObject cleanRoot, string safeName, string objPath, string textureFolderName)
    {
        try
        {
            var mtlPath = Path.ChangeExtension(objPath, ".mtl");
            var obj = new StringBuilder(1024 * 1024);
            var mtl = new StringBuilder(64 * 1024);
            var matNames = new Dictionary<Material, string>();
            var vertexOffset = 1;
            var normalOffset = 1;
            var uvOffset = 1;
            var objectCount = 0;

            obj.AppendLine("# PrismViewer static scene OBJ");
            obj.AppendLine("mtllib " + Path.GetFileName(mtlPath));
            mtl.AppendLine("# PrismViewer static scene MTL");

            foreach (var mf in cleanRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = mf.sharedMesh;
                if (mesh == null || mesh.vertexCount == 0)
                    continue;

                var renderer = mf.GetComponent<MeshRenderer>();
                var materials = renderer != null ? renderer.sharedMaterials : null;
                var objectName = SanitizeObjName(mf.gameObject.name);
                obj.AppendLine();
                obj.AppendLine("o " + objectName);

                var vertices = mesh.vertices;
                for (int i = 0; i < vertices.Length; i++)
                {
                    var v = SanitizeVector3(vertices[i]);
                    obj.Append("v ").Append(F(v.x)).Append(' ').Append(F(v.y)).Append(' ').Append(F(v.z)).AppendLine();
                }

                var normals = mesh.normals;
                var hasNormals = normals != null && normals.Length == vertices.Length;
                if (hasNormals)
                {
                    for (int i = 0; i < normals.Length; i++)
                    {
                        var n = SanitizeVector3(normals[i]);
                        if (n.sqrMagnitude > 0.000001f) n.Normalize();
                        else n = Vector3.up;
                        obj.Append("vn ").Append(F(n.x)).Append(' ').Append(F(n.y)).Append(' ').Append(F(n.z)).AppendLine();
                    }
                }

                var uvs = mesh.uv;
                var hasUvs = uvs != null && uvs.Length == vertices.Length;
                if (hasUvs)
                {
                    for (int i = 0; i < uvs.Length; i++)
                    {
                        var uv = SanitizeVector2(uvs[i]);
                        obj.Append("vt ").Append(F(uv.x)).Append(' ').Append(F(uv.y)).AppendLine();
                    }
                }

                var subMeshCount = mesh.subMeshCount;
                for (int sub = 0; sub < subMeshCount; sub++)
                {
                    var mat = materials != null && sub < materials.Length ? materials[sub] : null;
                    var matName = GetObjMaterialName(mat, matNames, mtl, textureFolderName);
                    obj.AppendLine("usemtl " + matName);

                    var tris = mesh.GetTriangles(sub);
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        // Reverse winding for Blender's coordinate expectations.
                        obj.Append("f ");
                        AppendObjFace(obj, tris[i + 2], vertexOffset, hasUvs, uvOffset, hasNormals, normalOffset);
                        obj.Append(' ');
                        AppendObjFace(obj, tris[i + 1], vertexOffset, hasUvs, uvOffset, hasNormals, normalOffset);
                        obj.Append(' ');
                        AppendObjFace(obj, tris[i], vertexOffset, hasUvs, uvOffset, hasNormals, normalOffset);
                        obj.AppendLine();
                    }
                }

                vertexOffset += vertices.Length;
                if (hasNormals) normalOffset += normals.Length;
                if (hasUvs) uvOffset += uvs.Length;
                objectCount++;
            }

            File.WriteAllText(objPath, obj.ToString(), Encoding.UTF8);
            File.WriteAllText(mtlPath, mtl.ToString(), Encoding.UTF8);
            Debug.Log($"[FbxExporter] Static scene OBJ exported: objects={objectCount}, path={objPath}");
            return objectCount > 0;
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[FbxExporter] Static scene OBJ export failed: {ex.Message}");
            return false;
        }
    }

    static string GetObjMaterialName(Material mat, Dictionary<Material, string> matNames, StringBuilder mtl, string textureFolderName)
    {
        if (mat == null)
            return "Default";

        if (matNames.TryGetValue(mat, out var existing))
            return existing;

        var name = SanitizeObjName(mat.name);
        if (string.IsNullOrEmpty(name))
            name = "Material_" + matNames.Count;
        if (matNames.ContainsValue(name))
            name += "_" + matNames.Count;

        matNames[mat] = name;
        var color = Color.white;
        if (mat.HasProperty("_BaseColor")) color = mat.GetColor("_BaseColor");
        else if (mat.HasProperty("_Color")) color = mat.GetColor("_Color");

        color.r = Mathf.Clamp01(SanitizeFloat(color.r));
        color.g = Mathf.Clamp01(SanitizeFloat(color.g));
        color.b = Mathf.Clamp01(SanitizeFloat(color.b));
        color.a = Mathf.Clamp01(SanitizeFloat(color.a));

        mtl.AppendLine();
        mtl.AppendLine("newmtl " + name);
        mtl.Append("Kd ").Append(F(color.r)).Append(' ').Append(F(color.g)).Append(' ').Append(F(color.b)).AppendLine();
        mtl.Append("d ").Append(F(color.a)).AppendLine();
        mtl.AppendLine("illum 2");
        var texture = FindObjDiffuseTexture(mat);
        if (texture != null)
        {
            var assetPath = AssetDatabase.GetAssetPath(texture);
            if (!string.IsNullOrEmpty(assetPath))
            {
                var fileName = Path.GetFileName(assetPath);
                mtl.AppendLine("map_Kd " + textureFolderName + "/" + fileName);
            }
        }
        return name;
    }

    static Texture FindObjDiffuseTexture(Material mat)
    {
        if (mat == null) return null;

        var props = new[] { "_BaseMap", "_MainTex", "_BaseTex", "_Albedo", "_AlbedoTex", "_Diffuse", "_DiffuseTex", "_ColorMap", "_ColorTex" };
        foreach (var prop in props)
        {
            if (!mat.HasProperty(prop)) continue;
            var tex = mat.GetTexture(prop);
            if (tex != null) return tex;
        }
        return mat.HasProperty("_MainTex") ? mat.mainTexture : null;
    }

    static Mesh CreateWorldSpaceMesh(MeshFilter mf, Mesh sourceMesh)
    {
        if (mf == null)
            return null;

        try
        {
            var src = sourceMesh != null ? sourceMesh : mf.sharedMesh;
            if (src == null)
                return null;

            var dst = CreateReadableMeshCopy(src);
            if (dst == null)
            {
                Debug.LogWarning($"[FbxExporter] Could not read mesh data: {GetTransformPath(mf.transform, null)} mesh={src.name} vertexCount={src.vertexCount}");
                return null;
            }
            dst.name = src.name + "_World";

            var matrix = mf.transform.localToWorldMatrix;
            if (!IsFiniteMatrix(matrix))
            {
                Debug.LogWarning($"[FbxExporter] Skipping mesh with invalid transform matrix: {GetTransformPath(mf.transform, null)}");
                Object.DestroyImmediate(dst);
                return null;
            }

            var vertices = dst.vertices;
            if (vertices == null || vertices.Length == 0)
            {
                Debug.LogWarning($"[FbxExporter] Mesh has no readable vertices after copy: {GetTransformPath(mf.transform, null)} mesh={src.name} vertexCount={src.vertexCount}");
                Object.DestroyImmediate(dst);
                return null;
            }
            var rawWorldVertices = new Vector3[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
                rawWorldVertices[i] = matrix.MultiplyPoint3x4(vertices[i]);

            var renderer = mf.GetComponent<Renderer>();
            if (!TryGetFiniteBounds(rawWorldVertices, out var rawBounds) || !IsReasonableStaticSceneBounds(rawBounds))
            {
                if (renderer != null && IsReasonableStaticSceneBounds(renderer.bounds))
                {
                    Debug.LogWarning($"[FbxExporter] Rebuilding mesh from renderer bounds due bad baked vertices: {GetTransformPath(mf.transform, null)} rawBounds={rawBounds} rendererBounds={renderer.bounds}");
                    rawWorldVertices = FitVerticesToRendererBounds(vertices, src.bounds, renderer.bounds);
                }
                else
                {
                    Debug.LogWarning($"[FbxExporter] Skipping mesh with unreasonable baked bounds: {GetTransformPath(mf.transform, null)} rawBounds={rawBounds}");
                    Object.DestroyImmediate(dst);
                    return null;
                }
            }

            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = SanitizeVector3(rawWorldVertices[i]);
            dst.vertices = vertices;

            var normals = dst.normals;
            if (normals != null && normals.Length == vertices.Length)
            {
                for (int i = 0; i < normals.Length; i++)
                {
                    var normal = SanitizeVector3(matrix.MultiplyVector(normals[i]));
                    normals[i] = normal.sqrMagnitude > 0.000001f ? normal.normalized : Vector3.up;
                }
                dst.normals = normals;
            }
            else
            {
                dst.RecalculateNormals();
            }

            var tangents = dst.tangents;
            if (tangents != null && tangents.Length == vertices.Length)
            {
                for (int i = 0; i < tangents.Length; i++)
                {
                    var tangent = tangents[i];
                    var transformed = SanitizeVector3(matrix.MultiplyVector(new Vector3(tangent.x, tangent.y, tangent.z)));
                    if (transformed.sqrMagnitude > 0.000001f)
                        transformed.Normalize();
                    else
                        transformed = Vector3.right;
                    tangents[i] = new Vector4(transformed.x, transformed.y, transformed.z, IsFinite(tangent.w) ? tangent.w : 1f);
                }
                dst.tangents = tangents;
            }

            SanitizeMeshUvChannels(dst);
            SanitizeMeshColors(dst);
            SanitizeMeshBoneWeights(dst);
            dst.RecalculateBounds();
            if (!IsReasonableStaticSceneBounds(dst.bounds))
            {
                Debug.LogWarning($"[FbxExporter] Skipping mesh with unreasonable bounds after sanitizing: {GetTransformPath(mf.transform, null)} bounds={dst.bounds}");
                Object.DestroyImmediate(dst);
                return null;
            }
            return dst;
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[FbxExporter] Failed to create world-space mesh for '{mf.name}': {ex.Message}");
            return null;
        }
    }

    static Mesh CreateReadableMeshCopy(Mesh src)
    {
        if (src == null)
            return null;

        try
        {
            var direct = Object.Instantiate(src);
            if (direct.vertices != null && direct.vertices.Length == direct.vertexCount && direct.vertexCount > 0)
                return direct;
            Object.DestroyImmediate(direct);
        }
        catch
        {
            // Fall through to MeshData. Some AssetBundle scene meshes expose vertexCount but not vertices.
        }

        Mesh.MeshDataArray meshDataArray = default;
        try
        {
            meshDataArray = Mesh.AcquireReadOnlyMeshData(src);
            if (meshDataArray.Length == 0)
                return null;

            var meshData = meshDataArray[0];
            if (meshData.vertexCount <= 0)
                return null;

            var mesh = new Mesh();
            mesh.name = src.name + "_Readable";
            if (meshData.vertexCount > 65535)
                mesh.indexFormat = IndexFormat.UInt32;

            var vertices = new NativeArray<Vector3>(meshData.vertexCount, Allocator.Temp);
            try
            {
                meshData.GetVertices(vertices);
                mesh.SetVertices(vertices.ToArray());
            }
            finally
            {
                vertices.Dispose();
            }

            if (meshData.HasVertexAttribute(VertexAttribute.Normal))
            {
                var normals = new NativeArray<Vector3>(meshData.vertexCount, Allocator.Temp);
                try
                {
                    meshData.GetNormals(normals);
                    mesh.SetNormals(normals.ToArray());
                }
                finally
                {
                    normals.Dispose();
                }
            }

            if (meshData.HasVertexAttribute(VertexAttribute.Tangent))
            {
                var tangents = new NativeArray<Vector4>(meshData.vertexCount, Allocator.Temp);
                try
                {
                    meshData.GetTangents(tangents);
                    mesh.SetTangents(tangents.ToArray());
                }
                finally
                {
                    tangents.Dispose();
                }
            }

            for (int channel = 0; channel < 8; channel++)
            {
                if (!meshData.HasVertexAttribute((VertexAttribute)((int)VertexAttribute.TexCoord0 + channel)))
                    continue;

                var uvs = new NativeArray<Vector2>(meshData.vertexCount, Allocator.Temp);
                try
                {
                    meshData.GetUVs(channel, uvs);
                    mesh.SetUVs(channel, uvs.ToArray());
                }
                finally
                {
                    uvs.Dispose();
                }
            }

            if (meshData.HasVertexAttribute(VertexAttribute.Color))
            {
                var colors = new NativeArray<Color>(meshData.vertexCount, Allocator.Temp);
                try
                {
                    meshData.GetColors(colors);
                    mesh.SetColors(colors.ToArray());
                }
                finally
                {
                    colors.Dispose();
                }
            }

            mesh.subMeshCount = meshData.subMeshCount;
            var indexFormat = meshData.indexFormat;
            var indexCount = indexFormat == IndexFormat.UInt16
                ? meshData.GetIndexData<ushort>().Length
                : meshData.GetIndexData<int>().Length;
            for (int sub = 0; sub < meshData.subMeshCount; sub++)
            {
                var desc = meshData.GetSubMesh(sub);
                if (desc.indexCount <= 0 || desc.indexStart < 0 || desc.indexStart + desc.indexCount > indexCount)
                    continue;

                var indices = new int[desc.indexCount];
                if (indexFormat == IndexFormat.UInt16)
                {
                    var data = meshData.GetIndexData<ushort>();
                    for (int i = 0; i < indices.Length; i++)
                        indices[i] = data[desc.indexStart + i];
                }
                else
                {
                    var data = meshData.GetIndexData<int>();
                    for (int i = 0; i < indices.Length; i++)
                        indices[i] = data[desc.indexStart + i];
                }

                mesh.SetIndices(indices, desc.topology, sub, false);
            }

            mesh.RecalculateBounds();
            return mesh;
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[FbxExporter] MeshData copy failed for '{src.name}': {ex.Message}");
            return null;
        }
        finally
        {
            if (meshDataArray.Length > 0)
                meshDataArray.Dispose();
        }
    }

    static Vector3 SanitizeVector3(Vector3 value)
    {
        return new Vector3(SanitizeFloat(value.x), SanitizeFloat(value.y), SanitizeFloat(value.z));
    }

    static Vector2 SanitizeVector2(Vector2 value)
    {
        return new Vector2(SanitizeFloat(value.x), SanitizeFloat(value.y));
    }

    static Vector4 SanitizeVector4(Vector4 value)
    {
        return new Vector4(SanitizeFloat(value.x), SanitizeFloat(value.y), SanitizeFloat(value.z), SanitizeFloat(value.w));
    }

    static bool IsFiniteMatrix(Matrix4x4 matrix)
    {
        for (int i = 0; i < 16; i++)
            if (!IsFinite(matrix[i]))
                return false;
        return true;
    }

    static bool IsValidBounds(Bounds bounds)
    {
        return IsFinite(bounds.center.x) && IsFinite(bounds.center.y) && IsFinite(bounds.center.z) &&
               IsFinite(bounds.size.x) && IsFinite(bounds.size.y) && IsFinite(bounds.size.z) &&
               bounds.size.x <= StaticSceneCoordinateLimit * 2f &&
               bounds.size.y <= StaticSceneCoordinateLimit * 2f &&
               bounds.size.z <= StaticSceneCoordinateLimit * 2f;
    }

    static bool IsReasonableStaticSceneBounds(Bounds bounds)
    {
        const float limit = 2000f;
        return IsFinite(bounds.center.x) && IsFinite(bounds.center.y) && IsFinite(bounds.center.z) &&
               IsFinite(bounds.size.x) && IsFinite(bounds.size.y) && IsFinite(bounds.size.z) &&
               Mathf.Abs(bounds.center.x) <= limit && Mathf.Abs(bounds.center.y) <= limit && Mathf.Abs(bounds.center.z) <= limit &&
               bounds.size.x <= limit && bounds.size.y <= limit && bounds.size.z <= limit;
    }

    static bool TryGetFiniteBounds(Vector3[] vertices, out Bounds bounds)
    {
        bounds = new Bounds();
        if (vertices == null || vertices.Length == 0)
            return false;

        var initialized = false;
        foreach (var vertex in vertices)
        {
            if (!IsFinite(vertex.x) || !IsFinite(vertex.y) || !IsFinite(vertex.z))
                return false;

            if (!initialized)
            {
                bounds = new Bounds(vertex, Vector3.zero);
                initialized = true;
            }
            else
            {
                bounds.Encapsulate(vertex);
            }
        }

        return initialized;
    }

    static Vector3[] FitVerticesToRendererBounds(Vector3[] vertices, Bounds meshBounds, Bounds rendererBounds)
    {
        var fitted = new Vector3[vertices.Length];
        var meshSize = meshBounds.size;
        if (Mathf.Abs(meshSize.x) < 0.000001f) meshSize.x = 1f;
        if (Mathf.Abs(meshSize.y) < 0.000001f) meshSize.y = 1f;
        if (Mathf.Abs(meshSize.z) < 0.000001f) meshSize.z = 1f;

        for (int i = 0; i < vertices.Length; i++)
        {
            var local = vertices[i] - meshBounds.center;
            var normalized = new Vector3(local.x / meshSize.x, local.y / meshSize.y, local.z / meshSize.z);
            fitted[i] = rendererBounds.center + Vector3.Scale(normalized, rendererBounds.size);
        }
        return fitted;
    }

    static void SanitizeMeshUvChannels(Mesh mesh)
    {
        if (mesh == null) return;

        var uv2 = new List<Vector2>();
        for (int channel = 0; channel < 8; channel++)
        {
            uv2.Clear();
            mesh.GetUVs(channel, uv2);
            if (uv2.Count == 0) continue;

            for (int i = 0; i < uv2.Count; i++)
                uv2[i] = SanitizeVector2(uv2[i]);
            mesh.SetUVs(channel, uv2);
        }
    }

    static void SanitizeMeshColors(Mesh mesh)
    {
        if (mesh == null) return;

        var colors = mesh.colors;
        if (colors != null && colors.Length > 0)
        {
            for (int i = 0; i < colors.Length; i++)
            {
                var c = colors[i];
                colors[i] = new Color(
                    Mathf.Clamp01(SanitizeFloat(c.r)),
                    Mathf.Clamp01(SanitizeFloat(c.g)),
                    Mathf.Clamp01(SanitizeFloat(c.b)),
                    Mathf.Clamp01(SanitizeFloat(c.a)));
            }
            mesh.colors = colors;
        }

        var colors32 = mesh.colors32;
        if (colors32 != null && colors32.Length > 0)
            mesh.colors32 = colors32;
    }

    static void SanitizeMeshBoneWeights(Mesh mesh)
    {
        if (mesh == null) return;

        var weights = mesh.boneWeights;
        if (weights == null || weights.Length == 0)
            return;

        for (int i = 0; i < weights.Length; i++)
        {
            var bw = weights[i];
            bw.weight0 = Mathf.Clamp01(SanitizeFloat(bw.weight0));
            bw.weight1 = Mathf.Clamp01(SanitizeFloat(bw.weight1));
            bw.weight2 = Mathf.Clamp01(SanitizeFloat(bw.weight2));
            bw.weight3 = Mathf.Clamp01(SanitizeFloat(bw.weight3));
            weights[i] = bw;
        }
        mesh.boneWeights = weights;
    }

    static void FallbackExport(GameObject model, string safeName)
    {
        var tempFolder = $"Assets/_ExportTemp_{safeName}";
        if (!UnityEditor.AssetDatabase.IsValidFolder(tempFolder))
            UnityEditor.AssetDatabase.CreateFolder("Assets", $"_ExportTemp_{safeName}");

        RemoveMissingScripts(model);
        var tempPrefabPath = $"{tempFolder}/{safeName}.prefab";
        PrefabUtility.SaveAsPrefabAsset(model, tempPrefabPath);

        var smrs = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var renderers = model.GetComponentsInChildren<Renderer>(true);
        var meshFilters = model.GetComponentsInChildren<MeshFilter>(true);
        int meshCount = 0;
        int matCount = 0;
        int texCount = 0;

        // Collect all unique materials and their textures
        var uniqueMats = new HashSet<Material>();
        var materialToSaved = new Dictionary<Material, Material>();
        var savedTextures = new Dictionary<Texture, string>();

        foreach (var smr in smrs)
        {
            if (smr.sharedMesh != null)
            {
                var meshPath = $"{tempFolder}/Mesh_{meshCount}_{safeName}.asset";
                UnityEditor.AssetDatabase.CreateAsset(Object.Instantiate(smr.sharedMesh), meshPath);
                meshCount++;
            }
        }

        foreach (var mf in meshFilters)
        {
            if (mf.sharedMesh == null) continue;

            var meshPath = $"{tempFolder}/MF_Mesh_{meshCount}_{safeName}.asset";
            UnityEditor.AssetDatabase.CreateAsset(Object.Instantiate(mf.sharedMesh), meshPath);
            meshCount++;
        }

        foreach (var renderer in renderers)
        {
            foreach (var mat in renderer.sharedMaterials)
            {
                if (mat == null) continue;
                uniqueMats.Add(mat);
            }
        }

        foreach (var mat in uniqueMats)
        {
            var matPath = $"{tempFolder}/Mat_{matCount}_{safeName}_{matCount}.mat";
            var savedMat = new Material(mat);
            UnityEditor.AssetDatabase.CreateAsset(savedMat, matPath);
            materialToSaved[mat] = savedMat;
            matCount++;

            // Extract and save textures referenced by this material
            var texProps = mat.GetTexturePropertyNames();
            foreach (var prop in texProps)
            {
                var tex = mat.GetTexture(prop);
                if (tex == null) continue;

                if (!savedTextures.TryGetValue(tex, out var texAssetPath))
                {
                    texAssetPath = SaveTexture(tempFolder, tex, texCount, safeName);
                    if (!string.IsNullOrEmpty(texAssetPath))
                    {
                        savedTextures[tex] = texAssetPath;
                        texCount++;
                    }
                }

                if (!string.IsNullOrEmpty(texAssetPath))
                {
                    var savedTex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture>(texAssetPath);
                    if (savedTex != null)
                    {
                        savedMat.SetTexture(prop, savedTex);
                    }
                }
            }
        }

        // Remap renderer material references to saved assets
        foreach (var renderer in renderers)
        {
            var mats = renderer.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
            {
                var orig = mats[i];
                if (orig != null && materialToSaved.TryGetValue(orig, out var saved))
                    mats[i] = saved;
            }
            renderer.sharedMaterials = mats;
        }

        // Re-save prefab so it points at the saved material assets
        UnityEditor.PrefabUtility.SaveAsPrefabAsset(model, tempPrefabPath);

        var pkgPath = Path.Combine(OutputFolder, safeName + ".unitypackage");
        UnityEditor.AssetDatabase.ExportPackage(tempFolder, pkgPath,
            UnityEditor.ExportPackageOptions.Recurse | UnityEditor.ExportPackageOptions.IncludeDependencies);

        var finalPrefabPath = Path.Combine(OutputFolder, safeName + ".prefab");
        if (File.Exists(tempPrefabPath))
            File.Copy(tempPrefabPath, finalPrefabPath, true);

        UnityEditor.AssetDatabase.DeleteAsset(tempFolder);
        UnityEditor.AssetDatabase.Refresh();

        Debug.Log($"[FbxExporter] Prefab exported to: {finalPrefabPath}");
        Debug.Log($"[FbxExporter] UnityPackage exported to: {pkgPath}");
        Debug.Log($"[FbxExporter] Extracted {meshCount} meshes, {matCount} materials, {texCount} textures");

        UnityEditor.EditorUtility.DisplayDialog("Export Complete",
            $"Prefab / UnityPackage exported to:\n{OutputFolder}", "OK");
    }

    static string SaveTexture(string folder, Texture texture, int index, string safeName)
    {
        try
        {
            if (texture is Texture2D tex2d)
            {
                var readableTex = MakeReadable(tex2d);
                if (readableTex != null)
                {
                    var pngPath = $"{folder}/Tex_{index}_{safeName}_{texture.name}.png";
                    var bytes = readableTex.EncodeToPNG();
                    File.WriteAllBytes(pngPath, bytes);
                    UnityEditor.AssetDatabase.ImportAsset(pngPath, UnityEditor.ImportAssetOptions.ForceSynchronousImport);

                    // Return the actual asset path Unity recognizes
                    return pngPath;
                }
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[FbxExporter] Failed to save texture {texture.name}: {e.Message}");
        }
        return null;
    }

    /// <summary>
    /// 澶嶅埗 Mesh 骞剁‘淇?isReadable=true锛屼娇 FBX 瀵煎嚭鍣ㄨ兘璇诲彇椤剁偣/UV/棰滆壊鏁版嵁銆?
    /// <summary>
    /// 鍏嬮殕 Mesh 骞朵繚瀛樹负鍙 .asset銆?
    /// 鏂规锛歄bject.Instantiate 淇濈暀鍏ㄩ儴 GPU 鏁版嵁 →CreateAsset 搴忓垪鍖栧埌纾佺洏 →SerializedObject 寮哄埗 m_IsReadable=true銆?
    /// AssetDatabase.CreateAsset 浼氭妸椤剁偣/绱㈠紩缂撳啿鍐欏叆 .asset 鏂囦欢锛堝嵆浣垮師濮?mesh 涓嶅彲璇伙級锛?
    /// 浣?isReadable 鏍囧織浠庢簮 mesh 缁ф壙銆傜敤 SerializedObject 淇敼璇ユ爣蹇楀悗锛岄噸鏂板姞杞界殑 mesh 灏卞彲璇讳簡銆?
    /// </summary>
    static void SaveReadableMeshAsset(Mesh src, string assetPath)
    {
        var clone = Object.Instantiate(src);
        clone.name = src.name;
        AssetDatabase.CreateAsset(clone, assetPath);
        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);

        // 寮哄埗 m_IsReadable = true
        var loaded = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
        if (loaded != null)
        {
            var so = new SerializedObject(loaded);
            var prop = so.FindProperty("m_IsReadable");
            if (prop != null)
            {
                prop.boolValue = true;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(loaded);
                AssetDatabase.SaveAssets();
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            }
        }
    }

    // Remove missing scripts note (path helper below).
    static string GetTransformPath(Transform t, Transform root)
    {
        if (t == root) return t.gameObject.name;
        var parts = new System.Collections.Generic.List<string>();
        var cur = t;
        while (cur != null && cur != root)
        {
            parts.Insert(0, cur.gameObject.name);
            cur = cur.parent;
        }
        return string.Join("/", parts);
    }

    /// <summary>
    /// 鐑樼剻闈炲崟浣嶇缉鏀惧苟褰掍竴鍖栥€?
    /// AssetBundle 妯″瀷鐨勯楠肩粡甯稿甫鏈夐潪鍗曚綅 localScale锛堝 100x 鎴?0.01x锛夛紝
    /// 瀵煎嚭 FBX 鍚庡湪 Blender 涓楠兼樉绀哄法澶ц€岀綉鏍肩缉灏忋€?
    /// 鏂规锛氳嚜椤跺悜涓嬫妸姣忎釜 Transform 鐨?localScale 鐑樼剻鍒板瓙鑺傜偣鐨?
    /// localPosition 鍜?localScale 涓紝鐒跺悗灏嗚嚜韬?scale 璁句负 (1,1,1)锛?
    /// 鏈€鍚庣敤鏂扮殑楠ㄩ灞傜骇閲嶇畻 SMR bindpose锛屼繚璇佽挋鐨粨鏋滀笉鍙樸€?
    /// </summary>
    static void BakeAndNormalizeScales(GameObject root)
    {
        // 鑷《鍚戜笅鏀堕泦锛堢埗鑺傜偣鍦ㄥ墠锛?
        var transforms = new List<Transform>();
        CollectTransformsDepthFirst(root.transform, transforms);

        int normalized = 0;
        foreach (var t in transforms)
        {
            if (t == root.transform) continue;
            var s = t.localScale;
            if (Mathf.Abs(s.x - 1f) < 0.001f && Mathf.Abs(s.y - 1f) < 0.001f && Mathf.Abs(s.z - 1f) < 0.001f)
                continue;

            // 鎶婂綋鍓嶈妭鐐圭殑 scale 鐑樼剻鍒版墍鏈夌洿鎺ュ瓙鑺傜偣
            foreach (Transform child in t)
            {
                child.localPosition = Vector3.Scale(child.localPosition, s);
                child.localScale = Vector3.Scale(child.localScale, s);
            }

            t.localScale = Vector3.one;
            normalized++;
        }

        // 閲嶇畻鎵€鏈?SMR 鐨?bindpose
        var smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (var smr in smrs)
        {
            if (smr.sharedMesh == null) continue;
            var mesh = smr.sharedMesh;
            var bones = smr.bones;
            if (bones == null || bones.Length == 0) continue;

            var bindposes = new Matrix4x4[bones.Length];
            var smrWorld = smr.transform.localToWorldMatrix;
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] != null)
                    bindposes[i] = bones[i].worldToLocalMatrix * smrWorld;
                else
                    bindposes[i] = Matrix4x4.identity;
            }
            mesh.bindposes = bindposes;
        }

        Debug.Log($"[FbxExporter] Normalized {normalized} non-unit scales, recalculated bindposes for {smrs.Length} SMRs");
    }

    static void CollectTransformsDepthFirst(Transform t, List<Transform> list)
    {
        list.Add(t);
        foreach (Transform child in t)
            CollectTransformsDepthFirst(child, list);
    }

    static void PrepareUnifiedCharacterSkeleton(GameObject root)
    {
        var smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var referencedBones = new HashSet<Transform>();
        Transform hips = null;

        foreach (var smr in smrs)
        {
            if (smr.rootBone != null)
            {
                referencedBones.Add(smr.rootBone);
                if (hips == null && smr.rootBone.name == "Hips")
                    hips = smr.rootBone;
            }

            if (smr.bones == null) continue;
            foreach (var bone in smr.bones)
                if (bone != null)
                    referencedBones.Add(bone);
        }

        if (hips == null)
        {
            Debug.LogWarning("[FbxExporter] No canonical Hips root found; skipped character skeleton unification");
            return;
        }

        var head = FindDescendantByName(hips, "Head");
        var hairAnchor = head != null ? FindDescendantByName(head, "HAIR") : null;
        var duplicateHairRoots = new List<Transform>();

        // Capture unreferenced prefab-local HAIR trees before connecting their owning roots.
        foreach (var transform in root.GetComponentsInChildren<Transform>(true))
        {
            if (transform == null || IsDescendantOf(transform, hips)) continue;
            if (!IsHairBoneName(transform.name) || referencedBones.Contains(transform)) continue;
            if (HasReferencedDescendant(transform, referencedBones)) continue;
            if (transform.parent != null && IsHairBoneName(transform.parent.name) &&
                !referencedBones.Contains(transform.parent))
                continue;
            duplicateHairRoots.Add(transform);
        }

        var disconnectedRoots = new HashSet<Transform>();
        foreach (var bone in referencedBones)
        {
            if (bone == null || IsDescendantOf(bone, hips)) continue;

            var localRoot = bone;
            while (localRoot.parent != null && referencedBones.Contains(localRoot.parent) &&
                   !IsDescendantOf(localRoot.parent, hips))
                localRoot = localRoot.parent;
            disconnectedRoots.Add(localRoot);
        }

        var connected = 0;
        foreach (var localRoot in disconnectedRoots)
        {
            if (localRoot == null || IsDescendantOf(localRoot, hips)) continue;

            var owner = FindDirectChildOwner(localRoot, root.transform);
            var anchor = hips;
            if (owner != null && owner.name == "Head" && head != null)
                anchor = head;
            else if (owner != null && owner.name == "Hair" && hairAnchor != null)
                anchor = hairAnchor;
            else if (owner != null && owner.name.StartsWith("Accessory_", System.StringComparison.Ordinal) &&
                     OwnerReferencesHairBones(owner, smrs) && hairAnchor != null)
                anchor = hairAnchor;

            localRoot.SetParent(anchor, true);
            connected++;
            Debug.Log($"[FbxExporter] Connected local bone root '{localRoot.name}' to '{anchor.name}' (owner={owner?.name ?? "unknown"})");
        }

        var removedDuplicates = 0;
        foreach (var duplicateRoot in duplicateHairRoots)
        {
            if (duplicateRoot == null || referencedBones.Contains(duplicateRoot)) continue;
            Object.DestroyImmediate(duplicateRoot.gameObject);
            removedDuplicates++;
        }

        Debug.Log($"[FbxExporter] Unified character skeleton at Hips: connectedRoots={connected}, removedDuplicateHairTrees={removedDuplicates}, referencedBones={referencedBones.Count}");
    }

    static Transform FindDescendantByName(Transform root, string name)
    {
        if (root == null) return null;
        foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            if (transform.name == name)
                return transform;
        return null;
    }

    static bool IsDescendantOf(Transform transform, Transform ancestor)
    {
        var current = transform;
        while (current != null)
        {
            if (current == ancestor) return true;
            current = current.parent;
        }
        return false;
    }

    static bool HasReferencedDescendant(Transform root, HashSet<Transform> referencedBones)
    {
        foreach (var descendant in root.GetComponentsInChildren<Transform>(true))
            if (referencedBones.Contains(descendant))
                return true;
        return false;
    }

    static bool IsHairBoneName(string name)
    {
        return name == "HAIR" || (!string.IsNullOrEmpty(name) && name.StartsWith("HAIR_", System.StringComparison.Ordinal));
    }

    static Transform FindDirectChildOwner(Transform transform, Transform exportRoot)
    {
        var current = transform;
        while (current != null && current.parent != null && current.parent != exportRoot)
            current = current.parent;
        return current != null && current.parent == exportRoot ? current : null;
    }

    static bool OwnerReferencesHairBones(Transform owner, SkinnedMeshRenderer[] smrs)
    {
        foreach (var smr in smrs)
        {
            if (smr == null || !IsDescendantOf(smr.transform, owner) || smr.bones == null) continue;
            foreach (var bone in smr.bones)
                if (bone != null && IsHairBoneName(bone.name))
                    return true;
        }
        return false;
    }

    /// <summary>
    /// Remove Unity-only empty helper objects from the throw-away export clone without changing
    /// the parent of any surviving object. A node survives when it is a skin bone, a visible
    /// renderer/mesh node, or an ancestor needed to preserve one of those original hierarchies.
    /// </summary>
    static void RemoveUnreferencedExportEmpties(GameObject root, HashSet<Transform> preservedHelperRoots = null)
    {
        if (root == null) return;

        var keep = new HashSet<Transform> { root.transform };
        var referencedBones = new HashSet<Transform>();
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null) continue;
            if (smr.bones != null)
            {
                foreach (var bone in smr.bones)
                {
                    if (bone == null) continue;
                    referencedBones.Add(bone);
                    MarkAncestorChain(bone, root.transform, keep);
                }
            }
            if (smr.rootBone != null)
            {
                referencedBones.Add(smr.rootBone);
                MarkAncestorChain(smr.rootBone, root.transform, keep);
            }
        }

        // Renderer covers SkinnedMeshRenderer, MeshRenderer, particles, trails and lines.
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            if (renderer != null)
                MarkAncestorChain(renderer.transform, root.transform, keep);
        foreach (var meshFilter in root.GetComponentsInChildren<MeshFilter>(true))
            if (meshFilter != null && meshFilter.sharedMesh != null)
                MarkAncestorChain(meshFilter.transform, root.transform, keep);

        if (preservedHelperRoots != null)
        {
            foreach (var helperRoot in preservedHelperRoots)
            {
                if (helperRoot == null) continue;
                foreach (var descendant in helperRoot.GetComponentsInChildren<Transform>(true))
                    keep.Add(descendant);
                MarkAncestorChain(helperRoot, root.transform, keep);
            }
        }

        // Preserve terminal children of live bones so Blender can display useful bone lengths.
        foreach (var bone in referencedBones)
        {
            if (bone == null) continue;
            foreach (Transform child in bone)
            {
                var lower = child.name.ToLowerInvariant();
                if (lower.EndsWith("end") || lower.Contains("_end"))
                {
                    keep.Add(child);
                    MarkAncestorChain(child, root.transform, keep);
                }
            }
        }

        var all = root.GetComponentsInChildren<Transform>(true);
        var removed = 0;
        for (var i = all.Length - 1; i >= 0; i--)
        {
            var transform = all[i];
            if (transform == null || transform == root.transform || keep.Contains(transform))
                continue;
            Object.DestroyImmediate(transform.gameObject);
            removed++;
        }

        Debug.Log($"[FbxExporter] Removed {removed} unreferenced empty/helper nodes; kept {keep.Count} skin/render hierarchy nodes");
    }

    /// <summary>
    /// Unity permits several prefab-local Transforms to share the same HAIR_* name. The FBX
    /// importer then invents suffixes independently for every node, which can produce a physical
    /// chain such as A0_2 -> A1_1 -> A2_1. Normalize names on the throw-away export clone by using
    /// SMR.bones identity as the authority: real deform bones receive the canonical unsuffixed
    /// name, while same-named non-deform helpers receive explicit non-bone names.
    /// </summary>
    static void NormalizeHairExportNames(GameObject root)
    {
        if (root == null) return;

        var referencedHairBones = new HashSet<Transform>();
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null || smr.bones == null) continue;
            var rendererPath = GetTransformPath(smr.transform, root.transform);
            if (!rendererPath.StartsWith("Hair/", System.StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var bone in smr.bones)
                if (bone != null && GetCanonicalHairSegmentName(bone.name) != null)
                    referencedHairBones.Add(bone);
        }

        var groups = new Dictionary<string, List<Transform>>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var transform in root.GetComponentsInChildren<Transform>(true))
        {
            var canonicalName = GetCanonicalHairSegmentName(transform.name);
            if (canonicalName == null) continue;
            if (!groups.TryGetValue(canonicalName, out var transforms))
            {
                transforms = new List<Transform>();
                groups.Add(canonicalName, transforms);
            }
            transforms.Add(transform);
        }

        var renamedDeform = 0;
        var renamedHelpers = 0;
        var temporaryIndex = 0;
        foreach (var pair in groups)
        {
            var canonicalName = pair.Key;
            var transforms = pair.Value;
            transforms.Sort((a, b) => System.StringComparer.Ordinal.Compare(
                GetTransformPath(a, root.transform), GetTransformPath(b, root.transform)));

            // Clear every colliding source name first so the final names are deterministic.
            foreach (var transform in transforms)
                transform.name = $"__FBX_HAIR_NAME_TMP_{temporaryIndex++}";

            var deformBones = transforms.Where(referencedHairBones.Contains).ToList();
            var helpers = transforms.Where(transform => !referencedHairBones.Contains(transform)).ToList();

            for (var i = 0; i < deformBones.Count; i++)
            {
                // Multiple actually referenced transforms with the same logical name are rare;
                // keep any additional ones deterministic and parseable instead of allowing FBX
                // to assign a different suffix at every segment.
                deformBones[i].name = i == 0 ? canonicalName : $"{canonicalName}_Deform{i + 1}";
                renamedDeform++;
            }

            for (var i = 0; i < helpers.Count; i++)
            {
                var kind = helpers[i].GetComponent<Renderer>() != null || helpers[i].GetComponent<MeshFilter>() != null
                    ? "Decoration"
                    : "Helper";
                helpers[i].name = $"{canonicalName}_{kind}{(i == 0 ? "" : (i + 1).ToString())}";
                renamedHelpers++;
            }
        }

        Debug.Log($"[FbxExporter] Normalized HAIR export names: deformBones={renamedDeform}, helpers/decorations={renamedHelpers}, logicalNames={groups.Count}");
    }

    static HashSet<Transform> AttachHairHelperChainsToAcce(GameObject root)
    {
        var preservedRoots = new HashSet<Transform>();
        if (root == null) return preservedRoots;

        // Restore game-like export: keep HAIR helper/decorative chains at their
        // original prefab parents.  Reparenting these helpers to acce made some
        // headwear stop following the head/hair chain in Blender and Unity.
        foreach (var transform in root.GetComponentsInChildren<Transform>(true))
        {
            if (transform == null) continue;
            var name = transform.name;
            if (string.IsNullOrEmpty(name) || !name.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase))
                continue;
            if (name.IndexOf("_Helper", System.StringComparison.OrdinalIgnoreCase) < 0 &&
                name.IndexOf("_Decoration", System.StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            preservedRoots.Add(transform);
        }

        Debug.Log($"[FbxExporter] Preserved {preservedRoots.Count} HAIR helper/decorative chains at original prefab parents");
        return preservedRoots;
    }

    static string GetCanonicalHairSegmentName(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(
            name,
            @"^(HAIR_.+_[A-Za-z](?:\d+|end))(?:_\d+)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    static void LogHairSkinningCoverage(GameObject root)
    {
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.sharedMesh == null || smr.bones == null) continue;
            var path = GetTransformPath(smr.transform, root.transform);
            if (!path.StartsWith("Hair/", System.StringComparison.Ordinal)) continue;

            var weights = smr.sharedMesh.boneWeights;
            var weightedVertices = 0;
            var usedSpecificBones = new HashSet<int>();
            var totalSpecificWeight = 0f;
            foreach (var weight in weights)
            {
                var vertexSpecificWeight = 0f;
                AddHairInfluence(weight.boneIndex0, weight.weight0, smr.bones, usedSpecificBones, ref vertexSpecificWeight);
                AddHairInfluence(weight.boneIndex1, weight.weight1, smr.bones, usedSpecificBones, ref vertexSpecificWeight);
                AddHairInfluence(weight.boneIndex2, weight.weight2, smr.bones, usedSpecificBones, ref vertexSpecificWeight);
                AddHairInfluence(weight.boneIndex3, weight.weight3, smr.bones, usedSpecificBones, ref vertexSpecificWeight);
                if (vertexSpecificWeight > 0.0001f)
                    weightedVertices++;
                totalSpecificWeight += vertexSpecificWeight;
            }

            Debug.Log($"[FbxExporter][HairWeights] {path}: vertices={weights.Length}, specificHairWeightedVertices={weightedVertices}, usedSpecificHairBones={usedSpecificBones.Count}, totalSpecificHairWeight={totalSpecificWeight:F3}");
        }
    }

    static void AddHairInfluence(int boneIndex, float weight, Transform[] bones, HashSet<int> usedBones, ref float total)
    {
        if (weight <= 0.0001f || boneIndex < 0 || boneIndex >= bones.Length) return;
        var bone = bones[boneIndex];
        if (bone == null || !bone.name.StartsWith("HAIR_", System.StringComparison.Ordinal)) return;
        usedBones.Add(boneIndex);
        total += weight;
    }

    /// <summary>
    /// 娓呯悊瀛ょ珛楠ㄩ鑺傜偣銆?
    /// head/hair 棰勫埗浣撹嚜甯︾殑楠ㄩ鍦?SMR 閲嶇粦鍒?body 楠ㄩ鍚庝笉鍐嶈浠讳綍娓叉煋鍣ㄥ紩鐢紝
    /// 浣嗕繚鐣欎簡 AssetBundle 涓殑鍘熷缂╂斁鍊硷紙鍙兘杩滃ぇ浜庢爣鍑嗗崟浣嶏級锛?
    /// 瀵煎嚭 FBX 鍚庝細瀵艰嚧杩欎簺楠ㄩ澶у緱鍑哄銆?
    /// 绛栫暐锛氫繚鐣欒 SMR.bones/rootBone 寮曠敤鐨勯楠煎強鍏剁鍏堥摼 + 甯︽湁 Renderer 鐨勮妭鐐瑰強鍏剁鍏堥摼锛屽叾浣欏叏閮ㄥ垹闄ゃ€?
    /// </summary>
    static void RemoveOrphanBones(GameObject root)
    {
        var keepSet = new HashSet<Transform>();

        // 淇濈暀鎵€鏈?SMR 寮曠敤鐨勯楠硷紙bones + rootBone锛夊強鍏剁鍏堥摼
        var smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (var smr in smrs)
        {
            if (smr.bones != null)
                foreach (var b in smr.bones)
                    if (b != null) MarkAncestorChain(b, root.transform, keepSet);
            if (smr.rootBone != null)
                MarkAncestorChain(smr.rootBone, root.transform, keepSet);
        }

        // 淇濈暀鎵€鏈?Renderer 鎵€鍦ㄨ妭鐐瑰強鍏剁鍏堥摼锛堢綉鏍笺€佺矑瀛愮瓑娓叉煋瀵硅薄蹇呴』淇濈暀锛?
        var renderers = root.GetComponentsInChildren<Renderer>(true);
        foreach (var r in renderers)
            MarkAncestorChain(r.transform, root.transform, keepSet);

        // 淇濈暀 acce_boneGp 涓嬬殑鏁翠綋楠ㄩ鏍戯細楗板搧鑷甫 acce 灞€閮ㄩ摼锛坅cce_Ribbon_* / acce_Chain_* / acce_wing_* / acce_Bow_* 绛夛級
        // 鍗充娇 headwear/wingopacity01 鐨?SMR 琚?ForceAccessoryRendererToHead 鏇挎崲涓哄彧璺?Head锛?        // acce 楠ㄩ鏍戜粛搴斾繚鐣欏湪 FBX 涓紝涓嶈兘琚綋瀛ょ珛楠ㄥ垹闄?
        var acceRoots = new List<Transform>();
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "acce_boneGp" || t.name == "acce_geoGp")
                acceRoots.Add(t);
        }
        foreach (var acceRoot in acceRoots)
        {
            foreach (var descendant in acceRoot.GetComponentsInChildren<Transform>(true))
                keepSet.Add(descendant);
            MarkAncestorChain(acceRoot, root.transform, keepSet);
        }

        // 淇濈暀琚紩鐢ㄩ楠肩殑 _end 瀛愯妭鐐癸紙鎻愪緵楠ㄩ瑙嗚闀垮害锛屽惁鍒?Blender 涓樉绀哄法澶э級
        var endAdditions = new List<Transform>();
        foreach (var t in keepSet)
        {
            foreach (Transform child in t)
            {
                var cn = child.name;
                if (cn.Contains("_end") || cn.Contains("_End") || cn.Contains("_END"))
                    if (!keepSet.Contains(child))
                        endAdditions.Add(child);
            }
        }
        foreach (var e in endAdditions)
            keepSet.Add(e);

        // 鏀堕泦鎵€鏈変笉鍦?keepSet 涓殑 Transform锛堝嵆瀛ょ珛楠ㄩ锛?
        var allTransforms = root.GetComponentsInChildren<Transform>(true);
        var orphans = new List<Transform>();
        foreach (var t in allTransforms)
        {
            if (t == root.transform) continue;
            if (keepSet.Contains(t)) continue;
            orphans.Add(t);
        }

        // 浠庢渶娣辩殑鑺傜偣寮€濮嬪垹闄わ紝閬垮厤鐖惰妭鐐瑰厛琚垹鍚庡瓙鑺傜偣寮曠敤澶辨晥
        int removed = 0;
        for (int i = orphans.Count - 1; i >= 0; i--)
        {
            var t = orphans[i];
            if (t == null) continue; // 鐖惰妭鐐硅鍒犳椂瀛愯妭鐐瑰凡闅忎箣閿€姣?            Debug.Log($"[FbxExporter] Removing orphan bone: {t.name}");
            Object.DestroyImmediate(t.gameObject);
            removed++;
        }

        Debug.Log($"[FbxExporter] Removed {removed} orphan bone nodes (kept {keepSet.Count} live transforms)");
    }

    /// <summary>
    /// 鍒犻櫎鏈楠ㄩ锛堝悕绉板惈 _end / _End / _END锛夈€?
    /// 杩欎簺楠ㄩ浠呯敤浜?DCC 涓彲瑙嗗寲楠ㄩ闀垮害锛屼笉鍙備笌钂欑毊锛屽垹闄ゅ悗鏇存柟渚跨紪杈戙€?
    /// </summary>
    static void RemoveEndBones(GameObject root)
    {
        var allTransforms = root.GetComponentsInChildren<Transform>(true);
        var toRemove = new List<Transform>();
        foreach (var t in allTransforms)
        {
            if (t == root.transform) continue;
            if (t.name.Contains("_end") || t.name.Contains("_End") || t.name.Contains("_END"))
                toRemove.Add(t);
        }

        int removed = 0;
        foreach (var t in toRemove)
        {
            if (t == null) continue;
            Debug.Log($"[FbxExporter] Removing end bone: {t.name}");
            Object.DestroyImmediate(t.gameObject);
            removed++;
        }

        if (removed > 0)
            Debug.Log($"[FbxExporter] Removed {removed} end bones");
    }

    static void MarkAncestorChain(Transform t, Transform root, HashSet<Transform> set)
    {
        var cur = t;
        while (cur != null && cur != root)
        {
            if (!set.Add(cur)) break; // 宸插湪闆嗗悎涓紝绁栧厛涔熷繀鐒跺凡鏍囪
            cur = cur.parent;
        }
    }

    static void RemoveMissingScripts(GameObject root)
    {
        int removed = 0;
        var transforms = root.GetComponentsInChildren<Transform>(true);
        foreach (var t in transforms)
        {
            var go = t.gameObject;
            var components = go.GetComponents<Component>();
            bool hasMissing = false;
            foreach (var c in components)
            {
                if (c == null) { hasMissing = true; break; }
            }
            if (hasMissing)
            {
                GameObjectUtility.RemoveMonoBehavioursWithMissingScript(go);
                removed++;
            }
        }
        if (removed > 0)
            Debug.Log($"[FbxExporter] Removed missing scripts from {removed} GameObjects");
    }
#endif
}
