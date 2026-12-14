using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
public static class HairWeightDiagnostics
{
    private const string DefaultKeyword = "019_fuysos";
    private const string DefaultOutputPath = @"C:\Users\Akuuus\Desktop\unity_hair_weight_diagnosis.txt";
    private const string PendingKey = "HairWeightDiagnostics.Pending";
    private const string KeywordKey = "HairWeightDiagnostics.Keyword";
    private const string OutputKey = "HairWeightDiagnostics.Output";

    static HairWeightDiagnostics()
    {
        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
    }

    [MenuItem("Tools/Prism/Hair/Export Current Scene Hair Weight Report")]

    public static void ExportCurrentSceneHairWeightReportMenu()
    {
        var outputPath = DefaultOutputPath;
        var report = new StringBuilder();
        report.AppendLine("Unity Current Scene Hair Weight Diagnosis");
        report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine("Unity: " + Application.unityVersion);
        report.AppendLine("IsPlaying: " + Application.isPlaying);
        report.AppendLine("ActiveScene: " + SceneManager.GetActiveScene().path);
        report.AppendLine();

        try
        {
            WriteStartupReport(outputPath, report.ToString() + "Status: menu entered, scanning current loaded scene...\n");

            var smrs = FindLoadedSceneComponents<SkinnedMeshRenderer>()
                .OrderByDescending(ScoreHairRendererForEditor)
                .ThenBy(s => GetTransformPathForEditor(s.transform))
                .ToList();
            var meshFilters = FindLoadedSceneComponents<MeshFilter>()
                .Where(IsHairLikeForEditor)
                .OrderBy(m => GetTransformPathForEditor(m.transform))
                .ToList();

            report.AppendLine("Loaded SkinnedMeshRenderers: " + smrs.Count);
            report.AppendLine("Loaded hair-like MeshFilters: " + meshFilters.Count);
            report.AppendLine();

            if (smrs.Count == 0)
                report.AppendLine("NOTICE: 当前已加载场景里没有 SkinnedMeshRenderer。请先在 Unity 里加载/显示目标角色，再运行这个当前场景诊断菜单。");

            foreach (var smr in smrs)
                AppendEditorSmrReport(report, smr);

            report.AppendLine("==== MeshFilter hair-like objects (no skin weights here) ====");
            foreach (var mf in meshFilters)
            {
                var mesh = mf.sharedMesh;
                report.AppendLine($"MF {GetTransformPathForEditor(mf.transform)} mesh={(mesh ? mesh.name : "NULL")} verts={(mesh ? mesh.vertexCount : 0)}");
            }

            WriteEditorReport(outputPath, report.ToString());
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("ERROR: " + ex);
            WriteEditorReport(outputPath, report.ToString());
            Debug.LogError("[HairWeightDiagnostics] Current scene report failed: " + ex);
        }
    }

    [MenuItem("Tools/Prism/Hair/Export Detailed Hair Skinning Weight Report")]

    public static void ExportDetailedHairSkinningWeightReportMenu()
    {
        var outputPath = DefaultOutputPath;
        var report = new StringBuilder();
        report.AppendLine("Unity Detailed Hair Skinning Weight Report");
        report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine("Unity: " + Application.unityVersion);
        report.AppendLine("IsPlaying: " + Application.isPlaying);
        report.AppendLine("ActiveScene: " + SceneManager.GetActiveScene().path);
        report.AppendLine("Mode: 只读诊断；不修改 mesh、boneWeights、bones、bindposes、bounds。");
        report.AppendLine("Important: 如果 Mesh 名称带 _HairDominantWeightFixed 或 _AcceToHumanWeightFixed，说明当前场景实例已经被修复菜单改过，不是原始 AssetBundle 权重。要看原始权重，请重新进入 Play Mode 并在角色加载后先运行本菜单。");
        report.AppendLine();

        try
        {
            WriteStartupReport(outputPath, report.ToString() + "Status: menu entered, scanning detailed current scene skinning weights...\n");

            var smrs = FindLoadedSceneComponents<SkinnedMeshRenderer>()
                .Where(smr => smr && smr.sharedMesh)
                .OrderByDescending(ScoreHairRendererForEditor)
                .ThenBy(smr => GetTransformPathForEditor(smr.transform))
                .ToList();

            report.AppendLine("Loaded SkinnedMeshRenderers: " + smrs.Count);
            report.AppendLine();

            var reported = 0;
            foreach (var smr in smrs)
            {
                if (!ShouldWriteDetailedHairSkinningReport(smr))
                    continue;

                AppendDetailedHairSkinningReport(report, smr);
                reported++;
            }

            report.AppendLine("==== SUMMARY ====");
            report.AppendLine("Detailed hair/accessory SMRs reported: " + reported);
            report.AppendLine("判断口径：先看每根 HAIR_* 的 hitVertices、dominantVertices、avg/max weight，再看 near-root samples。如果某个辫子中后段骨在 near-root/top-root 区域有明显权重，它就会拉扯头皮或发根结构。推荐后续修复应按真实权重范围裁剪，而不是把整撮顶点强行推到 0.85。");
            WriteEditorReport(outputPath, report.ToString());
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("ERROR: " + ex);
            WriteEditorReport(outputPath, report.ToString());
            Debug.LogError("[HairWeightDiagnostics] Detailed hair skinning report failed: " + ex);
        }
    }

    [MenuItem("Tools/Prism/Hair/Fix Hair Weights In Current Scene")]

    public static void FixHairWeightsInCurrentSceneMenu()
    {
        const float hairRootMaxWeight = 0.10f;
        const float accessoryRootMaxWeight = 0.10f;
        const float dominantHairBoneMinWeight = 0.85f;
        var outputPath = DefaultOutputPath;
        var report = new StringBuilder();
        report.AppendLine("Unity Current Scene Hair Weight Fix Report");
        report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine("Unity: " + Application.unityVersion);
        report.AppendLine("IsPlaying: " + Application.isPlaying);
        report.AppendLine("ActiveScene: " + SceneManager.GetActiveScene().path);
        report.AppendLine("Hair root max weight: " + hairRootMaxWeight);
        report.AppendLine("Accessory root max weight: " + accessoryRootMaxWeight);
        report.AppendLine("Dominant HAIR_* bone min weight: " + dominantHairBoneMinWeight);
        report.AppendLine();

        try
        {
            var smrs = FindLoadedSceneComponents<SkinnedMeshRenderer>()
                .Where(smr => smr && smr.sharedMesh)
                .OrderByDescending(ScoreHairRendererForEditor)
                .ThenBy(s => GetTransformPathForEditor(s.transform))
                .ToList();

            report.AppendLine("Loaded SkinnedMeshRenderers: " + smrs.Count);
            report.AppendLine();

            var totalChangedMeshes = 0;
            var totalChangedVertices = 0;
            foreach (var smr in smrs)
            {
                var result = FixHairWeightsForRenderer(smr, hairRootMaxWeight, accessoryRootMaxWeight, dominantHairBoneMinWeight);
                if (!result.ShouldReport)
                    continue;

                report.AppendLine("==== FIX ====");
                report.AppendLine("Path: " + GetTransformPathForEditor(smr.transform));
                report.AppendLine("Object: " + smr.name);
                report.AppendLine("Mesh: " + (smr.sharedMesh ? smr.sharedMesh.name : "NULL"));
                report.AppendLine("Mode: " + result.Mode);
                report.AppendLine("Changed vertices: " + result.ChangedVertices);
                report.AppendLine("Dominant HAIR_* strengthened vertices: " + result.DominantHairBoneStrengthenedVertices);
                report.AppendLine("Skipped only-root vertices: " + result.SkippedOnlyRootVertices);
                report.AppendLine("Root weight before: " + result.RootWeightBefore.ToString("0.###"));
                report.AppendLine("Root weight after: " + result.RootWeightAfter.ToString("0.###"));
                report.AppendLine("Child hair weight before: " + result.ChildHairWeightBefore.ToString("0.###"));
                report.AppendLine("Child hair weight after: " + result.ChildHairWeightAfter.ToString("0.###"));
                report.AppendLine("Dominant HAIR_* weight before: " + result.DominantHairBoneWeightBefore.ToString("0.###"));
                report.AppendLine("Dominant HAIR_* weight after: " + result.DominantHairBoneWeightAfter.ToString("0.###"));
                report.AppendLine("Note: " + result.Note);
                report.AppendLine();

                if (result.ChangedVertices > 0)
                {
                    totalChangedMeshes++;
                    totalChangedVertices += result.ChangedVertices;
                }
            }

            report.AppendLine("==== SUMMARY ====");
            report.AppendLine("Changed meshes: " + totalChangedMeshes);
            report.AppendLine("Changed vertices: " + totalChangedVertices);
            report.AppendLine("说明：此菜单只修改当前场景中的 mesh 实例，不写回 AssetBundle 原始文件。确认效果后再导出 FBX。");
            WriteEditorReport(outputPath, report.ToString());
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("ERROR: " + ex);
            WriteEditorReport(outputPath, report.ToString());
            Debug.LogError("[HairWeightDiagnostics] Fix hair weights failed: " + ex);
        }
    }

    [MenuItem("Tools/Prism/Hair/Fix Accessory Acce Weights To Human Bone")]

