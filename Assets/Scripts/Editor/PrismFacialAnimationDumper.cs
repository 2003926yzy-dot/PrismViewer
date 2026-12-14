using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class PrismFacialAnimationDumper
{
    const string DefaultBundleRoot = @"F:\1bundle_sorted\01_unity_bundle_fixed";
    const string DefaultBundle = "3GS4J3VRSRMBXWXUO2TSOW6XWU";
    const string OutputPath =
        @"C:\Users\Akuuus\Desktop\PrismViewer_logs\facial_animation_dump.txt";

    public static void DumpBatch()
    {
        var args = Environment.GetCommandLineArgs();
        var bundleRoot = ReadArg(args, "-prismBundleRoot") ?? DefaultBundleRoot;
        var bundleName = ReadArg(args, "-prismFaceBundle") ?? DefaultBundle;
        var bundlePath = Path.Combine(bundleRoot, bundleName);
        var report = new StringBuilder(128 * 1024);
        report.AppendLine("PRISM facial animation dump");
        report.AppendLine("bundle=" + bundlePath);
        var candidatePaths = new[]
        {
            "EYE_L", "EYE_R", "CHIN", "CHIN/MOUTH", "EYE_BROW_L", "EYE_BROW_R",
            "Head/EYE_L", "Head/EYE_R", "Head/CHIN", "Head/CHIN/MOUTH",
            "Head/EYE_BROW_L", "Head/EYE_BROW_R",
            "face_boneGp/Head/EYE_L", "face_boneGp/Head/EYE_R",
            "face_boneGp/Head/CHIN", "face_boneGp/Head/CHIN/MOUTH",
            "face_boneGp/Head/EYE_BROW_L", "face_boneGp/Head/EYE_BROW_R",
            "M_Head_18_fbx/face_boneGp/Head/EYE_L",
            "M_Head_18_fbx/face_boneGp/Head/EYE_R",
            "M_Head_18_fbx/face_boneGp/Head/CHIN",
            "M_Head_18_fbx/face_boneGp/Head/CHIN/MOUTH",
            "M_Head_18_fbx/face_boneGp/Head/EYE_BROW_L",
            "M_Head_18_fbx/face_boneGp/Head/EYE_BROW_R",
        };
        foreach (var path in candidatePaths)
            report.AppendLine($"pathHash={unchecked((uint)Animator.StringToHash(path))} '{path}'");

        AssetBundle bundle = null;
        try
        {
            bundle = AssetBundle.LoadFromFile(bundlePath);
            if (bundle == null)
                throw new InvalidOperationException("AssetBundle.LoadFromFile returned null");

            var clips = bundle.LoadAllAssets<AnimationClip>()
                .Where(c => c != null)
                .OrderBy(c => c.name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            report.AppendLine("clips=" + clips.Length);

            foreach (var clip in clips)
            {
                report.AppendLine();
                report.AppendLine($"==== {clip.name} ====");
                report.AppendLine(
                    $"length={clip.length:R} frameRate={clip.frameRate:R} " +
                    $"legacy={clip.legacy} humanMotion={clip.humanMotion} empty={clip.empty}");

                foreach (var binding in AnimationUtility.GetCurveBindings(clip)
                             .OrderBy(b => b.path, StringComparer.OrdinalIgnoreCase)
                             .ThenBy(b => b.propertyName, StringComparer.OrdinalIgnoreCase))
                {
                    var curve = AnimationUtility.GetEditorCurve(clip, binding);
                    var keys = curve == null
                        ? "<null>"
                        : string.Join(", ", curve.keys.Select(k =>
                            $"{k.time:R}:{k.value:R}"));
                    report.AppendLine(
                        $"curve path='{binding.path}' type={binding.type?.FullName} " +
                        $"property='{binding.propertyName}' keys=[{keys}]");
                }

                foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip)
                             .OrderBy(b => b.path, StringComparer.OrdinalIgnoreCase)
                             .ThenBy(b => b.propertyName, StringComparer.OrdinalIgnoreCase))
                {
                    var keys = AnimationUtility.GetObjectReferenceCurve(clip, binding);
                    report.AppendLine(
                        $"object path='{binding.path}' type={binding.type?.FullName} " +
                        $"property='{binding.propertyName}' keys=[" +
                        string.Join(", ", keys.Select(k =>
                            $"{k.time:R}:{(k.value != null ? k.value.name : "<null>")}")) +
                        "]");
                }

                foreach (var evt in AnimationUtility.GetAnimationEvents(clip))
                    report.AppendLine(
                        $"event time={evt.time:R} function='{evt.functionName}' " +
                        $"string='{evt.stringParameter}' int={evt.intParameter} float={evt.floatParameter:R}");
            }
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("ERROR: " + ex);
            Debug.LogException(ex);
        }
        finally
        {
            if (bundle != null)
                bundle.Unload(true);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(OutputPath) ?? ".");
        File.WriteAllText(OutputPath, report.ToString(), Encoding.UTF8);
        Debug.Log("[PrismFacialAnimationDumper] wrote " + OutputPath);
    }

    static string ReadArg(string[] args, string name)
    {
        for (var i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }
}
