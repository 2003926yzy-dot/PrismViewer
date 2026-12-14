using System.Collections;
using System.Collections.Generic;
using MagicaCloth2;
using PRISM.Module.CustomMagicaCloth;
using UnityEngine;

/// <summary>
/// Activates MagicaCloth2 the PRISM game way:
///   MagicaClothGroup.Initialize
///   -> MagicaClothController.LoadColliders (category whitelist only)
///   -> ApplyBodyParam(height,bust,head)
///   -> write whitelist colliders into MagicaCloth.colliderList
///   -> MagicaCloth.Initialize (no BuildAndRun storm)
///   -> claim BoneCloth roots only after IsValid
///
/// Safety vs the freeze:
///   - never dump all body colliders into every cloth
///   - hard cap colliders per cloth
///   - optional staggered activation over frames
///   - spring keeps ownership until Magica is valid
/// </summary>
public static class MagicaClothRuntimeActivator
{
    /// <summary>Game-style activation. Default true; falls back to spring when Magica cannot validate.</summary>
    public static bool EnableGameActivation = true; // soft PreBuild claim only; never AutoBuild/BuildAndRun storm
    /// <summary>When activation is on, only Initialize cloths that already look PreBuild-ready or IsValid.
    /// Never run unrestricted BuildAndRun storms.</summary>
    public static bool PreferPreBuildOnly = true;

    /// <summary>
    /// Use Magica's normal entry point only when the prefab contains validated PreBuild data.
    /// In that mode BuildAndRun routes to PreBuildDataConstruction, not runtime mesh baking.
    /// </summary>
    public static bool AllowStrictPreBuildBuildAndRun = true;

    /// <summary>Spread cloth init across frames to avoid one-frame freezes.</summary>
    public static bool StaggerActivation = true;

    /// <summary>Max Magica colliders written per cloth. 0 = no viewer cap; use the full game whitelist.</summary>
    public static int MaxCollidersPerCloth = 0;

    /// <summary>Cloths processed per frame when staggering.</summary>
    public static int ClothsPerFrame = 2;

    public static bool EnableVerboseLogs = false;
    public static bool EnableViewerSkirtAntiFloatTuning = false;
    public static bool EnableViewerHairGravityTuning = false;
    public static bool EnableHairRootDiagnostics = true;

    /// <summary>Viewer character id ("19", "019") used for Magica body params.</summary>
    public static string CurrentCharacterId;

    public static PrismCharacterBodyParams.BodyParams ResolveBodyParams()
        => PrismCharacterBodyParams.ForMagica(PrismCharacterBodyParams.Get(CurrentCharacterId));

    public struct Result
    {
        public int found;
        public int groups;
        public int controllers;
        public int collidersInjected;
        public int loadedColliderLinks;
        public int effectiveColliders;
        public int initialized;
        public int enabled;
        public int failed;
        public int valid;
        public int managedBones;
        public bool staggered;

        public override string ToString() =>
            $"found={found}, groups={groups}, controllers={controllers}, colliders={collidersInjected}, loadedLinks={loadedColliderLinks}, effectiveColliders={effectiveColliders}, init={initialized}, enabled={enabled}, valid={valid}, failed={failed}, managedBones={managedBones}, staggered={staggered}";
    }

    
    /// <summary>
    /// Call immediately after Instantiate, before Magica Start/AutoBuild.
    /// Disables AutoBuild so AB cloth shells cannot freeze the player.
    /// </summary>
    public static int NeutralizeAutoBuild(GameObject root)
    {
        if (root == null) return 0;
        var n = 0;
        var cloths = root.GetComponentsInChildren<MagicaCloth>(true);
        if (cloths == null) return 0;
        foreach (var cloth in cloths)
        {
            if (cloth == null) continue;
            try
            {
                cloth.DisableAutoBuild();
                // Stop any team that already started (AutoBuild leftovers).
                // Disabling triggers Magica OnDisable -> EndUse.
                if (cloth.enabled)
                    cloth.enabled = false;
                n++;
            }
            catch { /* ignore single cloth */ }
        }
        return n;
    }

public static Result Activate(GameObject modelRoot, bool log = false)
    {
        log = log && EnableVerboseLogs;
        var result = new Result();
        var managed = new HashSet<Transform>();
        if (modelRoot == null)
        {
            Store(modelRoot, managed);
            return result;
        }

        // Kill AutoBuild before anything else. This is the freeze root cause.
        NeutralizeAutoBuild(modelRoot);

        var cloths = modelRoot.GetComponentsInChildren<MagicaCloth>(true);
        result.found = cloths != null ? cloths.Length : 0;
        if (result.found == 0)
        {
            Store(modelRoot, managed);
            return result;
        }

        RepairPrismMagicaBindings(modelRoot);
        var repairedGroups = modelRoot.GetComponentsInChildren<MagicaClothGroup>(true);
        var repairedControllers = modelRoot.GetComponentsInChildren<MagicaClothController>(true);
        result.groups = repairedGroups != null ? repairedGroups.Length : 0;
        result.controllers = repairedControllers != null ? repairedControllers.Length : 0;

        // Editor/batch: do not start Magica jobs.
        if (!Application.isPlaying || !EnableGameActivation)
        {
            Store(modelRoot, managed);
            if (log) Debug.Log("[MagicaRuntime] skipped (not play or disabled) " + result);
            return result;
        }

        // Stop any previous stagger on this root.
        var runner = modelRoot.GetComponent<MagicaActivationRunner>();
        if (runner == null)
            runner = modelRoot.AddComponent<MagicaActivationRunner>();

        if (StaggerActivation && result.found > ClothsPerFrame)
        {
            result.staggered = true;
            // Do NOT claim every currently-valid cloth here. Accidental AutoBuild
            // leftovers would hand 100+ bones to Magica and freeze the player.
            // Stagger runner will safely claim only PreBuild-ready cloths.
            runner.Begin(modelRoot, log);
            result.valid = 0;
            result.managedBones = 0;
            Store(modelRoot, managed);
            Debug.Log("[MagicaRuntime] stagger start " + result);
            return result;
        }

        result = ActivateImmediate(modelRoot, cloths, log);
        Debug.Log("[MagicaRuntime] activated " + result);
        return result;
    }

