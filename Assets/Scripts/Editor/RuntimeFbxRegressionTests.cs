using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class RuntimeFbxRegressionTests
{
    const string DefaultHairBundle = "QF7QEF376O67RC5Y7BYMGWOVYA";
    const string FuysosAnimationBundle = "QMBZICCZPBSFEOK47R2ASUXF64";

    public static void InspectFuysosIk()
    {
        var managerObject = new GameObject("RuntimeFbxFuysosIkBundleManager");
        var manager = managerObject.AddComponent<BundleManager>();
        var bundle = manager.LoadWithDeps(FuysosAnimationBundle);
        if (bundle == null)
        {
            Finish(false, "019_fuysos.anim bundle could not be loaded");
            return;
        }

        var clip = bundle.LoadAllAssets<AnimationClip>()
            .FirstOrDefault(x => x != null &&
                                 x.name.Equals("019_FuySOS", StringComparison.OrdinalIgnoreCase));
        if (clip == null)
        {
            Finish(false, "019_FuySOS clip was not found");
            return;
        }

        var bindings = AnimationUtility.GetCurveBindings(clip);
        var ikBindings = bindings
            .Where(binding =>
                (binding.path + " " + binding.propertyName + " " + binding.type?.FullName)
                .IndexOf("ik", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (binding.path + " " + binding.propertyName)
                .IndexOf("foot", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (binding.path + " " + binding.propertyName)
                .IndexOf("toe", StringComparison.OrdinalIgnoreCase) >= 0)
            .Select(binding =>
                $"{binding.path}|{binding.type?.FullName}|{binding.propertyName}")
            .ToArray();
        var events = AnimationUtility.GetAnimationEvents(clip);

        Debug.Log(
            $"[FuysosIK] clip={clip.name}, humanMotion={clip.humanMotion}, " +
            $"hasMotionCurves={clip.hasMotionCurves}, hasRootCurves={clip.hasRootCurves}, " +
            $"hasGenericRootTransform={clip.hasGenericRootTransform}, bindings={bindings.Length}, " +
            $"ikOrFootBindings={ikBindings.Length}, events={events.Length}");
        foreach (var binding in ikBindings.Take(160))
            Debug.Log("[FuysosIK] binding " + binding);
        foreach (var animationEvent in events)
            Debug.Log(
                $"[FuysosIK] event t={animationEvent.time:0.###} " +
                $"fn={animationEvent.functionName} str={animationEvent.stringParameter}");

        Finish(true,
            $"clip={clip.name}, ikOrFootBindings={ikBindings.Length}, events={events.Length}");
    }

    [MenuItem("Tools/Prism/Diagnostics/Validate Runtime FBX Hair Weights")]
    public static void ValidateRuntimeHairWeights()
    {
        var managerObject = new GameObject("RuntimeFbxRegressionBundleManager");
        var manager = managerObject.AddComponent<BundleManager>();
        var bundle = manager.LoadWithDeps(GetArg("-hairBundle") ?? DefaultHairBundle);
        if (bundle == null)
        {
            Finish(false, "hair bundle could not be loaded");
            return;
        }

        var prefab = bundle.LoadAllAssets<GameObject>()
            .FirstOrDefault(x => x != null &&
                                 x.name.IndexOf("M_Hair_", StringComparison.OrdinalIgnoreCase) >= 0);
        if (prefab == null)
        {
            Finish(false, "hair prefab was not found");
            return;
        }

        var unreadable = prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(x => x != null && x.sharedMesh != null && !x.sharedMesh.isReadable)
            .ToArray();
        if (unreadable.Length == 0)
        {
            Finish(false, "test prefab has no non-readable skinned meshes");
            return;
        }

        var failures = 0;
        foreach (var smr in unreadable)
        {
            try
            {
                var mesh = smr.sharedMesh;
                var counts = mesh.GetBonesPerVertex();
                var weights = mesh.GetAllBoneWeights();
                var valid = counts.Length == mesh.vertexCount && weights.Length > 0;
                if (!valid)
                    failures++;
                Debug.Log(
                    $"[RuntimeFbxRegression] {smr.name}/{mesh.name}: readable={mesh.isReadable}, " +
                    $"vertices={mesh.vertexCount}, counts={counts.Length}, weights={weights.Length}, valid={valid}");
            }
            catch (Exception ex)
            {
                failures++;
                Debug.LogError($"[RuntimeFbxRegression] {smr.name}: {ex}");
            }
        }

        Finish(failures == 0,
            $"nonReadableMeshes={unreadable.Length}, failures={failures}");
    }

    static string GetArg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    static void Finish(bool success, string detail)
    {
        Debug.Log($"[RuntimeFbxRegression] result={(success ? "PASS" : "FAIL")}, {detail}");
        if (Application.isBatchMode)
            EditorApplication.Exit(success ? 0 : 1);
    }
}
