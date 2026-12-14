using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using MagicaCloth2;
using PRISM.Module.CustomMagicaCloth;

public static class PrismBatchRuntimeRebuild
{
    const string DefaultCharId = "18";

    public static void Run()
    {
        var exitCode = 0;
        try
        {
            RunInternal();
        }
        catch (Exception ex)
        {
            exitCode = 1;
            Debug.LogException(ex);
            WriteLine("[FAILED] " + ex);
        }
        finally
        {
            AssetDatabase.SaveAssets();
            EditorApplication.Exit(exitCode);
        }
    }

    [MenuItem("Tools/Prism/Diagnostics/Batch Runtime Rebuild Current Test Character")]
    public static void RunFromMenu()
    {
        RunInternal();
    }

    static void RunInternal()
    {
        var args = Environment.GetCommandLineArgs();
        var charId = GetArg(args, "-prismCharId", DefaultCharId);
        var dressKeyword = GetArg(args, "-prismDressKeyword", null);
        var headKeyword = GetArg(args, "-prismHeadKeyword", null);
        var hairKeyword = GetArg(args, "-prismHairKeyword", null);
        var accessoryKeyword = GetArg(args, "-prismAccessoryKeyword", null);
        var accessoryLimit = Mathf.Clamp(GetIntArg(args, "-prismAccessoryLimit", 4), 0, 24);

        File.WriteAllText(ReportPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Prism batch runtime rebuild\n");
        WriteLine($"charId={charId}, dressKeyword={dressKeyword ?? "<auto>"}, headKeyword={headKeyword ?? "<auto>"}, hairKeyword={hairKeyword ?? "<auto>"}, accessoryKeyword={accessoryKeyword ?? "<auto>"}, accessoryLimit={accessoryLimit}");

        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        var bundle = EnsureComponent<BundleManager>("BundleManager");
        var db = EnsureComponent<CharacterDatabase>("CharacterDatabase");
        var loader = EnsureComponent<CharacterLoader>("CharacterLoader");

        db.LoadIndex();
        if (!db.IsLoaded)
            throw new InvalidOperationException("CharacterDatabase failed to load prism_asset_index.json.");

        WriteLine($"database entries={db.AllEntries.Count}, characters={db.ByCharacter.Count}");

        var body = PickPrefabEntry(db.GetDresses(charId), dressKeyword);
        var head = PickPrefabEntry(db.GetHeads(charId), headKeyword);
        var hair = PickPrefabEntry(db.GetHairs(charId), hairKeyword);
        if (body == null)
            throw new InvalidOperationException($"No body dress prefab for character {charId}.");

        WriteEntry("body", body);
        loader.LoadBody(body);
        EditorUtility.UnloadUnusedAssetsImmediate(false);

        if (head != null)
        {
            WriteEntry("head", head);
            loader.LoadHead(head);
        }
        else
        {
            WriteLine("head=<none>");
        }

        if (hair != null)
        {
            WriteEntry("hair", hair);
            loader.LoadHair(hair);
        }
        else
        {
            WriteLine("hair=<none>");
        }

        var accessories = PickAccessoryEntries(db.GetAccessories(charId), accessoryKeyword, accessoryLimit);
        var index = 0;
        foreach (var accessory in accessories)
        {
            var key = BuildAccessoryKey(accessory, index);
            WriteEntry("accessory[" + key + "]", accessory);
            loader.LoadAccessory(key, accessory);
            index++;
        }

        var modelRoot = GameObject.Find("CharacterModel");
        if (modelRoot == null)
            throw new InvalidOperationException("CharacterModel was not created.");

        var report = PrismRuntimeReconstructor.Reconstruct(modelRoot, true);
        var spring = modelRoot.GetComponent<SimpleSpringBonePhysics>();
        if (spring == null)
        {
            spring = modelRoot.AddComponent<SimpleSpringBonePhysics>();
            spring.ApplyGameFeelDefaults();
            spring.Rebuild();
        }

        WriteLine("reconstruct=" + report);
        WriteLine("springSegments=" + spring.SegmentCount);
        WriteLine($"springColliders={spring.CollisionProxyCount}, originalColliders={spring.OriginalCollisionProxyCount}, magicaColliders={spring.MagicaCollisionProxyCount}, magicaBodyParams={spring.RestoredMagicaBodyParamApplications}");
        var exportSegments = spring.RebuildForAnimationBake();
        WriteLine($"exportFastSegments={exportSegments}, reusedColliders={spring.CollisionProxyCount}");
        if (exportSegments == 0)
            throw new InvalidOperationException("Export-safe physics chain build produced zero segments.");

        // Rest-pose + short simulated motion probe so batch can score residual
        // body penetration without opening the interactive Play mode.
        WriteLine("penetrationRest " + spring.MeasureBodyPenetrationProbe(96));
        for (var step = 0; step < 24; step++)
            spring.SimulateStep(1f / 60f);
        WriteLine("penetrationAfter24 " + spring.MeasureBodyPenetrationProbe(96));
        // Mild hip sway to force skirt/leg contact the rest pose may never hit.
        var hips = modelRoot.GetComponentsInChildren<Transform>(true)
            .FirstOrDefault(t => t != null && string.Equals(t.name, "Hips", StringComparison.OrdinalIgnoreCase));
        if (hips != null)
        {
            var baseLocal = hips.localRotation;
            for (var step = 0; step < 36; step++)
            {
                var t = step / 36f;
                var yaw = Mathf.Sin(t * Mathf.PI * 2f) * 18f;
                var roll = Mathf.Sin(t * Mathf.PI * 4f) * 10f;
                hips.localRotation = baseLocal * Quaternion.Euler(roll, yaw, 0f);
                spring.SimulateStep(1f / 60f);
            }
            hips.localRotation = baseLocal;
            for (var step = 0; step < 12; step++)
                spring.SimulateStep(1f / 60f);
            WriteLine("penetrationAfterHipSway " + spring.MeasureBodyPenetrationProbe(96));
        }
        else
        {
            WriteLine("penetrationAfterHipSway hips=<none>");
        }

        foreach (var tuning in spring.DescribeSwaySegmentTuning(120))
            WriteLine("segmentTuning " + tuning);
        foreach (var constraint in spring.DescribeSkirtConstraints(32))
            WriteLine("skirtConstraint " + constraint);
        foreach (var binding in spring.DescribeMagicaCategoryBindings(80))
            WriteLine("magicaCategory " + binding);
        DumpExactMagicaBindings(modelRoot);
        foreach (var proxy in spring.DescribeCollisionProxies(80))
            WriteLine("collider " + proxy);
        DumpSwayStringDiagnostics(modelRoot);
        WriteLine("loadedBundles=" + bundle.LoadedBundles.Count());
        WriteLine("[OK]");
        Debug.Log("[PrismBatchRuntimeRebuild] Completed. " + report + ", springSegments=" + spring.SegmentCount + ", magicaBodyParams=" + spring.RestoredMagicaBodyParamApplications);
    }

    static T EnsureComponent<T>(string name) where T : Component
    {
        var existing = UnityEngine.Object.FindFirstObjectByType<T>(FindObjectsInactive.Include);
        if (existing != null)
        {
            InvokeAwakeForEditorBatch(existing);
            return existing;
        }

        var go = new GameObject(name);
        var component = go.AddComponent<T>();
        InvokeAwakeForEditorBatch(component);
        return component;
    }

    static void InvokeAwakeForEditorBatch(Component component)
    {
        if (component == null || Application.isPlaying)
            return;

        var awake = component.GetType().GetMethod(
            "Awake",
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic);
        awake?.Invoke(component, null);
    }

    static CharacterDatabase.BundleEntry PickPrefabEntry(IEnumerable<CharacterDatabase.BundleEntry> entries, string keyword)
    {
        var list = entries?
            .Where(HasPrefabContainer)
            .ToList() ?? new List<CharacterDatabase.BundleEntry>();
        if (list.Count == 0)
            return null;

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var preferred = list.FirstOrDefault(e => Contains(e, keyword));
            if (preferred != null)
                return preferred;
        }

        return list
            .OrderByDescending(e => Contains(e, "00000"))
            .ThenBy(e => FirstContainer(e), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    static List<CharacterDatabase.BundleEntry> PickAccessoryEntries(IEnumerable<CharacterDatabase.BundleEntry> entries, string keyword, int limit)
    {
        if (limit <= 0)
            return new List<CharacterDatabase.BundleEntry>();

        var list = entries?
            .Where(HasPrefabContainer)
            .ToList() ?? new List<CharacterDatabase.BundleEntry>();

        if (!string.IsNullOrWhiteSpace(keyword))
            list = list.Where(e => Contains(e, keyword)).ToList();

        return list
            .OrderByDescending(e => Contains(e, "hn") || Contains(e, "head") || Contains(e, "hair"))
            .ThenBy(e => FirstContainer(e), StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToList();
    }

    static bool HasPrefabContainer(CharacterDatabase.BundleEntry entry) =>
        entry?.containers != null &&
        entry.containers.Any(c => !string.IsNullOrEmpty(c) && c.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase));

    static bool Contains(CharacterDatabase.BundleEntry entry, string keyword)
    {
        if (entry == null || string.IsNullOrWhiteSpace(keyword))
            return false;

        var comparison = StringComparison.OrdinalIgnoreCase;
        if (!string.IsNullOrEmpty(entry.file) && entry.file.IndexOf(keyword, comparison) >= 0)
            return true;
        if (entry.containers != null && entry.containers.Any(c => c != null && c.IndexOf(keyword, comparison) >= 0))
            return true;
        if (entry.assets != null && entry.assets.Any(a => a?.name != null && a.name.IndexOf(keyword, comparison) >= 0))
            return true;
        return false;
    }

    static string FirstContainer(CharacterDatabase.BundleEntry entry) =>
        entry?.containers?.FirstOrDefault(c => !string.IsNullOrEmpty(c)) ?? "";

    static string BuildAccessoryKey(CharacterDatabase.BundleEntry entry, int index)
    {
        var name = Path.GetFileNameWithoutExtension(FirstContainer(entry));
        if (string.IsNullOrWhiteSpace(name))
            name = "acce_" + index.ToString("00");
        return index.ToString("00") + "_" + name;
    }

    static void WriteEntry(string label, CharacterDatabase.BundleEntry entry)
    {
        WriteLine($"{label}: bundle={entry?.BundleName ?? "<null>"}, container={FirstContainer(entry)}");
    }

    static void DumpSwayStringDiagnostics(GameObject modelRoot)
    {
        if (modelRoot == null)
            return;

        var swayStrings = modelRoot.GetComponentsInChildren<PRISM.SwayString>(true)
            .Where(s => s != null)
            .OrderBy(s => GetHierarchyPath(s.transform), StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var withAuthorColliders = swayStrings.Count(s => CountActiveColliders(s.colliderParam) > 0);
        var withCalcedColliders = swayStrings.Count(s => CountActiveColliders(s.calcedParam) > 0);
        var withForce = swayStrings.Count(s => s.forceParam != null && s.forceParam.Length > 0);
        WriteLine($"swayDetail total={swayStrings.Length}, withForce={withForce}, withColliderParam={withAuthorColliders}, withCalcedParam={withCalcedColliders}");

        foreach (var sway in swayStrings.Take(80))
        {
            var force = SummarizeForce(sway.forceParam);
            var authored = SummarizeColliders(sway.colliderParam);
            var calced = SummarizeColliders(sway.calcedParam);
            WriteLine(
                "sway " +
                $"path={GetHierarchyPath(sway.transform)}, root={NameOf(sway.rootBone)}, owner={NameOf(sway.swayBone != null ? sway.swayBone.transform : null)}, " +
                $"type={sway.swayType}/{sway.swaySubType}, subRate={sway.subRate:0.###}, flags={BuildFlagSummary(sway)}, " +
                $"angleCap={sway.angleCap}, collideIdx={sway.RestoredColliderIndex}, collideMin={sway.RestoredColliderMinimum:0.####}, addRoot={sway.RestoredAdditionalCollisionRoot:0.####}, addEnd={sway.RestoredAdditionalCollisionEnd:0.####}, " +
                $"initialLocalPos={CountList(sway.RestoredInitialLocalPositions)}, collideOffset={SummarizeOffsets(sway.RestoredCollisionOffsets)}, points={CountList(sway.RestoredPoints)}[{SummarizePointOffsets(sway.RestoredPoints)}], " +
                $"headR={sway.headR0:0.####}/{sway.headR1:0.####}, hitPlane=({sway.RestoredHitPlane.x:0.###},{sway.RestoredHitPlane.y:0.###},{sway.RestoredHitPlane.z:0.###},{sway.RestoredHitPlane.w:0.###}), " +
                $"force={force}, collider={authored}, calced={calced}");
        }
    }

    static void DumpExactMagicaBindings(GameObject modelRoot)
    {
        if (modelRoot == null)
            return;

        MagicaClothRuntimeActivator.RepairPrismMagicaBindings(modelRoot);

        var groups = modelRoot.GetComponentsInChildren<MagicaClothGroup>(true)
            .Where(g => g != null)
            .OrderBy(g => GetHierarchyPath(g.transform), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var controllers = modelRoot.GetComponentsInChildren<MagicaClothController>(true)
            .Where(c => c != null)
            .OrderBy(c => GetHierarchyPath(c.transform), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var colliderControllers = modelRoot.GetComponentsInChildren<AMagicaBodyParamColliderController>(true)
            .Where(c => c != null)
            .OrderBy(c => GetHierarchyPath(c.transform), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var cloths = modelRoot.GetComponentsInChildren<MagicaCloth>(true)
            .Where(c => c != null)
            .OrderBy(c => GetHierarchyPath(c.transform), StringComparer.OrdinalIgnoreCase)
            .ToArray();

        WriteLine($"exactMagica totals groups={groups.Length}, controllers={controllers.Length}, bodyParamColliderControllers={colliderControllers.Length}, cloths={cloths.Length}");

        foreach (var group in groups.Take(32))
        {
            var categoryRows = group.ColliderCategoryDatas?
                .Where(d => d != null)
                .Select(d => $"{Safe(d.Category)}:{CountControllers(d.ColliderControllers)}")
                .ToArray() ?? Array.Empty<string>();
            var clothControllerCount = group.ClothControllers != null ? group.ClothControllers.Count : 0;
            WriteLine($"exactMagica group path={GetHierarchyPath(group.transform)}, clothControllers={clothControllerCount}, categories={categoryRows.Length}[{string.Join(",", categoryRows.Take(24))}]");
        }

        foreach (var controller in controllers.Take(120))
        {
            try { controller.LoadColliders(); } catch (Exception ex) { WriteLine($"exactMagica controllerLoadError path={GetHierarchyPath(controller.transform)}, error={ex.GetType().Name}:{ex.Message}"); }

            var categories = controller.CollideCategories != null
                ? string.Join(",", controller.CollideCategories.Where(v => !string.IsNullOrEmpty(v)).Take(24))
                : "";
            var loaded = controller.LoadedColliderControllers != null
                ? string.Join(",", controller.LoadedColliderControllers.Where(v => v != null).Select(v => $"{Safe(v.Category)}@{GetHierarchyPath(v.transform)}").Take(24))
                : "";
            WriteLine(
                $"exactMagica controller path={GetHierarchyPath(controller.transform)}, " +
                $"cloth={NameOf(controller.MagicaCloth != null ? controller.MagicaCloth.transform : null)}, " +
                $"group={NameOf(controller.ClothGroup != null ? controller.ClothGroup.transform : null)}, " +
                $"bodyType={controller.BodyParamType}, range={controller.MinBodyParamValue:0.####}..{controller.MaxBodyParamValue:0.####}, " +
                $"collideCategories={CountStrings(controller.CollideCategories)}[{categories}], loadedColliders={CountControllers(controller.LoadedColliderControllers)}[{loaded}]");
        }

        foreach (var collider in colliderControllers.Take(160))
        {
            WriteLine(
                $"exactMagica colliderController path={GetHierarchyPath(collider.transform)}, " +
                $"category={Safe(collider.Category)}, bodyType={collider.BodyParamType}, range={collider.MinBodyParamValue:0.####}..{collider.MaxBodyParamValue:0.####}, " +
                $"collider={NameOf(collider.Collider != null ? collider.Collider.transform : null)}:{(collider.Collider != null ? collider.Collider.GetType().Name : "<null>")}");
        }

        foreach (var cloth in cloths.Take(120))
        {
            var serialize = cloth.SerializeData;
            var roots = serialize?.rootBones != null
                ? string.Join(",", serialize.rootBones.Where(t => t != null).Select(t => t.name).Take(16))
                : "";
            var list = serialize?.colliderCollisionConstraint?.colliderList;
            var listNames = list != null
                ? string.Join(",", list.Where(c => c != null).Select(c => GetHierarchyPath(c.transform)).Take(24))
                : "";
            WriteLine(
                $"exactMagica cloth path={GetHierarchyPath(cloth.transform)}, enabled={cloth.enabled}, valid={SafeBool(() => cloth.IsValid())}, prebuild={MagicaClothRuntimeActivator.HasUsablePreBuild(cloth)}, " +
                $"roots={CountTransforms(serialize?.rootBones)}[{roots}], colliderList={CountColliders(list)}[{listNames}]");
        }
    }

    static string Safe(string value) => string.IsNullOrEmpty(value) ? "<empty>" : value;
    static string SafeBool(Func<bool> getter)
    {
        try { return getter().ToString(); }
        catch (Exception ex) { return "<error:" + ex.GetType().Name + ">"; }
    }
    static int CountStrings(IReadOnlyList<string> values) => values != null ? values.Count : 0;
    static int CountControllers(IReadOnlyList<AMagicaBodyParamColliderController> values) => values != null ? values.Count(v => v != null) : 0;
    static int CountControllers(IReadOnlyList<MagicaClothController> values) => values != null ? values.Count(v => v != null) : 0;
    static int CountTransforms(IReadOnlyList<Transform> values) => values != null ? values.Count(v => v != null) : 0;
    static int CountColliders(IReadOnlyList<ColliderComponent> values) => values != null ? values.Count(v => v != null) : 0;

    static int CountList<T>(IReadOnlyList<T> values) => values != null ? values.Count : 0;

    static string SummarizeOffsets(IReadOnlyList<int> values)
    {
        if (values == null || values.Count == 0)
            return "0";

        return $"{values.Count}[{values.Min()}..{values.Max()}]";
    }

    static string SummarizePointOffsets(IReadOnlyList<global::SwayString.Point> values)
    {
        if (values == null || values.Count == 0)
            return "offset=0";

        var offsets = values.Where(v => v != null).Select(v => v.collideOffset).ToArray();
        if (offsets.Length == 0)
            return "offset=null";

        return $"offset={offsets.Min()}..{offsets.Max()}";
    }

    static string SummarizeForce(global::SwayString.ForceParam[] values)
    {
        if (values == null || values.Length == 0)
            return "0";

        var valid = values.Where(v => v != null).ToArray();
        if (valid.Length == 0)
            return values.Length + "/null";

        return $"{values.Length}[bend={MinMax(valid.Select(v => v.bendStrength))}, gravity={MinMax(valid.Select(v => v.baseGravity))}, inertia={MinMax(valid.Select(v => v.inertiaMoment))}, air={MinMax(valid.Select(v => v.airResistance))}, deform={MinMax(valid.Select(v => v.deformResistance))}]";
    }

    static string SummarizeColliders(global::SwayString.ColliderParam[] values)
    {
        if (values == null || values.Length == 0)
            return "0";

        var active = values.Where(v => v != null && v.on).ToArray();
        if (active.Length == 0)
            return values.Length + "/off";

        var radii = active.SelectMany(v => new[] { v.r0, v.r1 }).ToArray();
        var lengths = active.Select(v => (v.c1 - v.c0).magnitude).ToArray();
        var centers = active
            .Select(v => v.runtimeMarker != null
                ? v.runtimeMarker.TransformPoint(Vector3.Lerp(v.c0, v.c1, 0.5f))
                : Vector3.Lerp(v.c0, v.c1, 0.5f))
            .ToArray();
        var keys = string.Join(
            ",",
            active
                .Select(v => ShortColliderKey(v.runtimeKey, v.runtimeMarker != null ? v.runtimeMarker.name : null))
                .Where(v => !string.IsNullOrEmpty(v))
                .Distinct()
                .Take(8));
        return $"{active.Length}/{values.Length}[r={MinMax(radii)}, len={MinMax(lengths)}, worldY={MinMax(centers.Select(c => c.y))}, keys={keys}]";
    }

    static string ShortColliderKey(string key, string markerName)
    {
        if (!string.IsNullOrWhiteSpace(markerName))
            return markerName;
        if (string.IsNullOrWhiteSpace(key))
            return "";
        var first = key.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first ?? "";
    }

    static int CountActiveColliders(global::SwayString.ColliderParam[] values) =>
        values == null ? 0 : values.Count(v => v != null && v.on);

    static string MinMax(IEnumerable<float> values)
    {
        var array = values.Where(v => !float.IsNaN(v) && !float.IsInfinity(v)).ToArray();
        if (array.Length == 0)
            return "n/a";
        return $"{array.Min():0.####}..{array.Max():0.####}";
    }

    static string BuildFlagSummary(PRISM.SwayString sway)
    {
        if (sway == null)
            return "-";

        var flags = new List<string>();
        if (sway.headCollide) flags.Add("head");
        if (sway.headZCollide) flags.Add("headZ");
        if (sway.headXCollide) flags.Add("headX");
        if (sway.shoulderCollide) flags.Add("shoulder");
        if (sway.spineCollide) flags.Add("spine");
        if (sway.chestCollide) flags.Add("chest");
        if (sway.armCollide) flags.Add("arm");
        if (sway.thighCollide) flags.Add("thigh");
        if (sway.skirtCollide) flags.Add("skirt");
        if (sway.planeCollide) flags.Add("plane");
        if (sway.sleeveCollide) flags.Add("sleeve");
        if (sway.xzPlaneCollide) flags.Add("xz");
        if (sway.neckCollide) flags.Add("neck");
        if (sway.collideBothUpper) flags.Add("bothUpper");
        if (sway.chestMoveCollide) flags.Add("chestMove");
        return flags.Count == 0 ? "-" : string.Join("|", flags);
    }

    static string GetHierarchyPath(Transform transform)
    {
        if (transform == null)
            return "<null>";

        var stack = new Stack<string>();
        for (var current = transform; current != null; current = current.parent)
            stack.Push(current.name);
        return string.Join("/", stack);
    }

    static string NameOf(Transform transform) => transform != null ? transform.name : "<null>";

    static string GetArg(string[] args, string key, string fallback)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return fallback;
    }

    static int GetIntArg(string[] args, string key, int fallback)
    {
        var value = GetArg(args, key, null);
        return int.TryParse(value, out var parsed) ? parsed : fallback;
    }

    static string ReportPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        "prism_batch_reconstruct_report.txt");

    static void WriteLine(string line)
    {
        Debug.Log("[PrismBatchRuntimeRebuild] " + line);
        File.AppendAllText(ReportPath, line + "\n");
    }
}