    public static void CancelActivation(GameObject modelRoot)
    {
        if (modelRoot == null)
            return;

        var runner = modelRoot.GetComponent<MagicaActivationRunner>();
        if (runner != null)
            runner.Cancel();
    }

    public static Result ActivateImmediate(GameObject modelRoot, MagicaCloth[] cloths, bool log)
    {
        var result = new Result();
        var managed = new HashSet<Transform>();
        if (modelRoot == null || cloths == null)
        {
            Store(modelRoot, managed);
            return result;
        }

        result.found = cloths.Length;
        RepairPrismMagicaBindings(modelRoot);

        // 1) Game: MagicaClothGroup.Initialize -> controller.LoadColliders
        var groups = modelRoot.GetComponentsInChildren<MagicaClothGroup>(true);
        result.groups = groups != null ? groups.Length : 0;
        if (groups != null)
        {
            foreach (var group in groups)
            {
                if (group == null) continue;
                try
                {
                    group.Initialize();
                    // Neutral body params (height/bust/head) 鈥?same as spring Rebuild path.
                    var body = ResolveBodyParams();
                    group.ApplyBodyParam(body.Height, body.Bust, body.Head);
                }
                catch (System.Exception ex)
                {
                    if (log) Debug.LogWarning("[MagicaRuntime] group: " + ex.Message);
                }
            }
        }

        var controllers = modelRoot.GetComponentsInChildren<MagicaClothController>(true);
        result.controllers = controllers != null ? controllers.Length : 0;
        if (controllers != null)
        {
            foreach (var c in controllers)
            {
                if (c == null) continue;
                try
                {
                    c.LoadColliders();
                    ApplyControllerBodyParam(c, ResolveBodyParams());
                }
                catch { /* ignore single controller */ }
            }
        }

        // 2) Per cloth: whitelist colliders + Initialize (no BuildAndRun spam)
        foreach (var cloth in cloths)
        {
            if (cloth == null) continue;
            try
            {
                if (!cloth.gameObject.activeSelf)
                    cloth.gameObject.SetActive(true);

                // Keep enabled so Magica Start/Init can run; game expects them on.
                if (!cloth.enabled)
                    cloth.enabled = true;

                var nameMap = BuildTransformNameMap(modelRoot, cloth.transform);
                if (nameMap.Count > 0)
                {
                    try { cloth.ReplaceTransform(nameMap); }
                    catch { /* name map optional */ }
                }

                MagicaClothController controller = FindController(controllers, cloth);
                if (controller != null)
                {
                    // Ensure this controller has category colliders loaded.
                    try { controller.LoadColliders(); } catch { /* ignore */ }
                    result.loadedColliderLinks += CountLoadedColliderLinks(controller);
                    result.collidersInjected += InjectWhitelistColliders(cloth, controller);
                }
                result.effectiveColliders += CountEffectiveColliders(cloth);
                // Safe path: Initialize only for PreBuild-ready cloths.
                // Non-PreBuild stays on spring when PreferPreBuildOnly.
                TryActivateSingleCloth(cloth, log, ref result, managed);
            }
            catch (System.Exception ex)
            {
                result.failed++;
                if (log) Debug.LogWarning("[MagicaRuntime] cloth " + cloth.name + ": " + ex.Message);
            }
        }

        result.managedBones = managed.Count;
        result.enabled = result.valid;
        Store(modelRoot, managed);

        var spring = modelRoot.GetComponent<SimpleSpringBonePhysics>();
        if (spring != null)
            spring.SetMagicaManagedBones(managed);

        EnsureSkirtConstraintRunner(modelRoot);

        Debug.Log("[MagicaRuntime] game " + result);
        return result;
    }

    public static int RepairPrismMagicaBindings(GameObject modelRoot)
    {
        if (modelRoot == null)
            return 0;
        var repaired = 0;
        var groups = modelRoot.GetComponentsInChildren<MagicaClothGroup>(true);
        if (groups != null)
        {
            foreach (var group in groups)
            {
                if (group == null) continue;
                try { repaired += group.RepairRuntimeBindings(); }
                catch { /* ignore single group */ }
            }
        }

        var controllers = modelRoot.GetComponentsInChildren<MagicaClothController>(true);
        if (controllers != null)
        {
            foreach (var controller in controllers)
            {
                if (controller == null) continue;
                try { controller.RepairRuntimeBindings(controller.GetComponentInParent<MagicaClothGroup>()); }
                catch { /* ignore single controller */ }
            }
        }
        repaired += RegisterLoadedPartColliders(modelRoot);
        return repaired;
    }