    public static void FixAccessoryAcceWeightsToHumanBoneMenu()
    {
        const float acceMaxWeight = 0.0f;
        var outputPath = DefaultOutputPath;
        var report = new StringBuilder();
        report.AppendLine("Unity Accessory acce Weight To Human Bone Fix Report");
        report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine("Unity: " + Application.unityVersion);
        report.AppendLine("IsPlaying: " + Application.isPlaying);
        report.AppendLine("ActiveScene: " + SceneManager.GetActiveScene().path);
        report.AppendLine("acce max weight after fix: " + acceMaxWeight);
        report.AppendLine("Target human bone priority: 頭/Head -> 首/Neck -> upper body/spine");
        report.AppendLine("Mode: 当前场景实例修复；不写回 AssetBundle。");
        report.AppendLine();

        try
        {
            var smrs = FindLoadedSceneComponents<SkinnedMeshRenderer>()
                .Where(smr => smr && smr.sharedMesh && GetTransformPathForEditor(smr.transform).IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(smr => GetTransformPathForEditor(smr.transform))
                .ToList();

            report.AppendLine("Accessory SkinnedMeshRenderers: " + smrs.Count);
            report.AppendLine();

            var totalChangedMeshes = 0;
            var totalChangedVertices = 0;
            foreach (var smr in smrs)
            {
                var result = FixAccessoryAcceWeightsToHumanBone(smr, acceMaxWeight);
                if (!result.ShouldReport)
                    continue;

                report.AppendLine("==== FIX ====");
                report.AppendLine("Path: " + GetTransformPathForEditor(smr.transform));
                report.AppendLine("Object: " + smr.name);
                report.AppendLine("Mesh: " + (smr.sharedMesh ? smr.sharedMesh.name : "NULL"));
                report.AppendLine("Target human bone: " + result.TargetHumanBoneName);
                report.AppendLine("Target bone was added to SMR.bones: " + result.AddedTargetBoneToRenderer);
                report.AppendLine("Changed vertices: " + result.ChangedVertices);
                report.AppendLine("acce weight before: " + result.AcceWeightBefore.ToString("0.###"));
                report.AppendLine("acce weight after: " + result.AcceWeightAfter.ToString("0.###"));
                report.AppendLine("human bone weight before: " + result.HumanBoneWeightBefore.ToString("0.###"));
                report.AppendLine("human bone weight after: " + result.HumanBoneWeightAfter.ToString("0.###"));
                report.AppendLine("Note: " + result.Note);
                report.AppendLine();

                if (result.ChangedVertices > 0)
                {
                    totalChangedMeshes++;
                    totalChangedVertices += result.ChangedVertices;
                }
            }

            report.AppendLine("==== SUMMARY ====");
            report.AppendLine("Changed meshes: " + totalChangedMeshes);
            report.AppendLine("Changed vertices: " + totalChangedVertices);
            report.AppendLine("说明：此菜单只把附件网格里的 acce 根骨权重转到人体稳定骨，通常优先转到头骨；确认效果后再导出 FBX。");
            WriteEditorReport(outputPath, report.ToString());
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("ERROR: " + ex);
            WriteEditorReport(outputPath, report.ToString());
            Debug.LogError("[HairWeightDiagnostics] Fix accessory acce weights to human bone failed: " + ex);
        }
    }

    [MenuItem("Tools/Prism/Hair/Fix Accessory Shadow Hair Bones To Real Hair Bones")]

    public static void FixAccessoryShadowHairBonesToOriginalHairBonesMenu()
    {
        var outputPath = DefaultOutputPath;
        var report = new StringBuilder();
        report.AppendLine("Unity Accessory Shadow Hair Bones To Original Hair Bones Fix Report");
        report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine("Unity: " + Application.unityVersion);
        report.AppendLine("IsPlaying: " + Application.isPlaying);
        report.AppendLine("ActiveScene: " + SceneManager.GetActiveScene().path);
        report.AppendLine("Mode: 当前场景实例修复；不写回 AssetBundle。");
        report.AppendLine("Rule: HAIR_*_1 / HAIR_*_2 等发饰影子骨 -> 同名原始 HAIR_* 发丝骨。例：HAIR_Back_L_A0_1 -> HAIR_Back_L_A0。");
        report.AppendLine();

        try
        {
            var smrs = FindLoadedSceneComponents<SkinnedMeshRenderer>()
                .Where(smr => smr && smr.sharedMesh && GetTransformPathForEditor(smr.transform).IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(smr => GetTransformPathForEditor(smr.transform))
                .ToList();

            report.AppendLine("Accessory SkinnedMeshRenderers: " + smrs.Count);
            report.AppendLine();

            var totalChangedMeshes = 0;
            var totalChangedVertices = 0;
            foreach (var smr in smrs)
            {
                var result = FixAccessoryShadowHairBonesToOriginalHairBones(smr);
                if (!result.ShouldReport)
                    continue;

                report.AppendLine("==== FIX ====");
                report.AppendLine("Path: " + GetTransformPathForEditor(smr.transform));
                report.AppendLine("Object: " + smr.name);
                report.AppendLine("Mesh: " + (smr.sharedMesh ? smr.sharedMesh.name : "NULL"));
                report.AppendLine("Mapped shadow hair bones: " + result.MappedShadowBones);
                report.AppendLine("Target bones added to SMR.bones: " + result.AddedTargetBonesToRenderer);
                report.AppendLine("Changed vertices: " + result.ChangedVertices);
                report.AppendLine("Shadow hair weight before: " + result.ShadowHairWeightBefore.ToString("0.###"));
                report.AppendLine("Shadow hair weight after: " + result.ShadowHairWeightAfter.ToString("0.###"));
                report.AppendLine("Original hair weight before: " + result.OriginalHairWeightBefore.ToString("0.###"));
                report.AppendLine("Original hair weight after: " + result.OriginalHairWeightAfter.ToString("0.###"));
                report.AppendLine("Mappings:");
                foreach (var line in result.MappingLines.Take(80))
                    report.AppendLine("  " + line);
                report.AppendLine("Note: " + result.Note);
                report.AppendLine();

                if (result.ChangedVertices > 0)
                {
                    totalChangedMeshes++;
                    totalChangedVertices += result.ChangedVertices;
                }
            }

            report.AppendLine("==== SUMMARY ====");
            report.AppendLine("Changed accessory meshes: " + totalChangedMeshes);
            report.AppendLine("Changed vertices: " + totalChangedVertices);
            report.AppendLine("说明：此菜单用于发饰小面片跟随真实发丝骨；不要和 acce -> Head 菜单混为同一个目标。确认效果后再导出 FBX。");
            WriteEditorReport(outputPath, report.ToString());
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("ERROR: " + ex);
            WriteEditorReport(outputPath, report.ToString());
            Debug.LogError("[HairWeightDiagnostics] Fix accessory shadow hair bones failed: " + ex);
        }
    }

    [MenuItem("Tools/Prism/Hair/Fix Headwear And Wingopacity Targets")]

    public static void FixAccessoryHeadwearAndWingopacityTargetsMenu()
    {
        var outputPath = DefaultOutputPath;
        var report = new StringBuilder();
        report.AppendLine("Unity Targeted Accessory Headwear/Wingopacity Fix Report");
        report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine("Unity: " + Application.unityVersion);
        report.AppendLine("IsPlaying: " + Application.isPlaying);
        report.AppendLine("ActiveScene: " + SceneManager.GetActiveScene().path);
        report.AppendLine("Mode: 当前场景实例修复；不写回 AssetBundle。");
        report.AppendLine("Rule: headwear -> Head；wingopacity01 -> Head；wingopacity/wingopacity_1 -> duplicate Accessory HAIR_* bones to original scene HAIR_* bones; acce/acce_Bow utility weights go back to existing HAIR when hair source >= 0.25, otherwise Head.");
        report.AppendLine();

        try
        {
            var smrs = FindLoadedSceneComponents<SkinnedMeshRenderer>()
                .Where(smr => smr && smr.sharedMesh && GetTransformPathForEditor(smr.transform).IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(smr => GetTransformPathForEditor(smr.transform))
                .ToList();

            report.AppendLine("Accessory SkinnedMeshRenderers: " + smrs.Count);
            report.AppendLine();

            var totalChangedMeshes = 0;
            var totalChangedVertices = 0;
            foreach (var smr in smrs)
            {
                var result = FixTargetedAccessoryRenderer(smr);
                if (!result.ShouldReport)
                    continue;

                report.AppendLine("==== FIX ====");
                report.AppendLine("Path: " + GetTransformPathForEditor(smr.transform));
                report.AppendLine("Object: " + smr.name);
                report.AppendLine("Mesh: " + (smr.sharedMesh ? smr.sharedMesh.name : "NULL"));
                report.AppendLine("Mode: " + result.Mode);
                report.AppendLine("Target bone: " + result.TargetBoneName);
                report.AppendLine("Target bones added to SMR.bones: " + result.AddedTargetBonesToRenderer);
                report.AppendLine("Mapped duplicate hair bones: " + result.MappedDuplicateHairBones);
                report.AppendLine("Accessory utility bones transferred: " + result.AccessoryUtilityBonesTransferred);
                report.AppendLine("Nearest hair fallback vertices (disabled): " + result.NearestHairFallbackVertices);
                report.AppendLine("Changed vertices: " + result.ChangedVertices);
                report.AppendLine("Moved weight: " + result.MovedWeight.ToString("0.###"));
                report.AppendLine("Accessory utility weight moved: " + result.AccessoryUtilityWeightMoved.ToString("0.###"));
                report.AppendLine("Mappings:");
                foreach (var line in result.MappingLines.Take(80))
                    report.AppendLine("  " + line);
                report.AppendLine("Note: " + result.Note);
                report.AppendLine();

                if (result.ChangedVertices > 0)
                {
                    totalChangedMeshes++;
                    totalChangedVertices += result.ChangedVertices;
                }
            }

            report.AppendLine("==== SUMMARY ====");
            report.AppendLine("Changed accessory meshes: " + totalChangedMeshes);
            report.AppendLine("Changed vertices: " + totalChangedVertices);
            report.AppendLine("说明：此菜单按精确网格名分流修复。headwear/wingopacity01 跟头；wingopacity/wingopacity_1 内部混合分流：复制 HAIR_* 权重跟真实头发骨；acce/acce_Bow 辅助权重如果已有明确发骨来源则回灌发骨，否则固定到 Head。确认效果后再导出 FBX。");
            WriteEditorReport(outputPath, report.ToString());
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("ERROR: " + ex);
            WriteEditorReport(outputPath, report.ToString());
            Debug.LogError("[HairWeightDiagnostics] Targeted accessory fix failed: " + ex);
        }
    }

    [MenuItem("Tools/Prism/Hair/Export Accessory Skinning Weight Report")]

    public static void ExportAccessorySkinningWeightReportMenu()
    {
        var outputPath = DefaultOutputPath;
        var report = new StringBuilder();
        report.AppendLine("Unity Accessory Skinning Weight Report");
        report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine("Unity: " + Application.unityVersion);
        report.AppendLine("IsPlaying: " + Application.isPlaying);
        report.AppendLine("ActiveScene: " + SceneManager.GetActiveScene().path);
        report.AppendLine("Mode: 只读诊断；不修改 mesh、boneWeights、bones、bindposes、bounds。");
        report.AppendLine("Purpose: 查看 Accessory 下 SkinnedMeshRenderer 实际由哪些骨骼权重驱动，判断发饰应转 acce、Head、HAIR_*，还是对象父级问题。");
        report.AppendLine();

        try
        {
            var smrs = FindLoadedSceneComponents<SkinnedMeshRenderer>()
                .Where(smr => smr && smr.sharedMesh && GetTransformPathForEditor(smr.transform).IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(smr => GetTransformPathForEditor(smr.transform))
                .ToList();

            report.AppendLine("Accessory SkinnedMeshRenderers: " + smrs.Count);
            report.AppendLine();

            foreach (var smr in smrs)
                AppendAccessorySkinningWeightReport(report, smr);

            report.AppendLine("==== SUMMARY ====");
            report.AppendLine("Accessory SMRs reported: " + smrs.Count);
            report.AppendLine("判断口径：如果 Top bones 主要是 acce，发饰不跟发丝；如果主要是 Head/頭，就是固定跟头；如果有 HAIR_*_数字，才适合影子发骨映射；如果已经是原始 HAIR_* 但仍不跟，检查 bones 引用或 bindpose。");
            WriteEditorReport(outputPath, report.ToString());
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("ERROR: " + ex);
            WriteEditorReport(outputPath, report.ToString());
            Debug.LogError("[HairWeightDiagnostics] Accessory skinning weight report failed: " + ex);
        }
    }

    [MenuItem("Tools/Prism/Hair/Fix Weak Existing Hair Bone Weights")]

    public static void FixWeakExistingHairBoneWeightsMenu()
    {
        const float existingDominantMinWeight = 0.08f;
        const float targetDominantWeight = 0.45f;
        var outputPath = DefaultOutputPath;
        var report = new StringBuilder();
        report.AppendLine("Unity Weak Existing Hair Bone Weight Fix Report");
        report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine("Unity: " + Application.unityVersion);
        report.AppendLine("IsPlaying: " + Application.isPlaying);
        report.AppendLine("ActiveScene: " + SceneManager.GetActiveScene().path);
        report.AppendLine("Mode: 当前场景 Hair mesh 实例修复；不写回 AssetBundle。");
        report.AppendLine("Rule: 只增强已有具体 HAIR_* 子骨权重的顶点；来源下限 " + existingDominantMinWeight + "，目标权重 " + targetDominantWeight + "；不新增骨骼、不兜底、不动只有 HAIR 根骨/Head/无具体发骨来源的顶点。");
        report.AppendLine();

        try
        {
            var smrs = FindLoadedSceneComponents<SkinnedMeshRenderer>()
                .Where(smr => smr && smr.sharedMesh && IsHairLikeForEditor(smr) &&
                             GetTransformPathForEditor(smr.transform).IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) < 0)
                .OrderByDescending(ScoreHairRendererForEditor)
                .ThenBy(smr => GetTransformPathForEditor(smr.transform))
                .ToList();

            report.AppendLine("Hair SkinnedMeshRenderers (excluding Accessory): " + smrs.Count);
            report.AppendLine();

            var totalChangedMeshes = 0;
            var totalChangedVertices = 0;
            var totalSkippedVertices = 0;
            var totalStrengthenedVertices = 0;

            foreach (var smr in smrs)
            {
                var result = FixWeakExistingHairBoneWeightsForRenderer(smr, existingDominantMinWeight, targetDominantWeight);
                if (!result.ShouldReport)
                    continue;

                report.AppendLine("==== FIX ====");
                report.AppendLine("Path: " + GetTransformPathForEditor(smr.transform));
                report.AppendLine("Object: " + smr.name);
                report.AppendLine("Mesh: " + (smr.sharedMesh ? smr.sharedMesh.name : "NULL"));
                report.AppendLine("Mode: " + result.Mode);
                report.AppendLine("Changed vertices: " + result.ChangedVertices);
                report.AppendLine("Skipped vertices (no specific HAIR_* source): " + result.SkippedVertices);
                report.AppendLine("Strengthened vertices: " + result.StrengthenedVertices);
                report.AppendLine("HAIR_* weight before: " + result.HairWeightBefore.ToString("0.###"));
                report.AppendLine("HAIR_* weight after: " + result.HairWeightAfter.ToString("0.###"));
                report.AppendLine("Non-hair weight before: " + result.NonHairWeightBefore.ToString("0.###"));
                report.AppendLine("Non-hair weight after: " + result.NonHairWeightAfter.ToString("0.###"));
                report.AppendLine("Note: " + result.Note);
                report.AppendLine();

                totalChangedMeshes += result.ChangedVertices > 0 ? 1 : 0;
                totalChangedVertices += result.ChangedVertices;
                totalSkippedVertices += result.SkippedVertices;
                totalStrengthenedVertices += result.StrengthenedVertices;
            }

            report.AppendLine("==== SUMMARY ====");
            report.AppendLine("Changed meshes: " + totalChangedMeshes);
            report.AppendLine("Changed vertices: " + totalChangedVertices);
            report.AppendLine("Skipped vertices: " + totalSkippedVertices);
            report.AppendLine("Strengthened vertices: " + totalStrengthenedVertices);
            report.AppendLine("说明：此菜单只增强已有具体 HAIR_* 子骨权重的顶点，不会给没有发骨来源的顶点补权。如果修改顶点为 0，说明头发网格上没有达到来源下限 " + existingDominantMinWeight + " 的 HAIR_* 子骨权重。可降低来源下限或先运行 Export Detailed Hair Skinning Weight Report 查看当前权重分布。");
            WriteEditorReport(outputPath, report.ToString());
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("ERROR: " + ex);
            WriteEditorReport(outputPath, report.ToString());
            Debug.LogError("[HairWeightDiagnostics] Fix weak existing hair bone weights failed: " + ex);
        }
    }

    private sealed class WeakHairWeightFixResult
    {
        public bool ShouldReport;
        public string Mode = "Weak existing HAIR_* bone weight enhancement";
        public string Note = "";
        public int ChangedVertices;
        public int SkippedVertices;
        public int StrengthenedVertices;
        public float HairWeightBefore;
        public float HairWeightAfter;
        public float NonHairWeightBefore;
        public float NonHairWeightAfter;
    }

    private static WeakHairWeightFixResult FixWeakExistingHairBoneWeightsForRenderer(
        SkinnedMeshRenderer smr, float existingDominantMinWeight, float targetDominantWeight)
    {
        var result = new WeakHairWeightFixResult();
        var mesh = smr.sharedMesh;
        if (!mesh)
            return result;

        var boneWeights = mesh.boneWeights;
        var bones = smr.bones ?? Array.Empty<Transform>();
        if (boneWeights == null || boneWeights.Length == 0 || bones.Length == 0)
            return result;

        var boneNames = bones.Select(b => b ? b.name : "").ToArray();

        // 具体 HAIR_* 子骨：名字含 HAIR 但不是纯根骨 "HAIR"、不以 end 结尾
        var specificHairIndices = Enumerable.Range(0, boneNames.Length)
            .Where(i => IsHairNameForEditor(boneNames[i]) &&
                        boneNames[i] != "HAIR" &&
                        !boneNames[i].EndsWith("end", StringComparison.OrdinalIgnoreCase))
            .ToHashSet();

        if (specificHairIndices.Count == 0)
        {
            result.ShouldReport = true;
            result.Note = "网格没有具体 HAIR_* 子骨，无需处理。";
            return result;
        }

        result.ShouldReport = true;

        var fixedWeights = new BoneWeight[boneWeights.Length];
        var changed = false;

        for (int i = 0; i < boneWeights.Length; i++)
        {
            var influences = GetEditorInfluences(boneWeights[i])
                .Where(x => x.weight > 0.0001f)
                .ToList();
            NormalizeInfluences(influences);

            var hairInfluences = influences.Where(x => specificHairIndices.Contains(x.index)).ToList();
            var nonHairInfluences = influences.Where(x => !specificHairIndices.Contains(x.index)).ToList();

            var hairWeightSum = hairInfluences.Sum(x => x.weight);
            var nonHairWeightSum = nonHairInfluences.Sum(x => x.weight);
            result.HairWeightBefore += hairWeightSum;
            result.NonHairWeightBefore += nonHairWeightSum;

            // 没有具体 HAIR_* 子骨权重 → 跳过
            if (hairInfluences.Count == 0)
            {
                result.SkippedVertices++;
                fixedWeights[i] = ToBoneWeight(influences);
                continue;
            }

            // 主导 HAIR_* 子骨
            var dominant = hairInfluences.OrderByDescending(x => x.weight).First();

            // 主导权重已达到或超过来源下限 → 增强
            if (dominant.weight >= existingDominantMinWeight &&
                dominant.weight < targetDominantWeight - 0.0001f)
            {
                var desiredIncrease = targetDominantWeight - dominant.weight;
                var donorWeight = nonHairWeightSum;
                var take = Math.Min(desiredIncrease, donorWeight);
                if (take > 0.0001f)
                {
                    for (int j = 0; j < influences.Count; j++)
                    {
                        if (influences[j].index == dominant.index)
                        {
                            influences[j] = (influences[j].index, influences[j].weight + take);
                            continue;
                        }

                        if (!specificHairIndices.Contains(influences[j].index) && donorWeight > 0.0001f)
                        {
                            var reduced = influences[j].weight - take * (influences[j].weight / donorWeight);
                            influences[j] = (influences[j].index, Math.Max(0f, reduced));
                        }
                    }

                    result.StrengthenedVertices++;
                    result.ChangedVertices++;
                    changed = true;
                }
            }
            else if (dominant.weight < existingDominantMinWeight)
            {
                result.SkippedVertices++;
            }

            NormalizeInfluences(influences);

            var afterHair = influences.Where(x => specificHairIndices.Contains(x.index)).Sum(x => x.weight);
            var afterNonHair = influences.Where(x => !specificHairIndices.Contains(x.index)).Sum(x => x.weight);
            result.HairWeightAfter += afterHair;
            result.NonHairWeightAfter += afterNonHair;
            fixedWeights[i] = ToBoneWeight(influences);
        }

        if (!changed)
        {
            result.Note = "没有可安全增强的顶点：可能已经足够强，或所有有 HAIR_* 权重的顶点的主导权重未达到来源下限 " + existingDominantMinWeight + "。";
            return result;
        }

        var clonedMesh = UnityEngine.Object.Instantiate(mesh);
        clonedMesh.name = mesh.name + "_WeakHairWeightFixed";
        clonedMesh.boneWeights = fixedWeights;
        smr.sharedMesh = clonedMesh;
        EditorUtility.SetDirty(smr);
        result.Note = "已生成当前场景 mesh 实例副本：已有具体 HAIR_* 子骨权重的顶点被保守增强到目标权重 " + targetDominantWeight + "；不足来源下限的顶点被跳过；不会覆盖原始 AssetBundle。";
        return result;
    }

    [MenuItem("Tools/Prism/Hair/Fix BackHair01 Topology Hair Weights")]

    public static void FixBackHair01TopologyHairWeightsMenu()
    {
        // BackHair01 must primarily follow the deform bones referenced by SMR.bones.
        // In Blender those transforms are commonly renamed to HAIR_Back_L_A0_1 etc.;
        // identically named prefab decoration/empty objects are not present in this array
        // and therefore can never receive weights here.
        const float targetSpecificHairWeight = 0.95f;
        var report = new StringBuilder();
        report.AppendLine("BackHair01 Topology Hair Weight Fix Report");
        report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine("Target specific HAIR_* weight: " + targetSpecificHairWeight);
        report.AppendLine("Mode: only BackHair01; actual SMR bone slots only; topology-connected vertices only; disconnected islands are skipped.");
        report.AppendLine();

        try
        {
            var targets = FindLoadedSceneComponents<SkinnedMeshRenderer>()
                .Where(smr => smr && smr.sharedMesh &&
                              GetTransformPathForEditor(smr.transform).IndexOf("/Hair/", StringComparison.OrdinalIgnoreCase) >= 0 &&
                              (smr.name.Equals("BackHair01", StringComparison.OrdinalIgnoreCase) ||
                               smr.sharedMesh.name.StartsWith("BackHair01", StringComparison.OrdinalIgnoreCase)))
                .ToList();

            report.AppendLine("Matched renderers: " + targets.Count);
            foreach (var smr in targets)
            {
                var result = CompleteBackHair01Weights(smr, targetSpecificHairWeight);
                report.AppendLine("Path: " + GetTransformPathForEditor(smr.transform));
                report.AppendLine("Mesh: " + (smr.sharedMesh ? smr.sharedMesh.name : "NULL"));
                report.AppendLine("Source vertices: " + result.SourceVertices);
                report.AppendLine("Filled vertices: " + result.FilledVertices);
                report.AppendLine("Strengthened vertices: " + result.StrengthenedVertices);
                report.AppendLine("Unreachable vertices: " + result.UnreachableVertices);
                report.AppendLine("Specific HAIR_* weight before: " + result.WeightBefore.ToString("0.###"));
                report.AppendLine("Specific HAIR_* weight after: " + result.WeightAfter.ToString("0.###"));
                report.AppendLine("Note: " + result.Note);
                report.AppendLine();
            }

            WriteEditorReport(DefaultOutputPath, report.ToString());
        }
        catch (Exception ex)
        {
            report.AppendLine("ERROR: " + ex);
            WriteEditorReport(DefaultOutputPath, report.ToString());
            Debug.LogError("[HairWeightDiagnostics] BackHair01 topology fix failed: " + ex);
        }
    }

    private sealed class BackHairTopologyFixResult
    {
        public int SourceVertices;
        public int FilledVertices;
        public int StrengthenedVertices;
        public int UnreachableVertices;
        public float WeightBefore;
        public float WeightAfter;
        public string Note = "";
    }

    private static BackHairTopologyFixResult CompleteBackHair01Weights(SkinnedMeshRenderer smr, float targetWeight)
    {
        var result = new BackHairTopologyFixResult();
        var mesh = smr.sharedMesh;
        var bones = smr.bones ?? Array.Empty<Transform>();
        var sourceWeights = mesh ? mesh.boneWeights : Array.Empty<BoneWeight>();
        if (!mesh || sourceWeights.Length != mesh.vertexCount || bones.Length == 0)
        {
            result.Note = "Mesh、BoneWeight 或 bones 数据不完整。";
            return result;
        }

        var specificIndices = Enumerable.Range(0, bones.Length)
            .Where(i => bones[i] && bones[i].name.StartsWith("HAIR_", StringComparison.Ordinal) &&
                        !bones[i].name.EndsWith("end", StringComparison.OrdinalIgnoreCase))
            .ToHashSet();
        if (specificIndices.Count == 0)
        {
            result.Note = "没有具体 HAIR_* 子骨。";
            return result;
        }

        var rootIndex = Array.FindIndex(bones, bone => bone && bone.name == "HAIR");
        var profiles = new List<(int index, float weight)>[mesh.vertexCount];
        var nearestSource = Enumerable.Repeat(-1, mesh.vertexCount).ToArray();
        var queue = new Queue<int>();

        for (int i = 0; i < sourceWeights.Length; i++)
        {
            var influences = GetEditorInfluences(sourceWeights[i]).Where(x => x.weight > 0.0001f).ToList();
            NormalizeInfluences(influences);
            var specific = influences.Where(x => specificIndices.Contains(x.index)).ToList();
            var specificSum = specific.Sum(x => x.weight);
            result.WeightBefore += specificSum;
            if (specificSum <= 0.0001f) continue;

            for (int j = 0; j < specific.Count; j++)
                specific[j] = (specific[j].index, specific[j].weight / specificSum);
            profiles[i] = specific;
            nearestSource[i] = i;
            queue.Enqueue(i);
            result.SourceVertices++;
        }

        var adjacency = new List<int>[mesh.vertexCount];
        for (int i = 0; i < adjacency.Length; i++)
            adjacency[i] = new List<int>();
        var triangles = mesh.triangles;
        for (int i = 0; i + 2 < triangles.Length; i += 3)
        {
            AddTopologyEdge(adjacency, triangles[i], triangles[i + 1]);
            AddTopologyEdge(adjacency, triangles[i + 1], triangles[i + 2]);
            AddTopologyEdge(adjacency, triangles[i + 2], triangles[i]);
        }

        while (queue.Count > 0)
        {
            var vertex = queue.Dequeue();
            foreach (var neighbor in adjacency[vertex])
            {
                if (nearestSource[neighbor] >= 0) continue;
                nearestSource[neighbor] = nearestSource[vertex];
                queue.Enqueue(neighbor);
            }
        }

        targetWeight = Mathf.Clamp01(targetWeight);
        var fixedWeights = new BoneWeight[sourceWeights.Length];
        var changed = false;
        for (int i = 0; i < sourceWeights.Length; i++)
        {
            var original = GetEditorInfluences(sourceWeights[i]).Where(x => x.weight > 0.0001f).ToList();
            NormalizeInfluences(original);
            var currentSpecific = original.Where(x => specificIndices.Contains(x.index)).Sum(x => x.weight);
            if (currentSpecific >= targetWeight - 0.0001f)
            {
                fixedWeights[i] = ToBoneWeight(original);
                result.WeightAfter += currentSpecific;
                continue;
            }

            var sourceVertex = nearestSource[i];
            if (sourceVertex < 0 || profiles[sourceVertex] == null)
            {
                fixedWeights[i] = ToBoneWeight(original);
                result.WeightAfter += currentSpecific;
                result.UnreachableVertices++;
                continue;
            }

            var completed = new List<(int index, float weight)>();
            foreach (var influence in profiles[sourceVertex])
                completed.Add((influence.index, influence.weight * targetWeight));

            var retained = original.Where(x => !specificIndices.Contains(x.index)).ToList();
            var retainedSum = retained.Sum(x => x.weight);
            if (retainedSum > 0.0001f)
            {
                foreach (var influence in retained)
                    completed.Add((influence.index, influence.weight / retainedSum * (1f - targetWeight)));
            }
            else if (rootIndex >= 0 && targetWeight < 0.9999f)
            {
                completed.Add((rootIndex, 1f - targetWeight));
            }

            NormalizeInfluences(completed);
            fixedWeights[i] = ToBoneWeight(completed);
            result.WeightAfter += completed.Where(x => specificIndices.Contains(x.index)).Sum(x => x.weight);
            if (currentSpecific <= 0.0001f)
                result.FilledVertices++;
            else
                result.StrengthenedVertices++;
            changed = true;
        }

        if (!changed)
        {
            result.Note = "所有可达顶点已达到目标权重。";
            return result;
        }

        Undo.RecordObject(smr, "Fix BackHair01 Topology Hair Weights");
        var clonedMesh = UnityEngine.Object.Instantiate(mesh);
        clonedMesh.name = mesh.name + "_BackHairTopologyWeight95";
        clonedMesh.boneWeights = fixedWeights;
        smr.sharedMesh = clonedMesh;
        smr.updateWhenOffscreen = true;
        EditorUtility.SetDirty(smr);
        result.Note = "只修改当前 BackHair01 mesh 实例；可用 Ctrl+Z 撤销；raw 导出会原样保留这些权重。";
        return result;
    }

    private static void AddTopologyEdge(List<int>[] adjacency, int a, int b)
    {
        if (a < 0 || b < 0 || a >= adjacency.Length || b >= adjacency.Length || a == b) return;
        adjacency[a].Add(b);
        adjacency[b].Add(a);
    }

    [MenuItem("Tools/Prism/Hair/Force Hair SMR Runtime Update")]

    public static void FixHairSkinnedMeshRendererRuntimeUpdateMenu()
    {
        WriteHairSkinnedMeshRendererRuntimeUpdateFixReport();
    }

    public static void ExportHairWeightReportFromArgs()
    {
        var keyword = GetArg("-hairWeightKeyword") ?? DefaultKeyword;
        var output = GetArg("-hairWeightOutput") ?? DefaultOutputPath;
        StartExport(keyword, output);
    }

    private static void StartExport(string keyword, string outputPath)
    {
        Debug.Log($"[HairWeightDiagnostics] Start keyword='{keyword}', output='{outputPath}', isPlaying={Application.isPlaying}");
        WriteStartupReport(outputPath,
            "Unity Hair Weight Diagnosis\n" +
            "Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n" +
            "Unity: " + Application.unityVersion + "\n" +
            "Keyword: " + keyword + "\n" +
            "IsPlaying: " + Application.isPlaying + "\n" +
            "Status: menu entered. Runtime scene export is starting.\n");

        if (!Application.isPlaying)
        {
            EditorPrefs.SetBool(PendingKey, true);
            EditorPrefs.SetString(KeywordKey, keyword);
            EditorPrefs.SetString(OutputKey, outputPath);
            Debug.Log("[HairWeightDiagnostics] Pending request saved. Entering Play Mode...");
            EditorApplication.EnterPlaymode();
            return;
        }

        BeginRuntimeExport(keyword, outputPath);
    }

    private static void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode)
            return;

        if (!EditorPrefs.GetBool(PendingKey, false))
            return;

        EditorPrefs.SetBool(PendingKey, false);
        BeginRuntimeExport(
            EditorPrefs.GetString(KeywordKey, DefaultKeyword),
            EditorPrefs.GetString(OutputKey, DefaultOutputPath));
    }

    private static void BeginRuntimeExport(string keyword, string outputPath)
    {
        var host = new GameObject("HairWeightDiagnosticsHost");
        UnityEngine.Object.DontDestroyOnLoad(host);
        var runner = host.AddComponent<HairWeightDiagnosticsRunner>();
        runner.StartExport(keyword, outputPath);
    }

    private static IEnumerable<T> FindLoadedSceneComponents<T>() where T : Component
    {
        return Resources.FindObjectsOfTypeAll<T>()
            .Where(x => x != null)
            .Where(x => !EditorUtility.IsPersistent(x))
            .Where(x => x.gameObject != null && x.gameObject.scene.IsValid());
    }

    private static void WriteStartupReport(string outputPath, string content)
    {
        try
        {
            var dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(outputPath, content, Encoding.UTF8);
            Debug.Log("[HairWeightDiagnostics] Startup report written: " + outputPath);
        }
        catch (Exception ex)
        {
            Debug.LogError("[HairWeightDiagnostics] Failed to write startup report: " + ex);
        }
    }

    private static void WriteHairSkinnedMeshRendererRuntimeUpdateFixReport()
    {
        var outputPath = DefaultOutputPath;
        var report = new StringBuilder();
        report.AppendLine("Unity Hair SkinnedMeshRenderer Runtime Update Fix Report");
        report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine("Unity: " + Application.unityVersion);
        report.AppendLine("IsPlaying: " + Application.isPlaying);
        report.AppendLine("ActiveScene: " + SceneManager.GetActiveScene().path);
        report.AppendLine("Mode: 当前场景实例修复；不写回 AssetBundle。");
        report.AppendLine();

        try
        {
            var smrs = FindLoadedSceneComponents<SkinnedMeshRenderer>()
                .Where(smr => smr && smr.sharedMesh && IsHairLikeForEditor(smr))
                .OrderBy(smr => GetTransformPathForEditor(smr.transform))
                .ToList();

            var changed = 0;
            report.AppendLine("Hair SkinnedMeshRenderers: " + smrs.Count);
            report.AppendLine();

            foreach (var smr in smrs)
            {
                var beforeUpdateWhenOffscreen = smr.updateWhenOffscreen;
                var beforeLocalBounds = smr.localBounds;
                var mesh = smr.sharedMesh;
                var meshBounds = mesh ? mesh.bounds : beforeLocalBounds;
                var expandedBounds = beforeLocalBounds;

                if (mesh)
                {
                    expandedBounds = meshBounds;
                    expandedBounds.Expand(Mathf.Max(2f, meshBounds.size.magnitude * 2f));
                }
                else
                {
                    expandedBounds.Expand(2f);
                }

                smr.updateWhenOffscreen = true;
                smr.localBounds = expandedBounds;
                EditorUtility.SetDirty(smr);
                changed++;

                report.AppendLine("==== HAIR SMR UPDATE FIX ====");
                report.AppendLine("Path: " + GetTransformPathForEditor(smr.transform));
                report.AppendLine("Object: " + smr.name);
                report.AppendLine("Mesh: " + (mesh ? mesh.name : "NULL"));
                report.AppendLine("updateWhenOffscreen before: " + beforeUpdateWhenOffscreen);
                report.AppendLine("updateWhenOffscreen after: " + smr.updateWhenOffscreen);
                report.AppendLine("localBounds before: center=" + beforeLocalBounds.center + " size=" + beforeLocalBounds.size);
                report.AppendLine("localBounds after: center=" + smr.localBounds.center + " size=" + smr.localBounds.size);
                report.AppendLine("Bones: " + (smr.bones != null ? smr.bones.Length : 0));
                report.AppendLine("RootBone: " + (smr.rootBone ? smr.rootBone.name : "NULL"));
                report.AppendLine();
            }

            report.AppendLine("==== SUMMARY ====");
            report.AppendLine("Changed hair SkinnedMeshRenderers: " + changed);
            report.AppendLine("结论：已强制头发 SMR 持续更新并扩大 bounds。导出 FBX 前请保持当前场景状态。 ");
            WriteEditorReport(outputPath, report.ToString());
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("ERROR: " + ex);
            WriteEditorReport(outputPath, report.ToString());
            Debug.LogError("[HairWeightDiagnostics] Hair SMR runtime update fix failed: " + ex);
        }
    }

    private sealed class TargetedAccessoryFixResult
    {
        public bool ShouldReport;
        public string Mode = "Skip";
        public string Note = "";
        public string TargetBoneName = "";
        public int AddedTargetBonesToRenderer;
        public int MappedDuplicateHairBones;
        public int AccessoryUtilityBonesTransferred;
        public int NearestHairFallbackVertices;
        public int ChangedVertices;
        public float MovedWeight;
        public float AccessoryUtilityWeightMoved;
        public readonly List<string> MappingLines = new List<string>();
    }

    private static TargetedAccessoryFixResult FixTargetedAccessoryRenderer(SkinnedMeshRenderer smr)
    {
        var objectName = smr ? smr.name : "";
        var meshName = smr && smr.sharedMesh ? smr.sharedMesh.name : "";
        var objectKey = NormalizeAccessoryTargetKey(objectName);
        var meshKey = NormalizeAccessoryTargetKey(meshName);
        var targetKey = !string.IsNullOrEmpty(objectKey) ? objectKey : meshKey;

        if (IsHeadFollowAccessoryTarget(targetKey))
            return ForceAccessoryRendererToHeadBone(smr);

        if (IsHairFollowAccessoryTarget(targetKey))
            return RemapAccessoryDuplicateHairBonesToOriginalHairBones(smr);

        if (targetKey.IndexOf("wingopacity", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return new TargetedAccessoryFixResult
            {
                ShouldReport = true,
                Mode = "Skip unmatched wingopacity-like accessory",
                Note = "发现 wingopacity-like 对象，但对象名未命中精确规则。当前精确规则：wingopacity01 -> Head；wingopacity/wingopacity_1 -> original HAIR_*。ObjectKey=" + objectKey + ", MeshKey=" + meshKey
            };
        }

        return new TargetedAccessoryFixResult();
    }

    private static string NormalizeAccessoryTargetKey(string name)
    {
        if (string.IsNullOrEmpty(name))
            return "";

        var key = name.Trim().ToLowerInvariant();
        key = key.Replace("(clone)", "").Trim();
        var fixedSuffixIndex = key.IndexOf("_targeted", StringComparison.OrdinalIgnoreCase);
        if (fixedSuffixIndex >= 0)
            key = key.Substring(0, fixedSuffixIndex);
        return key;
    }

    private static bool IsHeadFollowAccessoryTarget(string key)
    {
        return key == "headwear" || key == "wingopacity01";
    }

    private static bool IsHairFollowAccessoryTarget(string key)
    {
        return key == "wingopacity" || key == "wingopacity_1";
    }

    private static TargetedAccessoryFixResult ForceAccessoryRendererToHeadBone(SkinnedMeshRenderer smr)
    {
        var result = new TargetedAccessoryFixResult
        {
            ShouldReport = true,
            Mode = "Force all accessory vertices to Head"
        };

        var mesh = smr ? smr.sharedMesh : null;
        if (!mesh)
        {
            result.Note = "没有 mesh。";
            return result;
        }

        var boneWeights = mesh.boneWeights;
        if (boneWeights == null || boneWeights.Length == 0)
        {
            result.Note = "没有 boneWeights。";
            return result;
        }

        var headBone = FindBestHumanBoneForAccessory(smr);
        if (!headBone)
        {
            result.Note = "未找到可用头骨/人体骨。";
            return result;
        }

        result.TargetBoneName = headBone.name;
        var bones = (smr.bones ?? Array.Empty<Transform>()).ToList();
        var bindposes = mesh.bindposes != null ? mesh.bindposes.ToList() : new List<Matrix4x4>();
        var headIndex = EnsureBoneInRenderer(smr, bones, bindposes, headBone, result);

        var fixedWeights = new BoneWeight[boneWeights.Length];
        for (int i = 0; i < boneWeights.Length; i++)
        {
            var before = GetEditorInfluences(boneWeights[i]).Where(x => x.weight > 0.0001f).Sum(x => x.weight);
            result.MovedWeight += before;
            fixedWeights[i] = new BoneWeight
            {
                boneIndex0 = headIndex,
                weight0 = 1f,
                boneIndex1 = 0,
                weight1 = 0f,
                boneIndex2 = 0,
                weight2 = 0f,
                boneIndex3 = 0,
                weight3 = 0f
            };
        }

        smr.bones = bones.ToArray();
        smr.rootBone = headBone;
        smr.updateWhenOffscreen = true;
        var clonedMesh = UnityEngine.Object.Instantiate(mesh);
        clonedMesh.name = mesh.name + "_TargetedHeadFixed";
        clonedMesh.bindposes = bindposes.ToArray();
        clonedMesh.boneWeights = fixedWeights;
        smr.sharedMesh = clonedMesh;
        EditorUtility.SetDirty(smr);

        result.ChangedVertices = boneWeights.Length;
        result.Note = "已将该附件网格全部顶点权重改为跟随头骨；不会覆盖原始 AssetBundle。";
        return result;
    }

    private static TargetedAccessoryFixResult RemapAccessoryDuplicateHairBonesToOriginalHairBones(SkinnedMeshRenderer smr)
    {
        const float hairSourceMinWeightForUtilityTransfer = 0.25f;
        var result = new TargetedAccessoryFixResult
        {
            ShouldReport = true,
            Mode = "Accessory duplicate HAIR_* -> original scene HAIR_* bones; utility weights -> existing HAIR when hair source is meaningful, otherwise Head"
        };

        var mesh = smr ? smr.sharedMesh : null;
        if (!mesh)
        {
            result.Note = "没有 mesh。";
            return result;
        }

        var boneWeights = mesh.boneWeights;
        if (boneWeights == null || boneWeights.Length == 0)
        {
            result.Note = "没有 boneWeights。";
            return result;
        }

        var bones = (smr.bones ?? Array.Empty<Transform>()).ToList();
        var bindposes = mesh.bindposes != null ? mesh.bindposes.ToList() : new List<Matrix4x4>();
        var headBone = FindBestHumanBoneForAccessory(smr);
        var headIndex = -1;
        if (headBone)
        {
            headIndex = EnsureBoneInRenderer(smr, bones, bindposes, headBone, result);
            result.TargetBoneName = headBone.name;
        }
        else
        {
            result.MappingLines.Add("Head -> MISS human head bone; acce/acce_Bow utility weights will be preserved if no Head is available");
        }

        var duplicateToTarget = new Dictionary<int, int>();
        var originalHairTargets = new HashSet<int>();

        for (int i = 0; i < bones.Count; i++)
        {
            var duplicateBone = bones[i];
            if (!duplicateBone || !IsHairNameForEditor(duplicateBone.name))
                continue;

            if (!IsAccessoryPathForEditor(duplicateBone))
            {
                originalHairTargets.Add(i);
                continue;
            }

            var targetBone = FindNonAccessorySceneBoneByName(duplicateBone.name);
            if (!targetBone || targetBone == duplicateBone)
            {
                result.MappingLines.Add(duplicateBone.name + " -> MISS original non-Accessory bone");
                continue;
            }

            var targetIndex = EnsureBoneInRenderer(smr, bones, bindposes, targetBone, result);
            duplicateToTarget[i] = targetIndex;
            originalHairTargets.Add(targetIndex);
            result.MappedDuplicateHairBones++;
            result.MappingLines.Add(duplicateBone.name + " :: " + GetTransformPathForEditor(duplicateBone) + " -> " + GetTransformPathForEditor(targetBone));
        }

        if (originalHairTargets.Count == 0)
        {
            result.Note = "没有找到可用的真实非 Accessory HAIR_* 目标骨。";
            return result;
        }

        var fixedWeights = new BoneWeight[boneWeights.Length];
        for (int i = 0; i < boneWeights.Length; i++)
        {
            var influences = GetEditorInfluences(boneWeights[i])
                .Where(x => x.weight > 0.0001f)
                .ToList();
            NormalizeInfluences(influences);

            var vertexChanged = false;
            for (int j = 0; j < influences.Count; j++)
            {
                var influence = influences[j];
                if (!duplicateToTarget.TryGetValue(influence.index, out var targetIndex))
                    continue;

                result.MovedWeight += influence.weight;
                AddWeightToInfluences(influences, targetIndex, influence.weight);
                influences[j] = (influence.index, 0f);
                vertexChanged = true;
            }

            NormalizeInfluences(influences);

            var utilityWeight = influences
                .Where(x => x.weight > 0.0001f && IsAccessoryUtilityBoneIndex(bones, x.index))
                .Sum(x => x.weight);

            if (utilityWeight > 0.0001f)
            {
                var existingHairTargets = influences
                    .Where(x => x.weight > 0.0001f && originalHairTargets.Contains(x.index))
                    .ToList();
                var existingHairSum = existingHairTargets.Sum(x => x.weight);

                if (existingHairSum >= hairSourceMinWeightForUtilityTransfer)
                {
                    foreach (var target in existingHairTargets)
                        AddWeightToInfluences(influences, target.index, utilityWeight * (target.weight / existingHairSum));
                }
                else if (headIndex >= 0)
                {
                    AddWeightToInfluences(influences, headIndex, utilityWeight);
                }
                else
                {
                    fixedWeights[i] = ToBoneWeight(influences);
                    continue;
                }

                for (int j = 0; j < influences.Count; j++)
                {
                    var influence = influences[j];
                    if (IsAccessoryUtilityBoneIndex(bones, influence.index))
                        influences[j] = (influence.index, 0f);
                }

                result.AccessoryUtilityBonesTransferred++;
                result.AccessoryUtilityWeightMoved += utilityWeight;
                result.MovedWeight += utilityWeight;
                vertexChanged = true;
            }

            if (vertexChanged)
                result.ChangedVertices++;

            NormalizeInfluences(influences);
            fixedWeights[i] = ToBoneWeight(influences);
        }

        if (result.ChangedVertices == 0)
        {
            result.Note = "找到了真实 HAIR_* 目标，但没有可转移的复制 HAIR_* 或 acce/acce_Bow 权重。";
            return result;
        }

        smr.bones = bones.ToArray();
        smr.updateWhenOffscreen = true;
        var clonedMesh = UnityEngine.Object.Instantiate(mesh);
        clonedMesh.name = mesh.name + "_TargetedOriginalHairFixed";
        clonedMesh.bindposes = bindposes.ToArray();
        clonedMesh.boneWeights = fixedWeights;
        smr.sharedMesh = clonedMesh;
        EditorUtility.SetDirty(smr);

        result.Note = "已将 wingopacity 的复制 HAIR_* 权重转到当前场景真实 HAIR_* 头发骨；对 acce/acce_Bow 辅助权重做顶点级分流：已有明确发骨来源的顶点回灌到发骨，否则固定到 Head，避免纯头饰面片拉飞，同时避免发丝面片被 Head 稀释。FBX 中拆出的 wingopacity_1 应继承该 mesh 的混合权重。";
        return result;
    }

    private static void AddWeightToInfluences(List<(int index, float weight)> influences, int targetIndex, float weight)
    {
        if (weight <= 0.0001f)
            return;

        var existingTargetIndex = influences.FindIndex(x => x.index == targetIndex);
        if (existingTargetIndex >= 0)
        {
            var targetInfluence = influences[existingTargetIndex];
            influences[existingTargetIndex] = (targetInfluence.index, targetInfluence.weight + weight);
        }
        else
        {
            influences.Add((targetIndex, weight));
        }
    }

    private static bool IsAccessoryUtilityBoneIndex(List<Transform> bones, int index)
    {
        if (bones == null || index < 0 || index >= bones.Count || !bones[index])
            return false;

        var name = bones[index].name;
        return name.Equals("acce", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("acce_", StringComparison.OrdinalIgnoreCase);
    }

    private static int FindNearestBoneIndexForMeshVertex(SkinnedMeshRenderer smr, List<Transform> bones, int vertexIndex, HashSet<int> candidateBoneIndices)
    {
        var mesh = smr ? smr.sharedMesh : null;
        if (!mesh || bones == null || candidateBoneIndices == null || candidateBoneIndices.Count == 0)
            return -1;

        var vertices = mesh.vertices;
        if (vertices == null || vertexIndex < 0 || vertexIndex >= vertices.Length)
            return -1;

        var vertexWorld = smr.transform.TransformPoint(vertices[vertexIndex]);
        var bestIndex = -1;
        var bestDistance = float.PositiveInfinity;
        foreach (var index in candidateBoneIndices)
        {
            if (index < 0 || index >= bones.Count || !bones[index])
                continue;

            var distance = (bones[index].position - vertexWorld).sqrMagnitude;
            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            bestIndex = index;
        }

        return bestIndex;
    }

    private static int EnsureBoneInRenderer(SkinnedMeshRenderer smr, List<Transform> bones, List<Matrix4x4> bindposes, Transform targetBone, TargetedAccessoryFixResult result)
    {
        var targetIndex = bones.FindIndex(b => b == targetBone);
        if (targetIndex < 0)
        {
            targetIndex = bones.Count;
            bones.Add(targetBone);
            result.AddedTargetBonesToRenderer++;
        }

        while (bindposes.Count < bones.Count)
        {
            var bone = bones[bindposes.Count];
            bindposes.Add(bone ? bone.worldToLocalMatrix * smr.transform.localToWorldMatrix : Matrix4x4.identity);
        }

        return targetIndex;
    }

    private static Transform FindNonAccessorySceneBoneByName(string boneName)
    {
        if (string.IsNullOrEmpty(boneName))
            return null;

        return FindLoadedSceneComponents<Transform>()
            .Where(t => t && t.name.Equals(boneName, StringComparison.OrdinalIgnoreCase) && !IsAccessoryPathForEditor(t))
            .OrderBy(t => GetTransformPathForEditor(t).Length)
            .FirstOrDefault();
    }

    private sealed class AccessoryShadowHairBoneFixResult
    {
        public bool ShouldReport;
        public string Note = "";
        public int MappedShadowBones;
        public int AddedTargetBonesToRenderer;
        public int ChangedVertices;
        public float ShadowHairWeightBefore;
        public float ShadowHairWeightAfter;
        public float OriginalHairWeightBefore;
        public float OriginalHairWeightAfter;
        public readonly List<string> MappingLines = new List<string>();
    }

    private sealed class ShadowHairBoneMapping
    {
        public int ShadowIndex;
        public int TargetIndex;
        public string ShadowName = "";
        public string TargetName = "";
    }

    private static AccessoryShadowHairBoneFixResult FixAccessoryShadowHairBonesToOriginalHairBones(SkinnedMeshRenderer smr)
    {
        var result = new AccessoryShadowHairBoneFixResult();
        var mesh = smr ? smr.sharedMesh : null;
        if (!mesh)
            return result;

        var path = GetTransformPathForEditor(smr.transform);
        if (path.IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) < 0)
            return result;

        var bones = (smr.bones ?? Array.Empty<Transform>()).ToList();
        var boneWeights = mesh.boneWeights;
        if (bones.Count == 0 || boneWeights == null || boneWeights.Length == 0)
            return result;

        var bindposes = mesh.bindposes != null ? mesh.bindposes.ToList() : new List<Matrix4x4>();
        var mappings = new List<ShadowHairBoneMapping>();
        var usedPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < bones.Count; i++)
        {
            var shadowBone = bones[i];
            if (!shadowBone)
                continue;

            if (!TryGetOriginalHairBoneNameFromShadow(shadowBone.name, out var originalName))
                continue;

            var targetBone = FindOriginalHairBoneForShadowAccessory(smr, originalName);
            if (!targetBone)
            {
                result.ShouldReport = true;
                result.MappingLines.Add(shadowBone.name + " -> MISS original " + originalName);
                continue;
            }

            var targetIndex = bones.FindIndex(b => b == targetBone);
            if (targetIndex < 0)
            {
                targetIndex = bones.Count;
                bones.Add(targetBone);
                result.AddedTargetBonesToRenderer++;
            }

            var pairKey = i + "->" + targetIndex;
            if (!usedPairs.Add(pairKey))
                continue;

            mappings.Add(new ShadowHairBoneMapping
            {
                ShadowIndex = i,
                TargetIndex = targetIndex,
                ShadowName = shadowBone.name,
                TargetName = targetBone.name
            });
            result.MappingLines.Add(shadowBone.name + " -> " + targetBone.name + " targetWasInRenderer=" + (targetIndex < i || targetIndex < (smr.bones != null ? smr.bones.Length : 0)));
        }

        if (mappings.Count == 0)
        {
            if (result.ShouldReport)
                result.Note = "发现疑似影子发骨，但没有找到可映射的原始 HAIR_* 骨。";
            return result;
        }

        result.ShouldReport = true;
        result.MappedShadowBones = mappings.Count;

        while (bindposes.Count < bones.Count)
        {
            var bone = bones[bindposes.Count];
            bindposes.Add(bone ? bone.worldToLocalMatrix * smr.transform.localToWorldMatrix : Matrix4x4.identity);
        }

        var shadowToTarget = mappings.ToDictionary(m => m.ShadowIndex, m => m.TargetIndex);
        var targetIndices = mappings.Select(m => m.TargetIndex).ToHashSet();
        var fixedWeights = new BoneWeight[boneWeights.Length];
        var changed = false;

        for (int i = 0; i < boneWeights.Length; i++)
        {
            var influences = GetEditorInfluences(boneWeights[i])
                .Where(x => x.weight > 0.0001f)
                .ToList();
            NormalizeInfluences(influences);

            var vertexChanged = false;
            for (int j = 0; j < influences.Count; j++)
            {
                var influence = influences[j];
                if (!shadowToTarget.TryGetValue(influence.index, out var targetIndex))
                    continue;

                result.ShadowHairWeightBefore += influence.weight;
                result.OriginalHairWeightBefore += influences.Where(x => x.index == targetIndex).Sum(x => x.weight);

                var existingTargetIndex = influences.FindIndex(x => x.index == targetIndex);
                if (existingTargetIndex >= 0)
                {
                    var targetInfluence = influences[existingTargetIndex];
                    influences[existingTargetIndex] = (targetInfluence.index, targetInfluence.weight + influence.weight);
                    influences[j] = (influence.index, 0f);
                }
                else
                {
                    influences[j] = (targetIndex, influence.weight);
                }

                vertexChanged = true;
            }

            if (vertexChanged)
            {
                result.ChangedVertices++;
                changed = true;
            }

            NormalizeInfluences(influences);
            result.ShadowHairWeightAfter += influences.Where(x => shadowToTarget.ContainsKey(x.index)).Sum(x => x.weight);
            result.OriginalHairWeightAfter += influences.Where(x => targetIndices.Contains(x.index)).Sum(x => x.weight);
            fixedWeights[i] = ToBoneWeight(influences);
        }

        if (!changed)
        {
            result.Note = "找到了影子发骨映射，但当前 mesh 顶点没有使用这些影子发骨权重。";
            return result;
        }

        smr.bones = bones.ToArray();
        var clonedMesh = UnityEngine.Object.Instantiate(mesh);
        clonedMesh.name = mesh.name + "_ShadowHairBonesToOriginalFixed";
        clonedMesh.bindposes = bindposes.ToArray();
        clonedMesh.boneWeights = fixedWeights;
        smr.sharedMesh = clonedMesh;
        EditorUtility.SetDirty(smr);
        result.Note = "已生成当前场景 mesh 实例副本：发饰影子 HAIR_*_数字 骨权重已转移到真实 HAIR_* 发丝骨；不会覆盖原始 AssetBundle。";
        return result;
    }

    private static bool TryGetOriginalHairBoneNameFromShadow(string boneName, out string originalName)
    {
        originalName = null;
        if (string.IsNullOrEmpty(boneName))
            return false;
        if (!boneName.StartsWith("HAIR_", StringComparison.OrdinalIgnoreCase))
            return false;

        var lastUnderscore = boneName.LastIndexOf('_');
        if (lastUnderscore <= "HAIR_".Length || lastUnderscore >= boneName.Length - 1)
            return false;

        var suffix = boneName.Substring(lastUnderscore + 1);
        if (!suffix.All(char.IsDigit))
            return false;

        originalName = boneName.Substring(0, lastUnderscore);
        return !string.IsNullOrEmpty(originalName) && !originalName.Equals(boneName, StringComparison.OrdinalIgnoreCase);
    }

    private static Transform FindOriginalHairBoneForShadowAccessory(SkinnedMeshRenderer smr, string originalName)
    {
        var rendererBones = smr.bones ?? Array.Empty<Transform>();
        var fromRenderer = rendererBones
            .Where(b => b && b.name.Equals(originalName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(b => IsAccessoryPathForEditor(b) ? 1 : 0)
            .FirstOrDefault();
        if (fromRenderer)
            return fromRenderer;

        return FindLoadedSceneComponents<Transform>()
            .Where(t => t && t.name.Equals(originalName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => IsAccessoryPathForEditor(t) ? 1 : 0)
            .FirstOrDefault();
    }

    private static bool IsAccessoryPathForEditor(Transform transform)
    {
        if (!transform)
            return false;
        var path = GetTransformPathForEditor(transform);
        return path.IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) >= 0 ||
               path.IndexOf("acce_boneGp", StringComparison.OrdinalIgnoreCase) >= 0 ||
               path.IndexOf("acce_geoGp", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private sealed class AccessoryHumanWeightFixResult
    {
        public bool ShouldReport;
        public string Note = "";
        public string TargetHumanBoneName = "";
        public bool AddedTargetBoneToRenderer;
        public int ChangedVertices;
        public float AcceWeightBefore;
        public float AcceWeightAfter;
        public float HumanBoneWeightBefore;
        public float HumanBoneWeightAfter;
    }

    private static AccessoryHumanWeightFixResult FixAccessoryAcceWeightsToHumanBone(SkinnedMeshRenderer smr, float acceMaxWeight)
    {
        var result = new AccessoryHumanWeightFixResult();
        var mesh = smr.sharedMesh;
        if (!mesh)
            return result;

        var bones = (smr.bones ?? Array.Empty<Transform>()).ToList();
        var boneWeights = mesh.boneWeights;
        if (bones.Count == 0 || boneWeights == null || boneWeights.Length == 0)
            return result;

        var acceIndex = bones.FindIndex(b => b && b.name == "acce");
        if (acceIndex < 0)
            return result;

        result.ShouldReport = true;

        var targetBone = FindBestHumanBoneForAccessory(smr);
        if (!targetBone)
        {
            result.Note = "未找到可用人体目标骨：需要场景里存在 頭/Head/首/Neck/上半身/Spine 等骨骼。";
            return result;
        }

        result.TargetHumanBoneName = targetBone.name;
        var targetIndex = bones.FindIndex(b => b == targetBone);
        var bindposes = mesh.bindposes != null ? mesh.bindposes.ToList() : new List<Matrix4x4>();
        if (targetIndex < 0)
        {
            targetIndex = bones.Count;
            bones.Add(targetBone);
            while (bindposes.Count < targetIndex)
                bindposes.Add(Matrix4x4.identity);
            bindposes.Add(targetBone.worldToLocalMatrix * smr.transform.localToWorldMatrix);
            smr.bones = bones.ToArray();
            result.AddedTargetBoneToRenderer = true;
        }

        while (bindposes.Count < bones.Count)
        {
            var bone = bones[bindposes.Count];
            bindposes.Add(bone ? bone.worldToLocalMatrix * smr.transform.localToWorldMatrix : Matrix4x4.identity);
        }

        var fixedWeights = new BoneWeight[boneWeights.Length];
        var changed = false;
        var maxAcce = Mathf.Clamp01(acceMaxWeight);

        for (int i = 0; i < boneWeights.Length; i++)
        {
            var influences = GetEditorInfluences(boneWeights[i])
                .Where(x => x.weight > 0.0001f)
                .ToList();
            NormalizeInfluences(influences);

            var acceWeight = influences.Where(x => x.index == acceIndex).Sum(x => x.weight);
            var humanWeight = influences.Where(x => x.index == targetIndex).Sum(x => x.weight);
            result.AcceWeightBefore += acceWeight;
            result.HumanBoneWeightBefore += humanWeight;

            if (acceWeight > maxAcce + 0.0001f)
            {
                var transfer = acceWeight - maxAcce;
                var acceInfluenceIndex = influences.FindIndex(x => x.index == acceIndex);
                var targetInfluenceIndex = influences.FindIndex(x => x.index == targetIndex);

                if (acceInfluenceIndex >= 0)
                {
                    var acceInfluence = influences[acceInfluenceIndex];
                    influences[acceInfluenceIndex] = (acceInfluence.index, maxAcce);
                }

                if (targetInfluenceIndex >= 0)
                {
                    var targetInfluence = influences[targetInfluenceIndex];
                    influences[targetInfluenceIndex] = (targetInfluence.index, targetInfluence.weight + transfer);
                }
                else
                {
                    influences.Add((targetIndex, transfer));
                }

                result.ChangedVertices++;
                changed = true;
            }

            NormalizeInfluences(influences);
            result.AcceWeightAfter += influences.Where(x => x.index == acceIndex).Sum(x => x.weight);
            result.HumanBoneWeightAfter += influences.Where(x => x.index == targetIndex).Sum(x => x.weight);
            fixedWeights[i] = ToBoneWeight(influences);
        }

        if (!changed)
        {
            result.Note = "没有发现需要转移的 acce 权重。";
            return result;
        }

        var clonedMesh = UnityEngine.Object.Instantiate(mesh);
        clonedMesh.name = mesh.name + "_AcceToHumanWeightFixed";
        clonedMesh.bindposes = bindposes.ToArray();
        clonedMesh.boneWeights = fixedWeights;
        smr.sharedMesh = clonedMesh;
        EditorUtility.SetDirty(smr);
        result.Note = "已生成当前场景 mesh 实例副本：acce 权重已转移到人体稳定骨；不会覆盖原始 AssetBundle。";
        return result;
    }

    private static Transform FindBestHumanBoneForAccessory(SkinnedMeshRenderer smr)
    {
        var bones = smr.bones ?? Array.Empty<Transform>();
        var fromRenderer = bones.Where(IsNotAccessoryPathForHumanTarget).FirstOrDefault(IsPreferredHeadBoneForAccessory)
            ?? bones.Where(IsNotAccessoryPathForHumanTarget).FirstOrDefault(IsSecondaryHumanBoneForAccessory);
        if (fromRenderer)
            return fromRenderer;

        return FindLoadedSceneComponents<Transform>().Where(IsNotAccessoryPathForHumanTarget).FirstOrDefault(IsPreferredHeadBoneForAccessory)
            ?? FindLoadedSceneComponents<Transform>().Where(IsNotAccessoryPathForHumanTarget).FirstOrDefault(IsSecondaryHumanBoneForAccessory);
    }

    private static bool IsNotAccessoryPathForHumanTarget(Transform transform)
    {
        if (!transform)
            return false;

        var path = GetTransformPathForEditor(transform);
        return path.IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) < 0 &&
               path.IndexOf("acce_geoGp", StringComparison.OrdinalIgnoreCase) < 0;
    }

    private static bool IsPreferredHeadBoneForAccessory(Transform transform)
    {
        if (!transform)
            return false;

        var name = transform.name;
        return name == "頭" ||
               name == "頭部" ||
               name.Equals("Head", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("mixamorig:Head", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Bip001 Head", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("J_Head", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("head", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSecondaryHumanBoneForAccessory(Transform transform)
    {
        if (!transform)
            return false;

        var name = transform.name;
        return name == "首" || name == "上半身" || name == "上半身2" ||
               name.Equals("Neck", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("mixamorig:Neck", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Spine", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Spine1", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Spine2", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("mixamorig:Spine", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("mixamorig:Spine1", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("mixamorig:Spine2", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class WeightFixResult
    {
        public bool ShouldReport;
        public string Mode = "Skip";
        public string Note = "";
        public int ChangedVertices;
        public int SkippedOnlyRootVertices;
        public int DominantHairBoneStrengthenedVertices;
        public float DominantHairBoneWeightBefore;
        public float DominantHairBoneWeightAfter;
        public float RootWeightBefore;
        public float RootWeightAfter;
        public float ChildHairWeightBefore;
        public float ChildHairWeightAfter;
    }

    private static WeightFixResult FixHairWeightsForRenderer(SkinnedMeshRenderer smr, float hairRootMaxWeight, float accessoryRootMaxWeight, float dominantHairBoneMinWeight)
    {
        var result = new WeightFixResult();
        var mesh = smr.sharedMesh;
        if (!mesh)
            return result;

        var boneWeights = mesh.boneWeights;
        var bones = smr.bones ?? Array.Empty<Transform>();
        if (boneWeights == null || boneWeights.Length == 0 || bones.Length == 0)
            return result;

        var boneNames = bones.Select(b => b ? b.name : "").ToArray();
        var hairRootIndex = Array.FindIndex(boneNames, name => name == "HAIR");
        var accessoryRootIndex = Array.FindIndex(boneNames, name => name == "acce");
        var childHairIndices = Enumerable.Range(0, boneNames.Length)
            .Where(i => IsHairNameForEditor(boneNames[i]) && boneNames[i] != "HAIR" && !boneNames[i].EndsWith("end", StringComparison.OrdinalIgnoreCase))
            .ToHashSet();

        var isHairRenderer = IsHairLikeForEditor(smr) && hairRootIndex >= 0 && childHairIndices.Count > 0;
        var isAccessoryRenderer = GetTransformPathForEditor(smr.transform).IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                  accessoryRootIndex >= 0 && childHairIndices.Count > 0;

        if (!isHairRenderer && !isAccessoryRenderer)
            return result;

        var rootIndex = isAccessoryRenderer ? accessoryRootIndex : hairRootIndex;
        var rootMaxWeight = isAccessoryRenderer ? accessoryRootMaxWeight : hairRootMaxWeight;
        result.ShouldReport = true;
        result.Mode = isAccessoryRenderer ? "Accessory acce -> dominant existing HAIR_*" : "Hair HAIR -> dominant existing HAIR_*";

        var fixedWeights = new BoneWeight[boneWeights.Length];
        var changed = false;

        for (int i = 0; i < boneWeights.Length; i++)
        {
            var influences = GetEditorInfluences(boneWeights[i])
                .Where(x => x.weight > 0.0001f)
                .ToList();
            NormalizeInfluences(influences);

            var rootWeight = influences.Where(x => x.index == rootIndex).Sum(x => x.weight);
            var childWeight = influences.Where(x => childHairIndices.Contains(x.index)).Sum(x => x.weight);

            result.RootWeightBefore += rootWeight;
            result.ChildHairWeightBefore += childWeight;

            if (childWeight <= 0.0001f)
            {
                if (rootWeight > rootMaxWeight)
                    result.SkippedOnlyRootVertices++;

                var fallbackHairBoneIndex = FindNearestChildHairBoneIndex(smr, i, childHairIndices);
                if (fallbackHairBoneIndex >= 0 && rootWeight > 0.0001f)
                {
                    var fallbackRootWeight = Mathf.Clamp01(rootMaxWeight);
                    var fallbackDominantWeight = Mathf.Max(Mathf.Clamp01(dominantHairBoneMinWeight), 1f - fallbackRootWeight);
                    fallbackRootWeight = 1f - fallbackDominantWeight;

                    var fallbackInfluences = new List<(int index, float weight)>
                    {
                        (fallbackHairBoneIndex, fallbackDominantWeight)
                    };

                    if (fallbackRootWeight > 0.0001f && rootIndex >= 0)
                        fallbackInfluences.Add((rootIndex, fallbackRootWeight));

                    NormalizeInfluences(fallbackInfluences);
                    result.RootWeightAfter += fallbackInfluences.Where(x => x.index == rootIndex).Sum(x => x.weight);
                    result.ChildHairWeightAfter += fallbackInfluences.Where(x => childHairIndices.Contains(x.index)).Sum(x => x.weight);
                    result.DominantHairBoneWeightAfter += fallbackInfluences.Where(x => x.index == fallbackHairBoneIndex).Sum(x => x.weight);
                    result.DominantHairBoneStrengthenedVertices++;
                    result.ChangedVertices++;
                    fixedWeights[i] = ToBoneWeight(fallbackInfluences);
                    changed = true;
                    continue;
                }

                result.RootWeightAfter += rootWeight;
                result.ChildHairWeightAfter += childWeight;
                fixedWeights[i] = ToBoneWeight(influences);
                continue;
            }

            var dominant = influences
                .Where(x => childHairIndices.Contains(x.index))
                .OrderByDescending(x => x.weight)
                .First();
            var dominantBefore = dominant.weight;
            result.DominantHairBoneWeightBefore += dominantBefore;

            var targetWeight = Mathf.Clamp01(dominantHairBoneMinWeight);
            var desiredIncrease = Math.Max(0f, targetWeight - dominantBefore);
            if (desiredIncrease > 0.0001f)
            {
                var donorWeight = influences.Where(x => x.index != dominant.index).Sum(x => x.weight);
                var take = Math.Min(desiredIncrease, donorWeight);
                if (take > 0.0001f)
                {
                    for (int j = 0; j < influences.Count; j++)
                    {
                        var item = influences[j];
                        if (item.index == dominant.index)
                        {
                            influences[j] = (item.index, item.weight + take);
                            continue;
                        }

                        var reduced = item.weight - take * (item.weight / donorWeight);
                        influences[j] = (item.index, Math.Max(0f, reduced));
                    }

                    result.DominantHairBoneStrengthenedVertices++;
                    result.ChangedVertices++;
                    changed = true;
                }
            }

            NormalizeInfluences(influences);

            rootWeight = influences.Where(x => x.index == rootIndex).Sum(x => x.weight);
            if (rootWeight > rootMaxWeight)
            {
                var dominantIndex = influences.FindIndex(x => x.index == dominant.index);
                var rootInfluenceIndex = influences.FindIndex(x => x.index == rootIndex);
                if (dominantIndex >= 0 && rootInfluenceIndex >= 0)
                {
                    var excess = rootWeight - rootMaxWeight;
                    var rootInfluence = influences[rootInfluenceIndex];
                    var dominantInfluence = influences[dominantIndex];
                    influences[rootInfluenceIndex] = (rootInfluence.index, rootInfluence.weight - excess);
                    influences[dominantIndex] = (dominantInfluence.index, dominantInfluence.weight + excess);
                    result.ChangedVertices++;
                    changed = true;
                }
            }

            NormalizeInfluences(influences);
            var afterRoot = influences.Where(x => x.index == rootIndex).Sum(x => x.weight);
            var afterChild = influences.Where(x => childHairIndices.Contains(x.index)).Sum(x => x.weight);
            var dominantAfter = influences.Where(x => x.index == dominant.index).Sum(x => x.weight);
            result.RootWeightAfter += afterRoot;
            result.ChildHairWeightAfter += afterChild;
            result.DominantHairBoneWeightAfter += dominantAfter;
            fixedWeights[i] = ToBoneWeight(influences);
        }

        if (!changed)
        {
            result.Note = "没有可安全增强的顶点：可能已经足够强，或顶点只有根骨权重、没有具体 HAIR_* 子骨权重。";
            return result;
        }

        var clonedMesh = UnityEngine.Object.Instantiate(mesh);
        clonedMesh.name = mesh.name + "_HairDominantWeightFixed";
        clonedMesh.boneWeights = fixedWeights;
        smr.sharedMesh = clonedMesh;
        EditorUtility.SetDirty(smr);
        result.Note = "已生成当前场景 mesh 实例副本：已有具体 HAIR_* 权重的顶点会提升主发骨；只有根骨权重的顶点会按世界坐标绑定到最近的具体 HAIR_* 发骨；不会覆盖原始 AssetBundle。";
        return result;
    }

    private static int FindNearestChildHairBoneIndex(SkinnedMeshRenderer smr, int vertexIndex, HashSet<int> childHairIndices)
    {
        var mesh = smr ? smr.sharedMesh : null;
        var bones = smr ? smr.bones : null;
        if (!mesh || bones == null || vertexIndex < 0 || vertexIndex >= mesh.vertexCount || childHairIndices == null || childHairIndices.Count == 0)
            return -1;

        var vertices = mesh.vertices;
        if (vertices == null || vertexIndex >= vertices.Length)
            return -1;

        var vertexWorld = smr.transform.TransformPoint(vertices[vertexIndex]);
        var bestIndex = -1;
        var bestDistance = float.PositiveInfinity;

        foreach (var index in childHairIndices)
        {
            if (index < 0 || index >= bones.Length || !bones[index])
                continue;

            var distance = (bones[index].position - vertexWorld).sqrMagnitude;
            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            bestIndex = index;
        }

        return bestIndex;
    }

    private static void NormalizeInfluences(List<(int index, float weight)> influences)
    {
        for (int i = influences.Count - 1; i >= 0; i--)
        {
            if (influences[i].weight <= 0.0001f)
                influences.RemoveAt(i);
        }

        var sum = influences.Sum(x => x.weight);
        if (sum <= 0.0001f)
            return;

        for (int i = 0; i < influences.Count; i++)
        {
            var item = influences[i];
            influences[i] = (item.index, item.weight / sum);
        }

        influences.Sort((a, b) => b.weight.CompareTo(a.weight));
        if (influences.Count > 4)
        {
            influences.RemoveRange(4, influences.Count - 4);
            var trimmedSum = influences.Sum(x => x.weight);
            if (trimmedSum > 0.0001f)
            {
                for (int i = 0; i < influences.Count; i++)
                {
                    var item = influences[i];
                    influences[i] = (item.index, item.weight / trimmedSum);
                }
            }
        }
    }

    private static BoneWeight ToBoneWeight(List<(int index, float weight)> influences)
    {
        NormalizeInfluences(influences);
        while (influences.Count < 4)
            influences.Add((0, 0f));

        return new BoneWeight
        {
            boneIndex0 = influences[0].index,
            weight0 = influences[0].weight,
            boneIndex1 = influences[1].index,
            weight1 = influences[1].weight,
            boneIndex2 = influences[2].index,
            weight2 = influences[2].weight,
            boneIndex3 = influences[3].index,
            weight3 = influences[3].weight,
        };
    }

    private static void AppendEditorSmrReport(StringBuilder report, SkinnedMeshRenderer smr)
    {
        var mesh = smr.sharedMesh;
        var bones = smr.bones ?? Array.Empty<Transform>();
        var boneWeights = mesh ? mesh.boneWeights : Array.Empty<BoneWeight>();
        var bindposes = mesh ? mesh.bindposes : Array.Empty<Matrix4x4>();
        var boneNames = bones.Select(b => b ? b.name : "<null>").ToArray();
        var hairBoneIndices = Enumerable.Range(0, boneNames.Length).Where(i => IsHairNameForEditor(boneNames[i])).ToHashSet();

        report.AppendLine("==== SMR ====");
        report.AppendLine("Path: " + GetTransformPathForEditor(smr.transform));
        report.AppendLine("Object: " + smr.name);
        report.AppendLine("Mesh: " + (mesh ? mesh.name : "NULL"));
        report.AppendLine($"Vertices: {(mesh ? mesh.vertexCount : 0)}");
        report.AppendLine($"Bones: {bones.Length}, Bindposes: {bindposes.Length}, BoneWeights: {boneWeights.Length}, RootBone: {(smr.rootBone ? smr.rootBone.name : "NULL")}");
        report.AppendLine("Hair score: " + ScoreHairRendererForEditor(smr));
        report.AppendLine("Hair-like bones in SMR.bones: " + hairBoneIndices.Count);
        foreach (var index in hairBoneIndices.OrderBy(i => i).Take(80))
            report.AppendLine($"  [{index}] {boneNames[index]}");

        if (mesh == null || boneWeights.Length == 0)
        {
            report.AppendLine("Weight status: NO_BONE_WEIGHTS");
            report.AppendLine();
            return;
        }

        var vertexCount = mesh.vertexCount;
        var weightedVertices = 0;
        var hairWeightedVertices = 0;
        var totalWeight = 0f;
        var hairWeight = 0f;
        var perBoneWeight = new Dictionary<int, float>();
        var perBoneVertexCount = new Dictionary<int, int>();
        var samples = new List<string>();

        for (int i = 0; i < Math.Min(vertexCount, boneWeights.Length); i++)
        {
            var influences = GetEditorInfluences(boneWeights[i]).Where(x => x.weight > 0.0001f).ToList();
            if (influences.Count > 0)
                weightedVertices++;

            var hasHairWeight = false;
            foreach (var influence in influences)
            {
                totalWeight += influence.weight;
                AddEditor(perBoneWeight, influence.index, influence.weight);
                AddEditor(perBoneVertexCount, influence.index, 1);
                if (hairBoneIndices.Contains(influence.index))
                {
                    hasHairWeight = true;
                    hairWeight += influence.weight;
                }
            }

            if (hasHairWeight)
                hairWeightedVertices++;

            if (samples.Count < 24 && (hasHairWeight || IsHairLikeForEditor(smr)))
                samples.Add(DescribeEditorVertexWeight(i, influences, boneNames));
        }

        report.AppendLine($"Weighted vertices: {weightedVertices}/{vertexCount}");
        report.AppendLine($"Vertices with HAIR_* weight: {hairWeightedVertices}/{vertexCount}");
        report.AppendLine($"Total weight sum: {totalWeight:0.###}");
        report.AppendLine($"HAIR_* weight sum: {hairWeight:0.###}");
        report.AppendLine("Top bones by accumulated weight:");
        foreach (var item in perBoneWeight.OrderByDescending(kv => kv.Value).Take(32))
        {
            var name = item.Key >= 0 && item.Key < boneNames.Length ? boneNames[item.Key] : "<out-of-range>";
            perBoneVertexCount.TryGetValue(item.Key, out var count);
            report.AppendLine($"  [{item.Key}] {name} weightSum={item.Value:0.###} vertexHits={count}");
        }
        report.AppendLine("Sample vertex weights:");
        foreach (var sample in samples)
            report.AppendLine("  " + sample);
        report.AppendLine();
    }

    private sealed class DetailedBoneSkinningStats
    {
        public int BoneIndex;
        public string BoneName = "";
        public int HitVertices;
        public int DominantVertices;
        public int LowWeightVertices;
        public int MidWeightVertices;
        public int HighWeightVertices;
        public float WeightSum;
        public float MaxWeight;
        public float MinWeight = float.PositiveInfinity;
        public float RootDistanceSum;
        public float MinRootDistance = float.PositiveInfinity;
        public float MaxRootDistance;
        public bool HasBounds;
        public Bounds WorldBounds;
        public readonly List<DetailedVertexSkinningSample> StrongSamples = new List<DetailedVertexSkinningSample>();
        public readonly List<DetailedVertexSkinningSample> NearRootSamples = new List<DetailedVertexSkinningSample>();
    }

    private sealed class DetailedVertexSkinningSample
    {
        public int VertexIndex;
        public Vector3 WorldPosition;
        public float Weight;
        public float RootDistance;
        public string Influences = "";
    }

    private static bool ShouldWriteDetailedHairSkinningReport(SkinnedMeshRenderer smr)
    {
        if (!smr || !smr.sharedMesh)
            return false;

        var bones = smr.bones ?? Array.Empty<Transform>();
        var hasHairBone = bones.Any(b => b && IsHairNameForEditor(b.name));
        return hasHairBone || IsHairLikeForEditor(smr) || GetTransformPathForEditor(smr.transform).IndexOf("Accessory", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static void AppendDetailedHairSkinningReport(StringBuilder report, SkinnedMeshRenderer smr)
    {
        var mesh = smr.sharedMesh;
        var bones = smr.bones ?? Array.Empty<Transform>();
        var boneWeights = mesh ? mesh.boneWeights : Array.Empty<BoneWeight>();
        var vertices = mesh ? mesh.vertices : Array.Empty<Vector3>();
        var boneNames = bones.Select(b => b ? b.name : "<null>").ToArray();
        var hairBoneIndices = Enumerable.Range(0, boneNames.Length)
            .Where(i => IsHairNameForEditor(boneNames[i]))
            .ToHashSet();
        var specificHairBoneIndices = hairBoneIndices
            .Where(i => boneNames[i] != "HAIR" && !boneNames[i].EndsWith("end", StringComparison.OrdinalIgnoreCase))
            .ToHashSet();
        var rootReference = FindHairRootReference(smr, bones, boneNames);
        var statsByBone = specificHairBoneIndices.ToDictionary(
            i => i,
            i => new DetailedBoneSkinningStats { BoneIndex = i, BoneName = boneNames[i] });
        var dominantPairCounts = new Dictionary<string, int>();
        var onlyRootVertices = 0;
        var specificHairWeightedVertices = 0;
        var maxVertex = Math.Min(vertices.Length, boneWeights.Length);

        for (int i = 0; i < maxVertex; i++)
        {
            var influences = GetEditorInfluences(boneWeights[i])
                .Where(x => x.weight > 0.0001f)
                .OrderByDescending(x => x.weight)
                .ToList();
            if (influences.Count == 0)
                continue;

            var world = smr.transform.TransformPoint(vertices[i]);
            var rootDistance = (world - rootReference).magnitude;
            var specificInfluences = influences.Where(x => specificHairBoneIndices.Contains(x.index)).ToList();
            var hasSpecificHair = specificInfluences.Count > 0;
            var hasOnlyHairRoot = !hasSpecificHair && influences.Any(x => x.index >= 0 && x.index < boneNames.Length && boneNames[x.index] == "HAIR");

            if (hasOnlyHairRoot)
                onlyRootVertices++;
            if (hasSpecificHair)
                specificHairWeightedVertices++;

            var dominantSpecific = specificInfluences.OrderByDescending(x => x.weight).FirstOrDefault();
            var dominantSpecificIndex = hasSpecificHair ? dominantSpecific.index : -1;
            if (dominantSpecificIndex >= 0)
            {
                var pair = boneNames[dominantSpecificIndex] + " <= " + DescribeDominantDonor(influences, dominantSpecificIndex, boneNames);
                AddEditor(dominantPairCounts, pair, 1);
            }

            foreach (var influence in specificInfluences)
            {
                if (!statsByBone.TryGetValue(influence.index, out var stats))
                    continue;

                RecordDetailedSkinningSample(stats, i, world, rootDistance, influence.weight, influences, boneNames, dominantSpecificIndex == influence.index);
            }
        }

        report.AppendLine("==== DETAILED HAIR SKINNING ====");
        report.AppendLine("Path: " + GetTransformPathForEditor(smr.transform));
        report.AppendLine("Object: " + smr.name);
        report.AppendLine("Mesh: " + (mesh ? mesh.name : "NULL"));
        report.AppendLine("Mesh appears modified by previous fix: " + IsPreviouslyFixedHairMeshName(mesh ? mesh.name : ""));
        report.AppendLine($"Vertices: {(mesh ? mesh.vertexCount : 0)}, BoneWeights: {boneWeights.Length}, Bones: {bones.Length}, RootBone: {(smr.rootBone ? smr.rootBone.name : "NULL")}");
        report.AppendLine("Root reference for near-root risk: " + rootReference.ToString("F4"));
        report.AppendLine("Specific HAIR_* bones: " + specificHairBoneIndices.Count);
        report.AppendLine("Vertices with specific HAIR_* weight: " + specificHairWeightedVertices + "/" + (mesh ? mesh.vertexCount : 0));
        report.AppendLine("Vertices with only HAIR root and no specific HAIR_*: " + onlyRootVertices);
        report.AppendLine();

        report.AppendLine("Top specific HAIR_* bones by accumulated real weight:");
        foreach (var stats in statsByBone.Values.Where(s => s.HitVertices > 0).OrderByDescending(s => s.WeightSum).Take(48))
            AppendDetailedBoneSkinningStats(report, stats);

        report.AppendLine("Dominant specific hair bone source mix, top pairs:");
        foreach (var pair in dominantPairCounts.OrderByDescending(kv => kv.Value).Take(32))
            report.AppendLine("  " + pair.Key + " vertices=" + pair.Value);
        report.AppendLine();
    }

    private static void AppendAccessorySkinningWeightReport(StringBuilder report, SkinnedMeshRenderer smr)
    {
        var mesh = smr.sharedMesh;
        var bones = smr.bones ?? Array.Empty<Transform>();
        var boneWeights = mesh ? mesh.boneWeights : Array.Empty<BoneWeight>();
        var boneNames = bones.Select(b => b ? b.name : "<null>").ToArray();
        var bindposes = mesh ? mesh.bindposes : Array.Empty<Matrix4x4>();
        var perBoneWeight = new Dictionary<int, float>();
        var perBoneVertexCount = new Dictionary<int, int>();
        var sampleLines = new List<string>();
        var shadowHairBones = new List<string>();
        var originalHairBones = new List<string>();
        var hasAcceBone = false;
        var hasHeadBone = false;

        for (int i = 0; i < boneNames.Length; i++)
        {
            var name = boneNames[i];
            if (name == "acce")
                hasAcceBone = true;
            if (name == "Head" || name == "頭" || name.Equals("head", StringComparison.OrdinalIgnoreCase))
                hasHeadBone = true;
            if (TryGetOriginalHairBoneNameFromShadow(name, out var originalName))
                shadowHairBones.Add($"[{i}] {name} -> {originalName}");
            else if (IsHairNameForEditor(name))
                originalHairBones.Add($"[{i}] {name}");
        }

        var maxVertex = mesh ? Math.Min(mesh.vertexCount, boneWeights.Length) : 0;
        for (int i = 0; i < maxVertex; i++)
        {
            var influences = GetEditorInfluences(boneWeights[i])
                .Where(x => x.weight > 0.0001f)
                .OrderByDescending(x => x.weight)
                .ToList();
            if (influences.Count == 0)
                continue;

            foreach (var influence in influences)
            {
                AddEditor(perBoneWeight, influence.index, influence.weight);
                AddEditor(perBoneVertexCount, influence.index, 1);
            }

            if (sampleLines.Count < 32)
                sampleLines.Add(DescribeEditorVertexWeight(i, influences, boneNames));
        }

        report.AppendLine("==== ACCESSORY SMR ====");
        report.AppendLine("Path: " + GetTransformPathForEditor(smr.transform));
        report.AppendLine("Object: " + smr.name);
        report.AppendLine("Mesh: " + (mesh ? mesh.name : "NULL"));
        report.AppendLine($"Vertices: {(mesh ? mesh.vertexCount : 0)}, BoneWeights: {boneWeights.Length}, Bones: {bones.Length}, Bindposes: {bindposes.Length}, RootBone: {(smr.rootBone ? smr.rootBone.name : "NULL")}");
        report.AppendLine("Has acce bone: " + hasAcceBone);
        report.AppendLine("Has Head/頭 bone: " + hasHeadBone);
        report.AppendLine("Original HAIR_* bones in renderer: " + originalHairBones.Count);
        foreach (var line in originalHairBones.Take(80))
            report.AppendLine("  " + line);
        report.AppendLine("Shadow HAIR_*_number bones in renderer: " + shadowHairBones.Count);
        foreach (var line in shadowHairBones.Take(80))
            report.AppendLine("  " + line);

        report.AppendLine("All renderer bones:");
        for (int i = 0; i < boneNames.Length; i++)
            report.AppendLine($"  [{i}] {boneNames[i]} path={(bones[i] ? GetTransformPathForEditor(bones[i]) : "<null>")}");

        report.AppendLine("Submesh/material weight mix:");
        if (mesh && mesh.subMeshCount > 0)
        {
            var materials = smr.sharedMaterials ?? Array.Empty<Material>();
            for (int subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
            {
                var triangles = mesh.GetTriangles(subMesh);
                var vertexSet = new HashSet<int>();
                foreach (var vertexIndex in triangles)
                    if (vertexIndex >= 0 && vertexIndex < maxVertex)
                        vertexSet.Add(vertexIndex);

                var headWeight = 0f;
                var hairWeight = 0f;
                var acceWeight = 0f;
                var otherWeight = 0f;
                foreach (var vertexIndex in vertexSet)
                {
                    foreach (var influence in GetEditorInfluences(boneWeights[vertexIndex]).Where(x => x.weight > 0.0001f))
                    {
                        var boneName = influence.index >= 0 && influence.index < boneNames.Length ? boneNames[influence.index] : "";
                        if (boneName == "Head" || boneName == "頭" || boneName.Equals("head", StringComparison.OrdinalIgnoreCase))
                            headWeight += influence.weight;
                        else if (IsHairNameForEditor(boneName))
                            hairWeight += influence.weight;
                        else if (boneName.Equals("acce", StringComparison.OrdinalIgnoreCase) || boneName.StartsWith("acce_", StringComparison.OrdinalIgnoreCase))
                            acceWeight += influence.weight;
                        else
                            otherWeight += influence.weight;
                    }
                }

                var materialName = subMesh < materials.Length && materials[subMesh] ? materials[subMesh].name : "<none>";
                report.AppendLine($"  submesh[{subMesh}] material={materialName} triangles={triangles.Length / 3} vertices={vertexSet.Count} Head={headWeight:0.###} HAIR={hairWeight:0.###} acce={acceWeight:0.###} other={otherWeight:0.###}");
            }
        }
        else
        {
            report.AppendLine("  <no submesh>");
        }

        report.AppendLine("Top bones by accumulated vertex weight:");
        foreach (var item in perBoneWeight.OrderByDescending(kv => kv.Value).Take(48))
        {
            var name = item.Key >= 0 && item.Key < boneNames.Length ? boneNames[item.Key] : "<out-of-range>";
            perBoneVertexCount.TryGetValue(item.Key, out var count);
            report.AppendLine($"  [{item.Key}] {name} weightSum={item.Value:0.###} vertexHits={count}");
        }

        report.AppendLine("Sample vertex weights:");
        foreach (var line in sampleLines)
            report.AppendLine("  " + line);
        report.AppendLine();
    }

    private static Vector3 FindHairRootReference(SkinnedMeshRenderer smr, Transform[] bones, string[] boneNames)
    {
        var hairRootIndex = Array.FindIndex(boneNames, name => name == "HAIR");
        if (hairRootIndex >= 0 && hairRootIndex < bones.Length && bones[hairRootIndex])
            return bones[hairRootIndex].position;
        if (smr.rootBone)
            return smr.rootBone.position;
        return smr.transform.position;
    }

    private static void RecordDetailedSkinningSample(
        DetailedBoneSkinningStats stats,
        int vertexIndex,
        Vector3 worldPosition,
        float rootDistance,
        float weight,
        List<(int index, float weight)> influences,
        string[] boneNames,
        bool isDominant)
    {
        stats.HitVertices++;
        if (isDominant)
            stats.DominantVertices++;
        if (weight < 0.25f)
            stats.LowWeightVertices++;
        else if (weight < 0.65f)
            stats.MidWeightVertices++;
        else
            stats.HighWeightVertices++;

        stats.WeightSum += weight;
        stats.MaxWeight = Math.Max(stats.MaxWeight, weight);
        stats.MinWeight = Math.Min(stats.MinWeight, weight);
        stats.RootDistanceSum += rootDistance;
        stats.MinRootDistance = Math.Min(stats.MinRootDistance, rootDistance);
        stats.MaxRootDistance = Math.Max(stats.MaxRootDistance, rootDistance);

        if (!stats.HasBounds)
        {
            stats.WorldBounds = new Bounds(worldPosition, Vector3.zero);
            stats.HasBounds = true;
        }
        else
        {
            stats.WorldBounds.Encapsulate(worldPosition);
        }

        var sample = new DetailedVertexSkinningSample
        {
            VertexIndex = vertexIndex,
            WorldPosition = worldPosition,
            Weight = weight,
            RootDistance = rootDistance,
            Influences = DescribeInfluenceList(influences, boneNames)
        };
        AddBestSamples(stats.StrongSamples, sample, 8, (a, b) => b.Weight.CompareTo(a.Weight));
        AddBestSamples(stats.NearRootSamples, sample, 8, (a, b) => a.RootDistance.CompareTo(b.RootDistance));
    }

    private static void AppendDetailedBoneSkinningStats(StringBuilder report, DetailedBoneSkinningStats stats)
    {
        var avgWeight = stats.HitVertices > 0 ? stats.WeightSum / stats.HitVertices : 0f;
        var avgRootDistance = stats.HitVertices > 0 ? stats.RootDistanceSum / stats.HitVertices : 0f;
        report.AppendLine($"  [{stats.BoneIndex}] {stats.BoneName}");
        report.AppendLine($"    hitVertices={stats.HitVertices} dominantVertices={stats.DominantVertices} weightSum={stats.WeightSum:0.###} avg={avgWeight:0.###} min={stats.MinWeight:0.###} max={stats.MaxWeight:0.###}");
        report.AppendLine($"    bins: low(<0.25)={stats.LowWeightVertices} mid(0.25-0.65)={stats.MidWeightVertices} high(>=0.65)={stats.HighWeightVertices}");
        report.AppendLine($"    rootDistance: min={stats.MinRootDistance:0.###} avg={avgRootDistance:0.###} max={stats.MaxRootDistance:0.###}");
        if (stats.HasBounds)
            report.AppendLine("    worldBounds: center=" + stats.WorldBounds.center.ToString("F4") + " size=" + stats.WorldBounds.size.ToString("F4"));
        report.AppendLine("    strongest samples:");
        foreach (var sample in stats.StrongSamples)
            report.AppendLine("      " + DescribeDetailedSample(sample));
        report.AppendLine("    nearest-to-root samples:");
        foreach (var sample in stats.NearRootSamples)
            report.AppendLine("      " + DescribeDetailedSample(sample));
    }

    private static void AddBestSamples(List<DetailedVertexSkinningSample> samples, DetailedVertexSkinningSample sample, int limit, Comparison<DetailedVertexSkinningSample> comparison)
    {
        samples.Add(sample);
        samples.Sort(comparison);
        if (samples.Count > limit)
            samples.RemoveRange(limit, samples.Count - limit);
    }

    private static string DescribeDetailedSample(DetailedVertexSkinningSample sample)
    {
        return $"v{sample.VertexIndex} weight={sample.Weight:0.###} rootDist={sample.RootDistance:0.###} world={sample.WorldPosition.ToString("F4")} :: {sample.Influences}";
    }

    private static string DescribeInfluenceList(List<(int index, float weight)> influences, string[] boneNames)
    {
        return string.Join(", ", influences.OrderByDescending(x => x.weight).Select(x =>
        {
            var name = x.index >= 0 && x.index < boneNames.Length ? boneNames[x.index] : "<out-of-range>";
            return name + ":" + x.weight.ToString("0.###");
        }));
    }

    private static string DescribeDominantDonor(List<(int index, float weight)> influences, int dominantIndex, string[] boneNames)
    {
        return string.Join(" + ", influences.Where(x => x.index != dominantIndex).OrderByDescending(x => x.weight).Take(3).Select(x =>
        {
            var name = x.index >= 0 && x.index < boneNames.Length ? boneNames[x.index] : "<out-of-range>";
            return name + ":" + x.weight.ToString("0.###");
        }));
    }

    private static bool IsPreviouslyFixedHairMeshName(string meshName)
    {
        if (string.IsNullOrEmpty(meshName))
            return false;
        return meshName.IndexOf("_HairDominantWeightFixed", StringComparison.OrdinalIgnoreCase) >= 0 ||
               meshName.IndexOf("_AcceToHumanWeightFixed", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static IEnumerable<(int index, float weight)> GetEditorInfluences(BoneWeight bw)
    {
        yield return (bw.boneIndex0, bw.weight0);
        yield return (bw.boneIndex1, bw.weight1);
        yield return (bw.boneIndex2, bw.weight2);
        yield return (bw.boneIndex3, bw.weight3);
    }

    private static string DescribeEditorVertexWeight(int index, List<(int index, float weight)> influences, string[] boneNames)
    {
        var parts = influences.OrderByDescending(x => x.weight).Select(x =>
        {
            var name = x.index >= 0 && x.index < boneNames.Length ? boneNames[x.index] : "<out-of-range>";
            return $"{name}:{x.weight:0.###}";
        });
        return $"v{index}: " + string.Join(", ", parts);
    }

    private static int ScoreHairRendererForEditor(SkinnedMeshRenderer smr)
    {
        var score = 0;
        if (IsHairLikeForEditor(smr)) score += 100;
        if (smr.sharedMesh && IsHairNameForEditor(smr.sharedMesh.name)) score += 50;
        if (smr.rootBone && IsHairNameForEditor(smr.rootBone.name)) score += 20;
        if (smr.bones != null) score += smr.bones.Count(b => b && IsHairNameForEditor(b.name));
        return score;
    }

    private static bool IsHairLikeForEditor(Component component)
    {
        if (component == null) return false;
        var names = new List<string> { component.name, GetTransformPathForEditor(component.transform) };
        if (component is SkinnedMeshRenderer smr && smr.sharedMesh)
            names.Add(smr.sharedMesh.name);
        if (component is MeshFilter mf && mf.sharedMesh)
            names.Add(mf.sharedMesh.name);
        return names.Any(IsHairNameForEditor);
    }

    private static bool IsHairNameForEditor(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return name.IndexOf("hair", StringComparison.OrdinalIgnoreCase) >= 0 ||
               name.IndexOf("HAIR_", StringComparison.OrdinalIgnoreCase) >= 0 ||
               name.IndexOf("BackHair", StringComparison.OrdinalIgnoreCase) >= 0 ||
               name.IndexOf("backHair", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static string GetTransformPathForEditor(Transform transform)
    {
        if (transform == null) return "<null>";
        var stack = new Stack<string>();
        var current = transform;
        while (current != null)
        {
            stack.Push(current.name);
            current = current.parent;
        }
        return string.Join("/", stack);
    }

    private static void AddEditor(Dictionary<int, float> map, int key, float value)
    {
        if (map.TryGetValue(key, out var current)) map[key] = current + value;
        else map[key] = value;
    }

    private static void AddEditor(Dictionary<int, int> map, int key, int value)
    {
        if (map.TryGetValue(key, out var current)) map[key] = current + value;
        else map[key] = value;
    }

    private static void AddEditor(Dictionary<string, int> map, string key, int value)
    {
        if (map.TryGetValue(key, out var current)) map[key] = current + value;
        else map[key] = value;
    }

    private static void WriteEditorReport(string outputPath, string content)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(outputPath, content, Encoding.UTF8);
        Debug.Log("[HairWeightDiagnostics] Current scene report written: " + outputPath);
        EditorUtility.DisplayDialog("Hair Weight Report", "Report written:\n" + outputPath, "OK");
        EditorUtility.RevealInFinder(outputPath);
    }

    private static string GetArg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    private sealed class HairWeightDiagnosticsRunner : MonoBehaviour
    {
        private readonly StringBuilder _report = new StringBuilder();

        public void StartExport(string keyword, string outputPath)
        {
            StartCoroutine(ExportCoroutine(keyword, outputPath));
        }

        private IEnumerator ExportCoroutine(string keyword, string outputPath)
        {
            _report.Length = 0;
            _report.AppendLine("Unity Hair Weight Diagnosis");
            _report.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            _report.AppendLine("Keyword: " + keyword);
            _report.AppendLine();

            var bundleManager = gameObject.AddComponent<BundleManager>();
            var db = gameObject.AddComponent<CharacterDatabase>();
            db.indexPath = Path.Combine(Application.streamingAssetsPath, "prism_asset_index.json");
            db.LoadIndex();

            var entry = db.GetGameScenes().FirstOrDefault(e => EntryMatches(e, keyword));
            if (entry == null)
            {
                WriteAndExit(outputPath, "Scene entry not found: " + keyword, 1);
                yield break;
            }

            _report.AppendLine("Entry bundle: " + entry.BundleName);
            _report.AppendLine("Entry names: " + DescribeEntry(entry));
            _report.AppendLine();

            var bundle = bundleManager.LoadWithDeps(entry.BundleName);
            if (bundle == null)
            {
                WriteAndExit(outputPath, "Bundle not found: " + entry.BundleName, 1);
                yield break;
            }

            var scenePaths = bundle.GetAllScenePaths();
            if (scenePaths == null || scenePaths.Length == 0)
            {
                InspectLoadedBundles(bundleManager);
                WriteAndExit(outputPath, null, 0);
                yield break;
            }

            var scenePath = scenePaths[0];
            _report.AppendLine("Scene path: " + scenePath);
            _report.AppendLine();

            AsyncOperation op = null;
            string sceneLoadName = null;
            foreach (var candidate in GetSceneLoadCandidates(scenePath))
            {
                op = SceneManager.LoadSceneAsync(candidate, LoadSceneMode.Additive);
                if (op != null)
                {
                    sceneLoadName = candidate;
                    break;
                }
            }

            if (op == null)
            {
                WriteAndExit(outputPath, "LoadSceneAsync returned null for: " + scenePath, 1);
                yield break;
            }

            var start = Time.realtimeSinceStartup;
            while (!op.isDone)
            {
                if (Time.realtimeSinceStartup - start > 120f)
                {
                    WriteAndExit(outputPath, "Timed out loading scene: " + scenePath, 1);
                    yield break;
                }
                yield return null;
            }

            yield return null;
            yield return null;

            var scene = SceneManager.GetSceneByName(sceneLoadName);
            if (!scene.IsValid())
                scene = SceneManager.GetSceneByPath(scenePath);
            if (!scene.IsValid())
                scene = SceneManager.GetSceneByName(Path.GetFileNameWithoutExtension(scenePath));

            if (!scene.IsValid() || !scene.isLoaded)
            {
                WriteAndExit(outputPath, "Loaded scene handle invalid: " + scenePath, 1);
                yield break;
            }

            InspectScene(scene);
            WriteAndExit(outputPath, null, 0);
        }

        private void InspectScene(Scene scene)
        {
            var roots = scene.GetRootGameObjects();
            var smrs = roots.SelectMany(root => root.GetComponentsInChildren<SkinnedMeshRenderer>(true)).ToList();
            var meshFilters = roots.SelectMany(root => root.GetComponentsInChildren<MeshFilter>(true)).ToList();

            _report.AppendLine("Scene: " + scene.name);
            _report.AppendLine("SkinnedMeshRenderers: " + smrs.Count);
            _report.AppendLine("MeshFilters: " + meshFilters.Count);
            _report.AppendLine();

            foreach (var smr in smrs.OrderByDescending(ScoreHairRenderer).ThenBy(s => GetPath(s.transform)))
                AppendSmrReport(smr);

            _report.AppendLine("==== MeshFilter hair-like objects (no skin weights here) ====");
            foreach (var mf in meshFilters.Where(IsHairLike).OrderBy(m => GetPath(m.transform)))
            {
                var mesh = mf.sharedMesh;
                _report.AppendLine($"MF {GetPath(mf.transform)} mesh={(mesh ? mesh.name : "NULL")} verts={(mesh ? mesh.vertexCount : 0)}");
            }
        }

        private void InspectLoadedBundles(BundleManager bundleManager)
        {
            _report.AppendLine("No scene paths. Inspecting loaded bundle assets.");
            foreach (var bundle in bundleManager.LoadedBundles)
            {
                if (bundle == null) continue;
                _report.AppendLine("Bundle: " + bundle.name);
                foreach (var assetName in bundle.GetAllAssetNames())
                {
                    if (assetName.IndexOf("hair", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    _report.AppendLine("  hair asset: " + assetName);
                }
            }
        }

        private void AppendSmrReport(SkinnedMeshRenderer smr)
        {
            var mesh = smr.sharedMesh;
            var bones = smr.bones ?? Array.Empty<Transform>();
            var boneWeights = mesh ? mesh.boneWeights : Array.Empty<BoneWeight>();
            var bindposes = mesh ? mesh.bindposes : Array.Empty<Matrix4x4>();
            var boneNames = bones.Select(b => b ? b.name : "<null>").ToArray();
            var hairBoneIndices = Enumerable.Range(0, boneNames.Length).Where(i => IsHairName(boneNames[i])).ToHashSet();

            _report.AppendLine("==== SMR ====");
            _report.AppendLine("Path: " + GetPath(smr.transform));
            _report.AppendLine("Object: " + smr.name);
            _report.AppendLine("Mesh: " + (mesh ? mesh.name : "NULL"));
            _report.AppendLine($"Vertices: {(mesh ? mesh.vertexCount : 0)}");
            _report.AppendLine($"Bones: {bones.Length}, Bindposes: {bindposes.Length}, BoneWeights: {boneWeights.Length}, RootBone: {(smr.rootBone ? smr.rootBone.name : "NULL")}");
            _report.AppendLine("Hair score: " + ScoreHairRenderer(smr));

            AppendBoneList("Hair-like bones in SMR.bones", boneNames, hairBoneIndices);

            if (mesh == null || boneWeights.Length == 0)
            {
                _report.AppendLine("Weight status: NO_BONE_WEIGHTS");
                _report.AppendLine();
                return;
            }

            var vertexCount = mesh.vertexCount;
            var weightedVertices = 0;
            var hairWeightedVertices = 0;
            var totalWeight = 0f;
            var hairWeight = 0f;
            var perBoneWeight = new Dictionary<int, float>();
            var perBoneVertexCount = new Dictionary<int, int>();
            var sampleLines = new List<string>();

            for (int i = 0; i < Math.Min(vertexCount, boneWeights.Length); i++)
            {
                var bw = boneWeights[i];
                var influences = GetInfluences(bw).Where(x => x.weight > 0.0001f).ToList();
                if (influences.Count > 0)
                    weightedVertices++;

                var vertexHasHairWeight = false;
                foreach (var influence in influences)
                {
                    totalWeight += influence.weight;
                    Add(perBoneWeight, influence.index, influence.weight);
                    Add(perBoneVertexCount, influence.index, 1);

                    if (hairBoneIndices.Contains(influence.index))
                    {
                        vertexHasHairWeight = true;
                        hairWeight += influence.weight;
                    }
                }

                if (vertexHasHairWeight)
                    hairWeightedVertices++;

                if (sampleLines.Count < 24 && (vertexHasHairWeight || IsHairLike(smr)))
                    sampleLines.Add(DescribeVertexWeight(i, influences, boneNames));
            }

            _report.AppendLine($"Weighted vertices: {weightedVertices}/{vertexCount}");
            _report.AppendLine($"Vertices with HAIR_* weight: {hairWeightedVertices}/{vertexCount}");
            _report.AppendLine($"Total weight sum: {totalWeight:0.###}");
            _report.AppendLine($"HAIR_* weight sum: {hairWeight:0.###}");
            _report.AppendLine("Top bones by accumulated weight:");
            foreach (var item in perBoneWeight.OrderByDescending(kv => kv.Value).Take(32))
            {
                var name = item.Key >= 0 && item.Key < boneNames.Length ? boneNames[item.Key] : "<out-of-range>";
                perBoneVertexCount.TryGetValue(item.Key, out var count);
                _report.AppendLine($"  [{item.Key}] {name} weightSum={item.Value:0.###} vertexHits={count}");
            }

            _report.AppendLine("Sample vertex weights:");
            foreach (var line in sampleLines)
                _report.AppendLine("  " + line);
            _report.AppendLine();
        }

        private void AppendBoneList(string title, string[] boneNames, HashSet<int> indices)
        {
            _report.AppendLine(title + ": " + indices.Count);
            foreach (var index in indices.OrderBy(i => i).Take(80))
                _report.AppendLine($"  [{index}] {boneNames[index]}");
        }

        private static IEnumerable<(int index, float weight)> GetInfluences(BoneWeight bw)
        {
            yield return (bw.boneIndex0, bw.weight0);
            yield return (bw.boneIndex1, bw.weight1);
            yield return (bw.boneIndex2, bw.weight2);
            yield return (bw.boneIndex3, bw.weight3);
        }

        private static string DescribeVertexWeight(int index, List<(int index, float weight)> influences, string[] boneNames)
        {
            var parts = influences
                .OrderByDescending(x => x.weight)
                .Select(x =>
                {
                    var name = x.index >= 0 && x.index < boneNames.Length ? boneNames[x.index] : "<out-of-range>";
                    return $"{name}:{x.weight:0.###}";
                });
            return $"v{index}: " + string.Join(", ", parts);
        }

        private static int ScoreHairRenderer(SkinnedMeshRenderer smr)
        {
            var score = 0;
            if (IsHairLike(smr)) score += 100;
            if (smr.sharedMesh && IsHairName(smr.sharedMesh.name)) score += 50;
            if (smr.rootBone && IsHairName(smr.rootBone.name)) score += 20;
            if (smr.bones != null) score += smr.bones.Count(b => b && IsHairName(b.name));
            return score;
        }

        private static bool IsHairLike(Component component)
        {
            if (component == null) return false;
            var names = new List<string> { component.name, GetPath(component.transform) };
            switch (component)
            {
                case SkinnedMeshRenderer smr when smr.sharedMesh:
                    names.Add(smr.sharedMesh.name);
                    break;
                case MeshFilter mf when mf.sharedMesh:
                    names.Add(mf.sharedMesh.name);
                    break;
            }
            return names.Any(IsHairName);
        }

        private static bool IsHairName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("hair", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("HAIR_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("BackHair", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("backHair", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void Add(Dictionary<int, float> map, int key, float value)
        {
            if (map.TryGetValue(key, out var current)) map[key] = current + value;
            else map[key] = value;
        }

        private static void Add(Dictionary<int, int> map, int key, int value)
        {
            if (map.TryGetValue(key, out var current)) map[key] = current + value;
            else map[key] = value;
        }

        private static string GetPath(Transform transform)
        {
            if (transform == null) return "<null>";
            var stack = new Stack<string>();
            var current = transform;
            while (current != null)
            {
                stack.Push(current.name);
                current = current.parent;
            }
            return string.Join("/", stack);
        }

        private static bool EntryMatches(CharacterDatabase.BundleEntry entry, string keyword)
        {
            if (entry == null || string.IsNullOrEmpty(keyword)) return false;
            if (!string.IsNullOrEmpty(entry.file) && entry.file.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (entry.containers != null && entry.containers.Any(x => !string.IsNullOrEmpty(x) && x.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0))
                return true;
            if (entry.assets != null && entry.assets.Any(x => !string.IsNullOrEmpty(x?.name) && x.name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0))
                return true;
            return false;
        }

        private static string DescribeEntry(CharacterDatabase.BundleEntry entry)
        {
            if (entry == null) return "";
            var containers = entry.containers != null ? string.Join(",", entry.containers.Take(6)) : "";
            var assets = entry.assets != null ? string.Join(",", entry.assets.Where(a => a != null).Select(a => a.name).Take(6)) : "";
            return $"containers=[{containers}] assets=[{assets}]";
        }

        private static string[] GetSceneLoadCandidates(string scenePath)
        {
            var fileName = Path.GetFileName(scenePath);
            var noExt = Path.GetFileNameWithoutExtension(scenePath);
            return new[] { scenePath, fileName, noExt }
                .Where(x => !string.IsNullOrEmpty(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private void WriteAndExit(string outputPath, string error, int exitCode)
        {
            var wroteReport = false;

            if (!string.IsNullOrEmpty(error))
            {
                _report.AppendLine();
                _report.AppendLine("ERROR: " + error);
                Debug.LogError("[HairWeightDiagnostics] " + error);
            }

            try
            {
                var dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(outputPath, _report.ToString(), Encoding.UTF8);
                wroteReport = true;
                Debug.Log("[HairWeightDiagnostics] Report written: " + outputPath);
            }
            catch (Exception ex)
            {
                Debug.LogError("[HairWeightDiagnostics] Failed to write report: " + ex);
                exitCode = 1;
            }

            if (Application.isBatchMode)
            {
                EditorApplication.Exit(exitCode);
                return;
            }

            if (EditorApplication.isPlaying)
                EditorApplication.ExitPlaymode();

            if (wroteReport)
            {
                EditorUtility.DisplayDialog(
                    exitCode == 0 ? "Hair Weight Report" : "Hair Weight Report Failed",
                    (exitCode == 0 ? "Report written:" : "Report written with error:") + "\n" + outputPath,
                    "OK");
                EditorUtility.RevealInFinder(outputPath);
            }
            else
            {
                EditorUtility.DisplayDialog("Hair Weight Report Failed", "Failed to write report. Check Console for [HairWeightDiagnostics].", "OK");
            }
        }
    }
}
