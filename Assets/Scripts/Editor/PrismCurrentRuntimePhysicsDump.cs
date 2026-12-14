using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class PrismCurrentRuntimePhysicsDump
{
    [MenuItem("Tools/Prism/Diagnostics/Dump Current Runtime Physics")]
    public static void DumpCurrentRuntimePhysics()
    {
        var root = GameObject.Find("CharacterModel");
        if (root == null)
        {
            var fallbackSpring = UnityEngine.Object.FindFirstObjectByType<SimpleSpringBonePhysics>(FindObjectsInactive.Include);
            root = fallbackSpring != null ? fallbackSpring.gameObject : null;
        }

        if (root == null)
        {
            Debug.LogWarning("[PrismCurrentRuntimePhysicsDump] CharacterModel not found.");
            return;
        }

        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "prism_current_runtime_physics.txt");

        using var writer = new StreamWriter(path, false, System.Text.Encoding.UTF8);
        writer.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Prism current runtime physics");
        writer.WriteLine($"root={GetPath(root.transform)}");
        writer.WriteLine($"activeInHierarchy={root.activeInHierarchy}");
        writer.WriteLine();

        var spring = root.GetComponent<SimpleSpringBonePhysics>();
        if (spring == null)
        {
            writer.WriteLine("SimpleSpringBonePhysics=<missing>");
        }
        else
        {
            writer.WriteLine("SimpleSpringBonePhysics");
            writer.WriteLine($"segments={spring.SegmentCount}");
            writer.WriteLine($"colliders={spring.CollisionProxyCount}, original={spring.OriginalCollisionProxyCount}, magica={spring.MagicaCollisionProxyCount}, magicaBodyParams={spring.RestoredMagicaBodyParamApplications}");
            writer.WriteLine($"hair stiffness={spring.hairStiffness:0.####}, damping={spring.hairDamping:0.####}, gravity={spring.hairGravity:0.####}");
            writer.WriteLine($"skirt stiffness={spring.skirtStiffness:0.####}, damping={spring.skirtDamping:0.####}, gravity={spring.skirtGravity:0.####}");
            writer.WriteLine($"simulationRate={spring.simulationRate:0.####}, maxSubSteps={spring.maxSubSteps}, collisionIterations={spring.collisionIterations}");
            writer.WriteLine($"radiusScale={spring.collisionRadiusScale:0.####}, hairRadiusScale={spring.hairCollisionRadiusScale:0.####}, hairParticleRadius={spring.hairParticleRadius:0.####}, skirtParticleRadius={spring.skirtParticleRadius:0.####}");
            writer.WriteLine($"response hair={spring.hairCollisionResponse:0.####}, skirt={spring.skirtCollisionResponse:0.####}, absorption={spring.collisionVelocityAbsorption:0.####}, feedback={spring.collisionFeedbackBlend:0.####}/{spring.collisionFeedbackDecay:0.####}");
            writer.WriteLine($"fallbackColliders={spring.useEstimatedFallbackColliders}, restoredMagicaProfiles={spring.useRestoredMagicaProfiles}, neutralMagicaBodyParams={spring.applyNeutralMagicaBodyParams}, combineSwayColliders={spring.combineSwayStringAndSharedColliders}");
            writer.WriteLine();

            WriteSection(writer, "Sway segment tuning", spring.DescribeSwaySegmentTuning(240));
            WriteSection(writer, "Magica category bindings", spring.DescribeMagicaCategoryBindings(240));
            WriteSection(writer, "Collision proxies", spring.DescribeCollisionProxies(240));
        }

        writer.WriteLine();
        DumpComponents(root, writer);
        DumpRenderers(root, writer);
        DumpAnimators(root, writer);

        Debug.Log("[PrismCurrentRuntimePhysicsDump] Wrote " + path);
        EditorUtility.RevealInFinder(path);
    }

    static void WriteSection(StreamWriter writer, string title, System.Collections.Generic.IEnumerable<string> lines)
    {
        writer.WriteLine(title);
        var count = 0;
        foreach (var line in lines ?? Enumerable.Empty<string>())
        {
            writer.WriteLine("  " + line);
            count++;
        }
        if (count == 0)
            writer.WriteLine("  <none>");
        writer.WriteLine();
    }

    static void DumpComponents(GameObject root, StreamWriter writer)
    {
        writer.WriteLine("Runtime cloth/collider components");
        var rows = root.GetComponentsInChildren<Component>(true)
            .Where(c => c != null)
            .Select(c => new { component = c, type = c.GetType().FullName ?? c.GetType().Name })
            .Where(v =>
                v.type.IndexOf("Magica", StringComparison.OrdinalIgnoreCase) >= 0 ||
                v.type.IndexOf("Sway", StringComparison.OrdinalIgnoreCase) >= 0 ||
                v.type.IndexOf("Collider", StringComparison.OrdinalIgnoreCase) >= 0 ||
                v.type.IndexOf("Cloth", StringComparison.OrdinalIgnoreCase) >= 0)
            .OrderBy(v => GetPath(v.component.transform), StringComparer.OrdinalIgnoreCase)
            .ThenBy(v => v.type, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var row in rows.Take(1000))
            writer.WriteLine($"  {GetPath(row.component.transform)} | {row.type}");
        writer.WriteLine($"  total={rows.Length}");
        writer.WriteLine();
    }

    static void DumpRenderers(GameObject root, StreamWriter writer)
    {
        writer.WriteLine("SkinnedMeshRenderers");
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                     .OrderBy(s => GetPath(s.transform), StringComparer.OrdinalIgnoreCase))
        {
            writer.WriteLine($"  {GetPath(smr.transform)} | mesh={(smr.sharedMesh ? smr.sharedMesh.name : "<null>")} | rootBone={(smr.rootBone ? GetPath(smr.rootBone) : "<null>")} | bones={(smr.bones != null ? smr.bones.Length : 0)} | enabled={smr.enabled}");
        }
        writer.WriteLine();
    }

    static void DumpAnimators(GameObject root, StreamWriter writer)
    {
        writer.WriteLine("Animators");
        foreach (var animator in root.GetComponentsInChildren<Animator>(true)
                     .OrderBy(a => GetPath(a.transform), StringComparer.OrdinalIgnoreCase))
        {
            writer.WriteLine($"  {GetPath(animator.transform)} | enabled={animator.enabled} | avatar={(animator.avatar ? animator.avatar.name : "<null>")} | applyRootMotion={animator.applyRootMotion} | culling={animator.cullingMode}");
        }
        writer.WriteLine();
    }

    static string GetPath(Transform transform)
    {
        if (transform == null)
            return "<null>";
        var stack = new System.Collections.Generic.Stack<string>();
        for (var current = transform; current != null; current = current.parent)
            stack.Push(current.name);
        return string.Join("/", stack);
    }
}