    static int RegisterLoadedPartColliders(GameObject modelRoot)
    {
        if (modelRoot == null)
            return 0;

        var groups = modelRoot.GetComponentsInChildren<MagicaClothGroup>(true);
        var colliderControllers = modelRoot.GetComponentsInChildren<AMagicaBodyParamColliderController>(true);
        if (groups == null || groups.Length == 0 || colliderControllers == null || colliderControllers.Length == 0)
            return 0;

        var valid = new List<AMagicaBodyParamColliderController>(colliderControllers.Length);
        foreach (var controller in colliderControllers)
        {
            if (controller == null || controller.Collider == null || string.IsNullOrEmpty(controller.Category))
                continue;
            valid.Add(controller);
        }

        if (valid.Count == 0)
            return 0;

        var changed = 0;
        foreach (var group in groups)
        {
            if (group == null)
                continue;

            var before = CountCategoryControllers(group);
            group.AddRangeCollider(valid);
            var after = CountCategoryControllers(group);
            if (after > before)
                changed += after - before;
        }

        return changed;
    }

    static int CountCategoryControllers(MagicaClothGroup group)
    {
        if (group?.ColliderCategoryDatas == null)
            return 0;

        var count = 0;
        foreach (var data in group.ColliderCategoryDatas)
        {
            if (data?.ColliderControllers == null)
                continue;
            foreach (var controller in data.ColliderControllers)
                if (controller != null)
                    count++;
        }
        return count;
    }

    public static bool TryActivateSingleCloth(MagicaCloth cloth, bool log, ref Result result, HashSet<Transform> managed)
    {
        if (cloth == null) return false;

        // Prism draws the preview with baked meshes, so the skin renderers can
        // be invisible to Unity even while the character is on screen. Do not
        // let this renderer signal stop the preview's BoneCloth simulation.
        // This is only applied to loaded character instances, not game assets.
        var culling = cloth.SerializeData?.cullingSettings;
        if (culling != null)
            culling.cameraCullingMode = CullingSettings.CameraCullingMode.Off;

        // Always prevent Magica Start()->AutoBuild from reconstructing at runtime.
        // AutoBuild on AB shells freezes the standalone player.
        try { cloth.DisableAutoBuild(); } catch { /* ignore */ }

        // If already valid (rare, from a previous session), claim bones carefully.
        // Do NOT call BuildAndRun / StartRuntimeBuild here.
        try
        {
            if (cloth.IsValid())
            {
                // Valid teams from accidental AutoBuild are expensive. Prefer spring
                // for non-PreBuild shells to keep the viewer responsive.
                if (PreferPreBuildOnly && !HasUsablePreBuild(cloth))
                {
                    try { cloth.enabled = false; } catch { /* ignore */ }
                    result.failed++;
                    return false;
                }

                if (!ShouldClaimMagicaCloth(cloth))
                {
                    try { cloth.enabled = false; } catch { /* ignore */ }
                    result.failed++;
                    return false;
                }

                result.valid++;
                result.enabled++;
                CollectBoneClothBones(cloth, managed);
                ApplyHairGravityTuning(cloth);
                ApplySkirtAntiFloatTuning(cloth);
                return true;
            }
        }
        catch (System.Exception ex)
        {
            if (log) Debug.LogWarning("[MagicaRuntime] IsValid check failed " + cloth.name + ": " + ex.Message);
        }

        var hasPreBuild = HasUsablePreBuild(cloth);
        if (PreferPreBuildOnly && !hasPreBuild)
        {
            // Spring owns this cloth. Keep component disabled so Start/AutoBuild never runs.
            try { cloth.enabled = false; } catch { /* ignore */ }
            result.failed++;
            return false;
        }

        try
        {
            if (!cloth.gameObject.activeSelf)
                cloth.gameObject.SetActive(true);
            if (!cloth.enabled)
                cloth.enabled = true;

            // Game-like route: when strict PreBuild data is present, Magica's
            // BuildAndRun takes the PreBuildDataConstruction branch.  Runtime
            // Build remains blocked by the hasPreBuild gate above.
            if (hasPreBuild && AllowStrictPreBuildBuildAndRun)
            {
                if (!cloth.BuildAndRun())
                {
                    try { cloth.enabled = false; } catch { /* ignore */ }
                    result.failed++;
                    return false;
                }
            }
            else
            {
                cloth.Initialize();
            }
            result.initialized++;

            if (cloth.IsValid())
            {
                if (!ShouldClaimMagicaCloth(cloth))
                {
                    try { cloth.enabled = false; } catch { /* ignore */ }
                    result.failed++;
                    return false;
                }

                result.valid++;
                result.enabled++;
                CollectBoneClothBones(cloth, managed);
                ApplyHairGravityTuning(cloth);
                ApplySkirtAntiFloatTuning(cloth);
                return true;
            }

            // PreBuild present but not valid after Init/Build: leave to spring, disable to avoid AutoBuild later.
            try { cloth.enabled = false; } catch { /* ignore */ }
            result.failed++;
            return false;
        }
        catch (System.Exception ex)
        {
            result.failed++;
            try { cloth.enabled = false; } catch { /* ignore */ }
            if (log) Debug.LogWarning("[MagicaRuntime] cloth " + cloth.name + ": " + ex.Message);
            return false;
        }
    }

    public static string DescribeActivationReadiness(MagicaCloth cloth)
    {
        if (cloth == null)
            return "null";

        var parts = new List<string>();
        try { parts.Add("enabled=" + cloth.enabled); } catch { }
        try { parts.Add("valid=" + cloth.IsValid()); } catch (System.Exception ex) { parts.Add("validEx=" + ex.GetType().Name); }
        parts.Add("preBuild=" + HasUsablePreBuild(cloth));
        parts.Add("serialData=" + HasSerializableClothData(cloth));
        parts.Add("effectiveColliders=" + CountEffectiveColliders(cloth));
        parts.Add("hair=" + LooksLikeHairCloth(cloth));
        parts.Add("claim=" + ShouldClaimMagicaCloth(cloth));

        try
        {
            var data = cloth.SerializeData;
            parts.Add("rootBones=" + (data?.rootBones != null ? data.rootBones.Count : 0));
            parts.Add("clothType=" + data?.clothType);
        }
        catch (System.Exception ex)
        {
            parts.Add("dataEx=" + ex.GetType().Name);
        }

        try
        {
            var s2 = cloth.GetSerializeData2();
            var pre = s2?.preBuildData;
            parts.Add("buildId=" + (pre != null ? pre.buildId : ""));
            if (pre != null)
                parts.Add("usePreBuild=" + pre.UsePreBuild());
        }
        catch (System.Exception ex)
        {
            parts.Add("preEx=" + ex.GetType().Name);
        }

        return string.Join(",", parts);
    }

    static bool ShouldClaimMagicaCloth(MagicaCloth cloth)
    {
        // Valid game PreBuild cloth should be owned by Magica even when its
        // authored collider list is empty.  Some front-hair BoneCloth teams use
        // PreBuild data but no direct collider entries; rejecting them here makes
        // the viewer fall back to spring and diverge from the game.
        if (HasUsablePreBuild(cloth))
            return true;
        return true;
    }

    static bool HasEffectiveColliderList(MagicaCloth cloth)
    {
        try
        {
            var list = cloth?.SerializeData?.colliderCollisionConstraint?.colliderList;
            if (list == null || list.Count == 0)
                return false;
            foreach (var collider in list)
                if (collider != null && (Object)collider)
                    return true;
        }
        catch { /* ignore */ }
        return false;
    }

    public static bool LooksLikeHairCloth(MagicaCloth cloth)
    {
        if (cloth == null) return false;
        var key = cloth.name ?? string.Empty;
        try
        {
            if (cloth.SerializeData?.rootBones != null)
            {
                foreach (var root in cloth.SerializeData.rootBones)
                {
                    if (root == null) continue;
                    key += " " + root.name;
                }
            }
        }
        catch { /* ignore */ }
        key = key.ToLowerInvariant();
        return key.Contains("hair") || key.Contains("hair_") || key.Contains("hairback") || key.Contains("hairfront");
    }

    static void ApplySkirtAntiFloatTuning(MagicaCloth cloth)
    {
        if (!EnableViewerSkirtAntiFloatTuning)
            return;
        if (cloth?.SerializeData == null) return;
        try
        {
            if (!LooksLikeSkirtCloth(cloth)) return;
            var data = cloth.SerializeData;
            // Game skirts hang under gravity; authored centrifugal + high gravityFalloff
            // can read as lift in the viewer when body motion is large.
            if (data.gravityDirection.y > -0.2f)
                data.gravityDirection = new Unity.Mathematics.float3(0f, -1f, 0f);
            if (data.gravity < 1.5f)
                data.gravity = Mathf.Max(data.gravity, 3.5f);
            // Keep some falloff but never fully cancel gravity at rest pose.
            if (data.gravityFalloff > 0.65f)
                data.gravityFalloff = 0.65f;
            // Magica stores centrifugal/world inertia under inertiaConstraint.
            try
            {
                var inertia = data.inertiaConstraint;
                if (inertia != null)
                {
                    // Reduce world inertia so body twists do not fling skirts upward.
                    if (inertia.worldInertia > 0.55f)
                        inertia.worldInertia = 0.55f;
                    if (inertia.depthInertia > 0.35f)
                        inertia.depthInertia = 0.35f;
                }
            }
            catch { /* optional */ }
            cloth.SetParameterChange();
        }
        catch { /* optional tuning */ }
    }

    static bool LooksLikeSkirtCloth(MagicaCloth cloth)
    {
        if (cloth == null) return false;
        var key = cloth.name ?? string.Empty;
        try
        {
            if (cloth.SerializeData?.rootBones != null)
            {
                foreach (var root in cloth.SerializeData.rootBones)
                {
                    if (root == null) continue;
                    key += " " + root.name;
                }
            }
        }
        catch { /* ignore */ }
        key = key.ToLowerInvariant();
        return key.Contains("skirt") || key.Contains("cloth") || key.Contains("dress") || key.Contains("sk_");
    }


    public static void EnsureSkirtConstraintRunner(GameObject modelRoot)
    {
        if (modelRoot == null) return;
        var constraints = modelRoot.GetComponentsInChildren<PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraint>(true);
        if (constraints == null || constraints.Length == 0) return;
        var body = ResolveBodyParams();
        foreach (var constraint in constraints)
            if (constraint != null) constraint.SetHeightScale(body.IsFromMaster ? body.Height : 1f);
        var runner = modelRoot.GetComponent<PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraintRuntime>();
        if (runner == null)
            runner = modelRoot.AddComponent<PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraintRuntime>();
        runner.Bind(modelRoot);
    }

    public static bool HasSerializableClothData(MagicaCloth cloth)
    {
        if (cloth == null) return false;
        try
        {
            var data = cloth.SerializeData;
            if (data == null) return false;
            if (data.rootBones != null && data.rootBones.Count > 0)
                return true;
            return true; // SerializeData present: allow single Initialize attempt
        }
        catch
        {
            return false;
        }
    }

    public static bool HasUsablePreBuild(MagicaCloth cloth)

    {
        if (cloth == null) return false;
        try
        {
            var s2 = cloth.GetSerializeData2();
            if (s2 == null) return false;
            var pre = s2.preBuildData;
            if (pre == null) return false;
            if (!pre.UsePreBuild()) return false;
            if (string.IsNullOrEmpty(pre.buildId)) return false;
            var result = pre.DataValidate();
            return result.IsSuccess();
        }
        catch
        {
            return false;
        }
    }

    public static void ApplyControllerBodyParam(MagicaClothController controller, PrismCharacterBodyParams.BodyParams body)
    {
        AffectedByBodyParamExtensions.ApplyBodyParam(controller, body.Height, body.Bust, body.Head);
    }

    public static HashSet<Transform> CollectManagedBones(GameObject modelRoot)
    {
        if (modelRoot == null) return new HashSet<Transform>();
        var holder = modelRoot.GetComponent<MagicaManagedBoneCache>();
        if (holder != null && holder.Bones != null)
            return new HashSet<Transform>(holder.Bones);
        return new HashSet<Transform>();
    }

    public static int WakeValidCloths(GameObject modelRoot)
    {
        if (modelRoot == null) return 0;
        var valid = 0;
        foreach (var cloth in modelRoot.GetComponentsInChildren<MagicaCloth>(true))
        {
            if (cloth == null) continue;
            try
            {
                if (!cloth.enabled)
                    cloth.enabled = true;
                if (!cloth.IsValid())
                    continue;
                // This API has an optional bool argument, not a parameterless
                // overload. Reflection with Type.EmptyTypes silently skipped it,
                // carrying the preceding action's particle positions/velocity
                // through Animator.Rebind and into an unrelated starting pose.
                cloth.ResetCloth(keepPose: false);
                try { cloth.SetParameterChange(); } catch { /* optional */ }
                valid++;
            }
            catch { /* keep playback path safe */ }
        }
        return valid;
    }

    public static void LogHairRootDiagnostics(MagicaCloth cloth, GameObject modelRoot)
    {
        if (!EnableHairRootDiagnostics || cloth == null || modelRoot == null)
            return;
        if (!LooksLikeHairCloth(cloth))
            return;

        var clothName = cloth.name ?? string.Empty;
        if (clothName.IndexOf("Back", System.StringComparison.OrdinalIgnoreCase) < 0 &&
            clothName.IndexOf("Pony", System.StringComparison.OrdinalIgnoreCase) < 0)
            return;

        try
        {
            var roots = cloth.SerializeData?.rootBones;
            if (roots == null || roots.Count == 0)
            {
                Debug.Log($"[MagicaRuntime][HairRoots] cloth={clothName}, roots=0");
                return;
            }

            var parts = new List<string>();
            foreach (var root in roots)
            {
                if (root == null)
                {
                    parts.Add("<null>");
                    continue;
                }
                parts.Add($"{root.name}@{BuildRelativePath(modelRoot.transform, root)}");
            }
            Debug.Log($"[MagicaRuntime][HairRoots] cloth={clothName}, roots={roots.Count}, {string.Join("|", parts)}");
        }
        catch (System.Exception ex)
        {
            Debug.Log($"[MagicaRuntime][HairRoots] cloth={clothName}, ex={ex.GetType().Name}");
        }
    }

    // Optional viewer-only fallback for incomplete recovered teams.  Keep it
    // disabled for parity: valid game PreBuild data must retain its authored
    // gravity, falloff and direction without viewer-side retuning.
    static void ApplyHairGravityTuning(MagicaCloth cloth)
    {
        if (!EnableViewerHairGravityTuning)
            return;
        if (cloth == null || !LooksLikeHairCloth(cloth) || cloth.SerializeData == null)
            return;
        try
        {
            var data = cloth.SerializeData;
            if (data.gravityDirection.y > -0.2f)
                data.gravityDirection = new Unity.Mathematics.float3(0f, -1f, 0f);
            if (data.gravity < 1.0f)
                data.gravity = 3.0f;
            if (data.gravityFalloff > 0.35f)
                data.gravityFalloff = 0.35f;
            cloth.SetParameterChange();
        }
        catch { /* optional runtime tuning */ }
    }

    static string BuildRelativePath(Transform root, Transform target)
    {
        if (target == null) return "<null>";
        var names = new List<string>();
        for (var t = target; t != null; t = t.parent)
        {
            names.Add(t.name);
            if (t == root) break;
        }
        names.Reverse();
        return string.Join("/", names);
    }

    public static void CollectValidBones(GameObject modelRoot, HashSet<Transform> managed)
    {
        if (modelRoot == null || managed == null) return;
        foreach (var cloth in modelRoot.GetComponentsInChildren<MagicaCloth>(true))
        {
            if (cloth == null) continue;
            try
            {
                if (cloth.IsValid())
                    CollectBoneClothBones(cloth, managed);
            }
            catch { /* ignore */ }
        }
    }

    static int CountValid(MagicaCloth[] cloths)
    {
        var n = 0;
        if (cloths == null) return 0;
        foreach (var c in cloths)
        {
            try { if (c != null && c.IsValid()) n++; } catch { }
        }
        return n;
    }

    static MagicaClothController FindController(MagicaClothController[] controllers, MagicaCloth cloth)
    {
        if (controllers == null || cloth == null) return null;
        foreach (var c in controllers)
        {
            if (c != null && c.MagicaCloth == cloth)
                return c;
        }
        // Fallback: controller on same GameObject / parent
        var onSame = cloth.GetComponent<MagicaClothController>();
        if (onSame != null) return onSame;
        return cloth.GetComponentInParent<MagicaClothController>();
    }

    /// <summary>
    /// Game way: only colliders from MagicaClothController.LoadedColliderControllers
    /// (resolved via collideCategories), never the whole body collider dump.
    /// </summary>
    public static int InjectWhitelistColliders(MagicaCloth cloth, MagicaClothController controller)
    {
        if (cloth?.SerializeData?.colliderCollisionConstraint == null || controller == null)
            return 0;

        var list = cloth.SerializeData.colliderCollisionConstraint.colliderList;
        if (list == null)
        {
            list = new List<ColliderComponent>();
            cloth.SerializeData.colliderCollisionConstraint.colliderList = list;
        }

        // If prefab already authored a non-empty list, keep it (game data).
        // Only fill when empty or we can add missing whitelist entries up to cap.
        var added = 0;
        var loaded = controller.LoadedColliderControllers;
        if (loaded == null || loaded.Count == 0)
            return 0;

        var cap = MaxCollidersPerCloth <= 0 ? int.MaxValue : Mathf.Max(4, MaxCollidersPerCloth);
        foreach (var entry in loaded)
        {
            if (list.Count >= cap) break;
            if (entry == null) continue;

            ColliderComponent col = null;
            try { col = entry.Collider; }
            catch { continue; }
            if (col == null) continue;
            // Unity fake-null
            if (!(Object)col) continue;
            if (list.Contains(col)) continue;

            list.Add(col);
            added++;
        }

        if (added > 0)
        {
            try { cloth.SetParameterChange(); } catch { /* ignore */ }
        }

        return added;
    }

    public static int CountLoadedColliderLinks(MagicaClothController controller)
    {
        var loaded = controller?.LoadedColliderControllers;
        if (loaded == null)
            return 0;

        var count = 0;
        foreach (var entry in loaded)
        {
            if (entry == null)
                continue;
            try
            {
                if (entry.Collider != null)
                    count++;
            }
            catch { /* ignore */ }
        }
        return count;
    }

    public static int CountEffectiveColliders(MagicaCloth cloth)
    {
        var list = cloth?.SerializeData?.colliderCollisionConstraint?.colliderList;
        if (list == null)
            return 0;

        var count = 0;
        foreach (var collider in list)
            if (collider != null && (Object)collider)
                count++;
        return count;
    }

    static void Store(GameObject modelRoot, HashSet<Transform> managed)
    {
        if (modelRoot == null) return;
        var holder = modelRoot.GetComponent<MagicaManagedBoneCache>();
        if (holder == null)
            holder = modelRoot.AddComponent<MagicaManagedBoneCache>();
        holder.Set(managed ?? new HashSet<Transform>());
    }

    static void CollectBoneClothBones(MagicaCloth cloth, HashSet<Transform> managed)
    {
        if (cloth?.SerializeData?.rootBones == null || managed == null) return;
        foreach (var root in cloth.SerializeData.rootBones)
        {
            if (root == null) continue;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t != null) managed.Add(t);
        }
    }

    public static int CollectHairBonesForValidMagicaRoots(IEnumerable<Transform> roots, HashSet<Transform> managed)
    {
        if (roots == null || managed == null)
            return 0;

        var added = 0;
        foreach (var root in roots)
        {
            if (root == null)
                continue;

            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t == null || string.IsNullOrEmpty(t.name))
                    continue;

                if (!t.name.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase))
                    continue;

                if (managed.Add(t))
                    added++;
            }
        }
        return added;
    }

    public static int CollectHairBonesForValidMagicaNames(GameObject modelRoot, IEnumerable<string> clothNames, HashSet<Transform> managed)
    {
        if (modelRoot == null || clothNames == null || managed == null)
            return 0;

        var prefixes = new List<string>();
        foreach (var name in clothNames)
        {
            if (string.IsNullOrEmpty(name))
                continue;
            if (!name.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase))
                continue;
            if (!prefixes.Contains(name))
                prefixes.Add(name);
        }

        if (prefixes.Count == 0)
            return 0;

        var added = 0;
        foreach (var t in modelRoot.GetComponentsInChildren<Transform>(true))
        {
            if (t == null || string.IsNullOrEmpty(t.name))
                continue;
            if (!t.name.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase))
                continue;

            var matched = false;
            foreach (var prefix in prefixes)
            {
                if (t.name.Equals(prefix, System.StringComparison.OrdinalIgnoreCase) ||
                    t.name.StartsWith(prefix + "_", System.StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
                continue;

            if (managed.Add(t))
                added++;
        }

        return added;
    }

    public static string BuildMagicaRuntimeSummary(GameObject modelRoot, int max = 12)
    {
        if (modelRoot == null || max <= 0)
            return string.Empty;

        var parts = new List<string>();
        foreach (var cloth in modelRoot.GetComponentsInChildren<MagicaCloth>(true))
        {
            if (cloth == null)
                continue;

            var isHair = LooksLikeHairCloth(cloth);
            var isSkirt = LooksLikeSkirtCloth(cloth);
            if (!isHair && !isSkirt)
                continue;

            try
            {
                var data = cloth.SerializeData;
                var roots = data?.rootBones != null ? data.rootBones.Count : 0;
                var colliders = CountEffectiveColliders(cloth);
                var inertia = data?.inertiaConstraint;
                var angle = data?.angleRestorationConstraint;
                var inertiaText = inertia != null
                    ? $"wi={inertia.worldInertia:0.###},di={inertia.depthInertia:0.###}"
                    : "inertia=null";
                parts.Add($"{cloth.name}:type={data?.clothType},roots={roots},cols={colliders},g={data?.gravity:0.###},gf={data?.gravityFalloff:0.###},agf={angle?.gravityFalloff:0.###},{inertiaText}");
            }
            catch (System.Exception ex)
            {
                parts.Add($"{cloth.name}:ex={ex.GetType().Name}");
            }

            if (parts.Count >= max)
                break;
        }

        return string.Join("|", parts);
    }

    public static Dictionary<string, Transform> BuildTransformNameMap(GameObject modelRoot, Transform preferredContext = null)
    {
        var map = new Dictionary<string, Transform>(256);
        if (modelRoot == null) return map;
        if (preferredContext != null)
        {
            var partRoot = FindPartRoot(modelRoot.transform, preferredContext);
            // Accessory acce rigs are detached below body Head during assembly.
            // A controller object can have the exact same name as its root bone.
            // Resolve to the skin's live transform, not that controller shell;
            // otherwise ownership misses the real bones and Spring double-drives
            // a chain still referenced by Magica's prebuilt proxy.
            foreach (var skin in partRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                foreach (var bone in skin.bones)
                    if (bone != null && (bone.name.Equals("acce", System.StringComparison.OrdinalIgnoreCase) ||
                        bone.name.StartsWith("acce_", System.StringComparison.OrdinalIgnoreCase) ||
                        bone.name.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase)))
                        AddTransformsByName(map, bone, false);
            AddTransformsByName(map, partRoot, false);
        }
        AddTransformsByName(map, modelRoot.transform, false);
        return map;
    }

    static Transform FindPartRoot(Transform modelRoot, Transform context)
    {
        if (modelRoot == null || context == null)
            return context;
        var current = context;
        while (current.parent != null && current.parent != modelRoot)
            current = current.parent;
        return current;
    }

    static void AddTransformsByName(Dictionary<string, Transform> map, Transform root, bool overwrite)
    {
        if (map == null || root == null) return;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t == null || string.IsNullOrEmpty(t.name)) continue;
            if (overwrite || !map.ContainsKey(t.name))
                map[t.name] = t;
        }
    }
}

public sealed class MagicaManagedBoneCache : MonoBehaviour
{
    public HashSet<Transform> Bones { get; private set; } = new HashSet<Transform>();
    public void Set(HashSet<Transform> bones) => Bones = bones ?? new HashSet<Transform>();
}

/// <summary>
/// Spreads Magica game activation across frames so Play mode does not hitch.
/// </summary>
public sealed class MagicaActivationRunner : MonoBehaviour
{
    Coroutine _routine;
    int _generation;

    public bool IsRunning => _routine != null;

    public void Begin(GameObject modelRoot, bool log)
    {
        _generation++;
        if (_routine != null)
            StopCoroutine(_routine);
        _routine = StartCoroutine(Run(modelRoot, log, _generation));
    }

    public void Cancel()
    {
        _generation++;
        if (_routine != null)
        {
            StopCoroutine(_routine);
            _routine = null;
            Debug.Log("[MagicaRuntime] game-stagger cancelled");
        }
    }

    IEnumerator Run(GameObject modelRoot, bool log, int generation)
    {
        if (modelRoot == null) yield break;

        // One frame for hierarchy to settle after attach.
        yield return null;
        if (generation != _generation) yield break;

        var cloths = modelRoot.GetComponentsInChildren<MagicaCloth>(true);
        if (cloths == null || cloths.Length == 0) yield break;

        // Repair/synthesize PRISM custom Magica shell references before LoadColliders.
        MagicaClothRuntimeActivator.RepairPrismMagicaBindings(modelRoot);

        // Phase A: groups + controllers (cheap, once)
        var groups = modelRoot.GetComponentsInChildren<MagicaClothGroup>(true);
        if (groups != null)
        {
            foreach (var group in groups)
            {
                if (group == null) continue;
                try
                {
                    group.Initialize();
                    var body = MagicaClothRuntimeActivator.ResolveBodyParams();
                    group.ApplyBodyParam(body.Height, body.Bust, body.Head);
                }
                catch { /* ignore */ }
            }
        }

        var controllers = modelRoot.GetComponentsInChildren<MagicaClothController>(true);
        if (controllers != null)
        {
            foreach (var c in controllers)
            {
                if (c == null) continue;
                try
                {
                    c.LoadColliders();
                    MagicaClothRuntimeActivator.ApplyControllerBodyParam(c, MagicaClothRuntimeActivator.ResolveBodyParams());
                }
                catch { /* ignore */ }
            }
        }

        yield return null;
        if (generation != _generation) yield break;

        var managed = new HashSet<Transform>();
        var perFrame = Mathf.Max(1, MagicaClothRuntimeActivator.ClothsPerFrame);
        var processed = 0;
        var valid = 0;
        var failed = 0;
        var collidersInjected = 0;
        var loadedColliderLinks = 0;
        var effectiveColliders = 0;
        var failedNames = new List<string>();
        var validHairCloths = 0;
        var validHairRoots = new HashSet<Transform>();

        for (var i = 0; i < cloths.Length; i++)
        {
            if (generation != _generation) yield break;
            var cloth = cloths[i];
            if (cloth == null) continue;
            var clothPerf = System.Diagnostics.Stopwatch.StartNew();
            var nameMapMs = 0L;
            var replaceMs = 0L;
            var colliderMs = 0L;
            var activateMs = 0L;

            try
            {
                if (!cloth.gameObject.activeSelf)
                    cloth.gameObject.SetActive(true);
                if (!cloth.enabled)
                    cloth.enabled = true;

                var stagePerf = System.Diagnostics.Stopwatch.StartNew();
                var nameMap = MagicaClothRuntimeActivator.BuildTransformNameMap(modelRoot, cloth.transform);
                stagePerf.Stop();
                nameMapMs = stagePerf.ElapsedMilliseconds;
                if (nameMap.Count > 0)
                {
                    stagePerf.Restart();
                    try { cloth.ReplaceTransform(nameMap); } catch { /* ignore */ }
                    stagePerf.Stop();
                    replaceMs = stagePerf.ElapsedMilliseconds;
                }

                MagicaClothController controller = null;
                if (controllers != null)
                {
                    foreach (var c in controllers)
                    {
                        if (c != null && c.MagicaCloth == cloth)
                        {
                            controller = c;
                            break;
                        }
                    }
                }
                if (controller == null)
                    controller = cloth.GetComponent<MagicaClothController>() ?? cloth.GetComponentInParent<MagicaClothController>();

                if (controller != null)
                {
                    stagePerf.Restart();
                    try
                    {
                        controller.LoadColliders();
                        loadedColliderLinks += MagicaClothRuntimeActivator.CountLoadedColliderLinks(controller);
                        collidersInjected += MagicaClothRuntimeActivator.InjectWhitelistColliders(cloth, controller);
                    }
                    catch { /* ignore */ }
                    stagePerf.Stop();
                    colliderMs = stagePerf.ElapsedMilliseconds;
                }
                effectiveColliders += MagicaClothRuntimeActivator.CountEffectiveColliders(cloth);
                var localResult = new MagicaClothRuntimeActivator.Result();
                var localManaged = new HashSet<Transform>();
                stagePerf.Restart();
                MagicaClothRuntimeActivator.TryActivateSingleCloth(cloth, false, ref localResult, localManaged);
                stagePerf.Stop();
                activateMs = stagePerf.ElapsedMilliseconds;
                if (localResult.valid > 0)
                {
                    valid += localResult.valid;
                    MagicaClothRuntimeActivator.LogHairRootDiagnostics(cloth, modelRoot);
                    if (MagicaClothRuntimeActivator.LooksLikeHairCloth(cloth))
                    {
                        validHairCloths += localResult.valid;
                        try
                        {
                            if (cloth.SerializeData?.rootBones != null)
                            {
                                foreach (var root in cloth.SerializeData.rootBones)
                                    if (root != null) validHairRoots.Add(root);
                            }
                        }
                        catch { /* optional diagnostic coverage */ }
                    }
                    foreach (var t in localManaged)
                        if (t != null) managed.Add(t);
                }
                else
                {
                    failed += System.Math.Max(1, localResult.failed);
                    failedNames.Add(cloth.name + "(" + MagicaClothRuntimeActivator.DescribeActivationReadiness(cloth) + ")");
                }
            }
            catch (System.Exception ex)
            {
                failed++;
                failedNames.Add(cloth != null ? cloth.name + "(ex:" + ex.GetType().Name + ")" : "<null>");
            }

            clothPerf.Stop();
            if (clothPerf.ElapsedMilliseconds >= 30)
                Debug.Log($"[MagicaRuntime][Perf] cloth={cloth.name} total={clothPerf.ElapsedMilliseconds}ms nameMap={nameMapMs}ms replace={replaceMs}ms colliders={colliderMs}ms activate={activateMs}ms");
            processed++;
            if (processed % perFrame == 0)
            {
                // Publish partial ownership so spring stops fighting finished cloths.
                var holder = modelRoot.GetComponent<MagicaManagedBoneCache>();
                if (holder == null) holder = modelRoot.AddComponent<MagicaManagedBoneCache>();
                holder.Set(new HashSet<Transform>(managed));
                var spring = modelRoot.GetComponent<SimpleSpringBonePhysics>();
                if (spring != null)
                    spring.SetMagicaManagedBones(managed);
                Debug.Log($"[MagicaRuntime] game-stagger progress processed={processed}/{cloths.Length}, valid={valid}, failed={failed}, managedBones={managed.Count}");
                yield return null;
            }
        }

        var promotedHairBones = validHairCloths > 0
            ? MagicaClothRuntimeActivator.CollectHairBonesForValidMagicaRoots(validHairRoots, managed)
            : 0;
        var finalHolder = modelRoot.GetComponent<MagicaManagedBoneCache>();
        if (finalHolder == null) finalHolder = modelRoot.AddComponent<MagicaManagedBoneCache>();
        finalHolder.Set(managed);
        var finalSpring = modelRoot.GetComponent<SimpleSpringBonePhysics>();
        if (finalSpring != null)
        {
            finalSpring.SetMagicaManagedBones(managed);
            if (managed.Count > 0)
                finalSpring.ResetSimulation(true);
            finalSpring.LogRemainingSpringSegments("Magica", 24);
        }

        MagicaClothRuntimeActivator.EnsureSkirtConstraintRunner(modelRoot);

        var failedText = failedNames.Count > 0 ? ", failedCloths=" + BuildFailedClothSummary(failedNames, 16) : string.Empty;
        Debug.Log($"[MagicaRuntime] game-stagger done processed={processed}, valid={valid}, failed={failed}, colliders={collidersInjected}, loadedLinks={loadedColliderLinks}, effectiveColliders={effectiveColliders}, managedBones={managed.Count}, validHair={validHairCloths}, promotedHairBones={promotedHairBones}{failedText}");
        Debug.Log($"[MagicaRuntime] runtime-summary {MagicaClothRuntimeActivator.BuildMagicaRuntimeSummary(modelRoot, 12)}");
        _routine = null;
    }

    static string BuildFailedClothSummary(List<string> names, int max)
    {
        if (names == null || names.Count == 0 || max <= 0)
            return string.Empty;

        var result = new List<string>();
        foreach (var name in names)
        {
            if (string.IsNullOrEmpty(name))
                continue;

            var exists = false;
            for (var i = 0; i < result.Count; i++)
            {
                if (string.Equals(result[i], name, System.StringComparison.Ordinal))
                {
                    exists = true;
                    break;
                }
            }

            if (exists)
                continue;

            result.Add(name);
            if (result.Count >= max)
                break;
        }

        return string.Join("|", result);
    }
}




