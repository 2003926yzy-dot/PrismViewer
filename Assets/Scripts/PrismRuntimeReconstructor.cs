using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

/// <summary>
/// Runtime reconstruction pass for PRISM character prefabs.
///
/// The AssetBundle prefabs keep most serialized data, but the original game
/// calls setup methods after parts are assembled.  This pass reconstructs the
/// important relationships those methods would normally establish before our
/// preview physics/export code reads the data.
/// </summary>
public static class PrismRuntimeReconstructor
{
    public sealed class Report
    {
        public int swayBones;
        public int swayStrings;
        public int rootBonesRebuilt;
        public int ownersRebuilt;
        public int swayBoneListsRebuilt;
        public int collisionTargetsRebuilt;
        public int forceDefaultsInjected;
        public int runtimeSwayStringsCreated;
        public int colliderParamsRebuilt;
        public int colliderParamsActive;
        public int swayPointsRebuilt;
        public int swayPointsActive;

        public override string ToString() =>
            $"swayBones={swayBones}, swayStrings={swayStrings}, rootBones={rootBonesRebuilt}, " +
            $"owners={ownersRebuilt}, lists={swayBoneListsRebuilt}, collisionTargets={collisionTargetsRebuilt}, " +
            $"forceDefaults={forceDefaultsInjected}, runtimeStrings={runtimeSwayStringsCreated}, " +
            $"colliderParams={colliderParamsActive}, colliderParamsNew={colliderParamsRebuilt}, " +
            $"points={swayPointsActive}, pointsNew={swayPointsRebuilt}";
    }

    public static Report Reconstruct(GameObject modelRoot, bool log = false)
    {
        Report result = null;
        var routine = ReconstructAsync(modelRoot, log, report => result = report);
        while (routine.MoveNext()) { }
        return result ?? new Report();
    }

    public static IEnumerator ReconstructAsync(GameObject modelRoot, bool log, System.Action<Report> onComplete = null)
    {
        var report = new Report();
        // Restart AFTER every yield below: time waiting for the next frame is
        // not reconstruction work and must not exhaust its fresh 6 ms budget.
        var frameBudget = System.Diagnostics.Stopwatch.StartNew();
        if (modelRoot == null)
        {
            onComplete?.Invoke(report);
            yield break;
        }

        var allTransforms = modelRoot.GetComponentsInChildren<Transform>(true);
        var swayBones = modelRoot.GetComponentsInChildren<PRISM.SwayBone>(true);
        var swayStrings = modelRoot.GetComponentsInChildren<PRISM.SwayString>(true);
        var swayRoots = new HashSet<Transform>(swayStrings
            .Where(s => s != null && s.rootBone != null).Select(s => s.rootBone));
        var transformsByName = new Dictionary<string, Transform>(System.StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < allTransforms.Length; i++)
        {
            var transform = allTransforms[i];
            if (transform != null && !transformsByName.ContainsKey(transform.name))
                transformsByName.Add(transform.name, transform);
            if ((i + 1) % 2048 == 0 || frameBudget.ElapsedMilliseconds >= 6)
            {
                yield return null;
                frameBudget.Restart();
            }
        }

        report.swayBones = swayBones.Length;
        report.swayStrings = swayStrings.Length;

        for (var i = 0; i < allTransforms.Length; i++)
        {
            var root = allTransforms[i];
            if (root != null && IsDynamicRootName(root.name) && HasDynamicChild(root) &&
                !HasDynamicParent(root) && !HasSwayOwner(root, swayRoots))
            {
                var sway = root.gameObject.AddComponent<PRISM.SwayString>();
                sway.rootBone = root;
                swayRoots.Add(root);
                sway.swayBone = FindNearestSwayBone(root, swayBones);
                sway.swayType = InferSwayType(root.name);
                sway.swaySubType = sway.swayType;
                sway.subRate = 0f;
                sway.forceParam = BuildDefaultForceParams(sway);
                ApplyDefaultCollisionFlagsIfEmpty(sway);
                report.runtimeSwayStringsCreated++;
            }
            if ((i + 1) % 512 == 0 || frameBudget.ElapsedMilliseconds >= 6)
            {
                yield return null;
                frameBudget.Restart();
            }
        }
        if (report.runtimeSwayStringsCreated > 0)
        {
            swayStrings = modelRoot.GetComponentsInChildren<PRISM.SwayString>(true);
            report.swayStrings = swayStrings.Length;
        }

        for (var i = 0; i < swayBones.Length; i++)
        {
            report.collisionTargetsRebuilt += ReconstructSwayBoneTargets(swayBones[i], allTransforms, transformsByName);
            if ((i + 1) % 3 == 0 || frameBudget.ElapsedMilliseconds >= 6)
            {
                yield return null;
                frameBudget.Restart();
            }
        }

        var colliderPerf = System.Diagnostics.Stopwatch.StartNew();
        var runtimeColliders = CollectRuntimeColliderSources(modelRoot);
        if (colliderPerf.ElapsedMilliseconds >= 30)
            Debug.Log($"[Perf] RuntimeReconstruct/CollectColliders: {colliderPerf.ElapsedMilliseconds}ms");
        if (frameBudget.ElapsedMilliseconds >= 6)
        {
            yield return null;
            frameBudget.Restart();
        }
        var processedSwayStrings = 0;
        foreach (var swayString in swayStrings)
        {
            if (swayString == null)
                continue;

            if (swayString.rootBone == null)
            {
                var root = InferSwayStringRoot(swayString);
                if (root != null)
                {
                    swayString.rootBone = root;
                    report.rootBonesRebuilt++;
                }
            }

            if (swayString.swayBone == null)
            {
                var owner = FindNearestSwayBone(swayString.transform, swayBones);
                if (owner != null)
                {
                    swayString.swayBone = owner;
                    report.ownersRebuilt++;
                }
            }

            if (swayString.forceParam == null || swayString.forceParam.Length == 0)
            {
                swayString.forceParam = BuildDefaultForceParams(swayString);
                report.forceDefaultsInjected++;
            }

            report.swayPointsRebuilt += ReconstructSwayStringPoints(swayString);
            ApplyDefaultCollisionFlagsIfEmpty(swayString);
            report.colliderParamsRebuilt += ReconstructSwayStringColliders(swayString, runtimeColliders);
            if (++processedSwayStrings % 4 == 0)
            {
                yield return null;
                frameBudget.Restart();
            }
            else if (frameBudget.ElapsedMilliseconds >= 6)
            {
                yield return null;
                frameBudget.Restart();
            }
        }
        report.colliderParamsActive = swayStrings.Count(s => s != null && CountActiveColliders(s.colliderParam) > 0);
        report.swayPointsActive = swayStrings.Sum(s => s != null && s.RestoredPoints != null ? s.RestoredPoints.Count : 0);

        for (var i = 0; i < swayBones.Length; i++)
        {
            var swayBone = swayBones[i];
            if (swayBone == null)
                continue;

            var owned = swayStrings
                .Where(s => s != null && (s.swayBone == swayBone || IsUnder(s.transform, swayBone.transform)))
                .Distinct()
                .ToList();
            if (owned.Count == 0)
                continue;

            swayBone.RuntimeSetStrings(owned);
            report.swayBoneListsRebuilt++;
            if ((i + 1) % 2 == 0 || frameBudget.ElapsedMilliseconds >= 6)
            {
                yield return null;
                frameBudget.Restart();
            }
        }

        if (log)
        {
            Debug.Log("[PrismRuntimeReconstructor] " + report);
            WriteReport(modelRoot, report);
        }

        onComplete?.Invoke(report);
    }

    static void WriteReport(GameObject modelRoot, Report report)
    {
        try
        {
            var desktop = System.Environment.GetFolderPath(System.Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(desktop))
                return;

            File.AppendAllText(
                Path.Combine(desktop, "prism_runtime_reconstruct_report.txt"),
                $"[{System.DateTime.Now:yyyy-MM-dd HH:mm:ss}] root='{(modelRoot != null ? modelRoot.name : "<null>")}' {report}\n");
        }
        catch
        {
            // Diagnostics only; never break character loading.
        }
    }

    static int ReconstructSwayBoneTargets(
        PRISM.SwayBone swayBone,
        Transform[] all,
        Dictionary<string, Transform> transformsByName)
    {
        if (swayBone == null || all == null || transformsByName == null)
            return 0;

        var changed = 0;
        changed += SetIfNull(ref swayBone.root, FindBest(all, transformsByName, "Root", "Hips", "J_Bip_C_Hips", "Bip001"));
        changed += SetIfNull(ref swayBone.atama, FindBest(all, transformsByName, "Head", "J_Head", "Bip001 Head"));
        changed += SetIfNull(ref swayBone.tempAtama, swayBone.atama != null ? swayBone.atama.transform : FindBest(all, transformsByName, "Head", "J_Head", "Bip001 Head"));
        changed += SetIfNull(ref swayBone.kataL, FindBest(all, transformsByName, "Shoulder_L", "LeftShoulder", "J_Bip_L_Shoulder", "Clavicle_L"));
        changed += SetIfNull(ref swayBone.kataR, FindBest(all, transformsByName, "Shoulder_R", "RightShoulder", "J_Bip_R_Shoulder", "Clavicle_R"));
        changed += SetIfNull(ref swayBone.armL, FindBest(all, transformsByName, "UpperArm_L", "LeftUpperArm", "J_Bip_L_UpperArm", "Arm_L"));
        changed += SetIfNull(ref swayBone.armR, FindBest(all, transformsByName, "UpperArm_R", "RightUpperArm", "J_Bip_R_UpperArm", "Arm_R"));
        changed += SetIfNull(ref swayBone.foreArmL, FindBest(all, transformsByName, "LowerArm_L", "LeftLowerArm", "J_Bip_L_LowerArm", "ForeArm_L"));
        changed += SetIfNull(ref swayBone.foreArmR, FindBest(all, transformsByName, "LowerArm_R", "RightLowerArm", "J_Bip_R_LowerArm", "ForeArm_R"));
        changed += SetIfNull(ref swayBone.chestL, FindBest(all, transformsByName, "Breast_L", "Chest_L", "J_Sec_L_Bust", "Bust_L"));
        changed += SetIfNull(ref swayBone.chestR, FindBest(all, transformsByName, "Breast_R", "Chest_R", "J_Sec_R_Bust", "Bust_R"));
        changed += SetIfNull(ref swayBone.spine1, FindBest(all, transformsByName, "Spine1", "Spine_1", "J_Bip_C_Spine"));
        changed += SetIfNull(ref swayBone.spine2, FindBest(all, transformsByName, "Spine2", "Chest", "J_Bip_C_Chest", "UpperChest"));
        changed += SetIfNull(ref swayBone.thighL, FindBest(all, transformsByName, "UpperLeg_L", "LeftUpperLeg", "J_Bip_L_UpperLeg", "Thigh_L"));
        changed += SetIfNull(ref swayBone.thighR, FindBest(all, transformsByName, "UpperLeg_R", "RightUpperLeg", "J_Bip_R_UpperLeg", "Thigh_R"));
        changed += SetIfNull(ref swayBone.calfL, FindBest(all, transformsByName, "LowerLeg_L", "LeftLowerLeg", "J_Bip_L_LowerLeg", "Calf_L"));
        changed += SetIfNull(ref swayBone.calfR, FindBest(all, transformsByName, "LowerLeg_R", "RightLowerLeg", "J_Bip_R_LowerLeg", "Calf_R"));
        return changed;
    }

    static int ReconstructSwayStringPoints(PRISM.SwayString swayString)
    {
        if (swayString == null || swayString.rootBone == null)
            return 0;
        if (swayString.points != null && swayString.points.Count > 0)
            return 0;

        var points = new List<global::SwayString.Point>();
        var maxDepth = EstimateSwayChainMaxDepth(swayString.rootBone);
        AddSwayPointRecursive(swayString, swayString.rootBone, -1, points, maxDepth);
        if (points.Count == 0)
            return 0;

        swayString.RuntimeSetPoints(points);
        return points.Count;
    }

    static void AddSwayPointRecursive(
        PRISM.SwayString swayString,
        Transform transform,
        int parentIndex,
        List<global::SwayString.Point> points,
        int maxDepth)
    {
        if (swayString == null || transform == null || points == null)
            return;

        var index = points.Count;
        var parentTransform = parentIndex >= 0 && parentIndex < points.Count ? points[parentIndex].transform : null;
        var localPosition = transform.localPosition;
        var initialLocal = GetListValue(swayString.RestoredInitialLocalPositions, index, localPosition);
        var collideOffset = GetListValue(swayString.RestoredCollisionOffsets, index, 0);
        var chainRate = EstimateSwayPointChainRate(swayString.rootBone, transform, maxDepth);
        var allowRadius = BuildSwayAllowRadius(swayString, chainRate);
        var parentMatrix = parentTransform != null
            ? parentTransform.worldToLocalMatrix * transform.localToWorldMatrix
            : Matrix4x4.identity;

        points.Add(new global::SwayString.Point
        {
            matParent = parentMatrix,
            transform = transform,
            parentIdx = parentIndex,
            lenFromParent = parentTransform != null ? Vector3.Distance(transform.position, parentTransform.position) : 0f,
            allowRadius = allowRadius,
            pos = transform.position,
            v = Vector3.zero,
            feedback = Vector3.zero,
            initPos = transform.position,
            zeroPos = transform.position,
            initRot = transform.localRotation,
            boneInitPos = initialLocal,
            collideOffset = collideOffset
        });

        foreach (Transform child in transform)
        {
            if (child == null)
                continue;
            if (!IsDynamicRootName(child.name))
                continue;
            AddSwayPointRecursive(swayString, child, index, points, maxDepth);
        }
    }

    static int EstimateSwayChainMaxDepth(Transform root)
    {
        if (root == null)
            return 1;

        var maxDepth = 1;
        foreach (var transform in root.GetComponentsInChildren<Transform>(true))
        {
            if (transform == null || transform == root || !IsDynamicRootName(transform.name))
                continue;
            var depth = 0;
            for (var current = transform; current != null && current != root; current = current.parent)
                if (IsDynamicRootName(current.name))
                    depth++;
            maxDepth = Mathf.Max(maxDepth, depth);
        }
        return maxDepth;
    }

    static float EstimateSwayPointChainRate(Transform root, Transform point, int maxDepth)
    {
        if (root == null || point == null)
            return 0f;

        var depth = 0;
        for (var current = point; current != null && current != root; current = current.parent)
            if (IsDynamicRootName(current.name))
                depth++;

        return Mathf.Clamp01(depth / (float)maxDepth);
    }

    static float[] BuildSwayAllowRadius(PRISM.SwayString swayString, float chainRate)
    {
        var values = new float[(int)global::SwayString.Collide.Max];
        if (swayString == null)
            return values;

        var root = Mathf.Max(0f, swayString.RestoredAdditionalCollisionRoot);
        var end = Mathf.Max(0f, swayString.RestoredAdditionalCollisionEnd);
        var minimum = Mathf.Max(0f, swayString.RestoredColliderMinimum);
        var radius = Mathf.Max(minimum, Mathf.Lerp(root, end, Mathf.Clamp01(chainRate)));
        for (var i = 0; i < values.Length; i++)
            values[i] = radius;
        return values;
    }

    static T GetListValue<T>(IReadOnlyList<T> values, int index, T fallback)
    {
        if (values != null && index >= 0 && index < values.Count)
            return values[index];
        return fallback;
    }

    static int CreateRuntimeSwayStrings(GameObject modelRoot, PRISM.SwayBone[] swayBones, Transform[] all)
    {
        if (modelRoot == null || all == null)
            return 0;

        var created = 0;
        var swayRoots = new HashSet<Transform>(modelRoot.GetComponentsInChildren<PRISM.SwayString>(true)
            .Where(s => s != null && s.rootBone != null).Select(s => s.rootBone));
        foreach (var root in all)
        {
            if (root == null || !IsDynamicRootName(root.name))
                continue;
            if (!HasDynamicChild(root))
                continue;
            if (HasDynamicParent(root))
                continue;
            if (HasSwayOwner(root, swayRoots))
                continue;

            var sway = root.gameObject.AddComponent<PRISM.SwayString>();
            sway.rootBone = root;
            swayRoots.Add(root);
            sway.swayBone = FindNearestSwayBone(root, swayBones);
            sway.swayType = InferSwayType(root.name);
            sway.swaySubType = sway.swayType;
            sway.subRate = 0f;
            sway.forceParam = BuildDefaultForceParams(sway);
            ApplyDefaultCollisionFlagsIfEmpty(sway);
            created++;
        }

        return created;
    }

    static bool HasSwayOwner(Transform root, HashSet<Transform> swayRoots)
    {
        if (root == null)
            return false;

        // Preserve the old direct-component guard for assets whose serialized
        // root reference still needs the inference pass below. Do not create a
        // second component before that existing owner has been repaired.
        if (root.GetComponent<PRISM.SwayString>() != null)
            return true;

        // Authored SwayStrings can live on a separate controller object and
        // reference their rootBone. Component ancestry alone misses those
        // owners and adds a competing inferred solver to the same chain.
        for (var current = root; current != null; current = current.parent)
        {
            if (swayRoots.Contains(current))
                return true;
        }

        return false;
    }

    static bool HasDynamicChild(Transform root)
    {
        if (root == null)
            return false;

        foreach (Transform child in root)
            if (child != null && IsDynamicRootName(child.name))
                return true;
        return false;
    }

    static bool HasDynamicParent(Transform root)
    {
        if (root == null || root.parent == null)
            return false;

        return IsSameDynamicFamily(root.parent.name, root.name);
    }

    static bool IsSameDynamicFamily(string parentName, string childName)
    {
        if (string.IsNullOrEmpty(parentName) || string.IsNullOrEmpty(childName))
            return false;

        if (parentName.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase))
            return childName.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase);
        if (parentName.StartsWith("Skirt_", System.StringComparison.OrdinalIgnoreCase))
            return childName.StartsWith("Skirt_", System.StringComparison.OrdinalIgnoreCase);
        if (parentName.StartsWith("acce_", System.StringComparison.OrdinalIgnoreCase))
            return childName.StartsWith("acce_", System.StringComparison.OrdinalIgnoreCase);
        if (parentName.StartsWith("Ribbon_", System.StringComparison.OrdinalIgnoreCase) ||
            parentName.StartsWith("ribbon_", System.StringComparison.OrdinalIgnoreCase))
            return childName.StartsWith("Ribbon_", System.StringComparison.OrdinalIgnoreCase) ||
                   childName.StartsWith("ribbon_", System.StringComparison.OrdinalIgnoreCase);
        return false;
    }

    static global::SwayString.Type InferSwayType(string rootName)
    {
        if (string.IsNullOrEmpty(rootName))
            return global::SwayString.Type.HairSmooth;

        if (rootName.StartsWith("Skirt_", System.StringComparison.OrdinalIgnoreCase))
            return global::SwayString.Type.ClothBundle;
        if (rootName.StartsWith("acce_", System.StringComparison.OrdinalIgnoreCase) ||
            rootName.StartsWith("Ribbon_", System.StringComparison.OrdinalIgnoreCase) ||
            rootName.StartsWith("ribbon_", System.StringComparison.OrdinalIgnoreCase))
            return global::SwayString.Type.AccessoryBundle;
        if (rootName.IndexOf("Long", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
            rootName.IndexOf("Back", System.StringComparison.OrdinalIgnoreCase) >= 0)
            return global::SwayString.Type.HairLong;
        return global::SwayString.Type.HairSmooth;
    }

    static Transform InferSwayStringRoot(PRISM.SwayString swayString)
    {
        if (swayString == null)
            return null;

        var current = swayString.transform;
        if (IsDynamicRootName(current.name))
            return current;

        foreach (var t in current.GetComponentsInChildren<Transform>(true))
            if (t != current && IsDynamicRootName(t.name))
                return t;

        foreach (Transform child in current)
            return child;

        return current;
    }

    static bool IsDynamicRootName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;

        return name.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Skirt_", System.StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("acce_", System.StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Ribbon_", System.StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("ribbon_", System.StringComparison.OrdinalIgnoreCase);
    }

    static PRISM.SwayBone FindNearestSwayBone(Transform from, PRISM.SwayBone[] swayBones)
    {
        if (from == null || swayBones == null || swayBones.Length == 0)
            return null;

        for (var current = from; current != null; current = current.parent)
        {
            var exact = swayBones.FirstOrDefault(s => s != null && s.transform == current);
            if (exact != null)
                return exact;
        }

        return swayBones
            .Where(s => s != null)
            .OrderBy(s => (s.transform.position - from.position).sqrMagnitude)
            .FirstOrDefault();
    }

    static global::SwayString.ForceParam[] BuildDefaultForceParams(PRISM.SwayString swayString)
    {
        var type = swayString != null ? swayString.swayType : global::SwayString.Type.HairSmooth;
        var isAccessory = type == global::SwayString.Type.AccessoryBundle || type == global::SwayString.Type.AccessoryPendulum;
        var isCloth = type == global::SwayString.Type.ClothBundle ||
                      type == global::SwayString.Type.ClothPointed ||
                      type == global::SwayString.Type.ClothSmooth;
        var isLongHair = type == global::SwayString.Type.HairLong || type == global::SwayString.Type.HairBundle;

        global::SwayString.ForceParam Make(float bend, float gravity, float inertia, float air, float deform) =>
            new()
            {
                notRotate = false,
                bendStrength = bend,
                baseGravity = gravity,
                inertiaMoment = inertia,
                airResistance = air,
                deformResistance = deform
            };

        if (isAccessory)
            return new[] { Make(28f, 0.10f, 0.12f, 0.72f, 8f), Make(34f, 0.08f, 0.10f, 0.68f, 10f) };
        if (isCloth)
            return new[] { Make(22f, 0.45f, 0.25f, 0.78f, 7f), Make(28f, 0.40f, 0.22f, 0.74f, 8f) };
        if (isLongHair)
            return new[] { Make(16f, 0.30f, 0.22f, 0.82f, 5f), Make(22f, 0.25f, 0.18f, 0.78f, 6f) };
        return new[] { Make(20f, 0.22f, 0.18f, 0.80f, 6f), Make(26f, 0.18f, 0.14f, 0.76f, 7f) };
    }

    static void ApplyDefaultCollisionFlagsIfEmpty(PRISM.SwayString swayString)
    {
        if (swayString == null || HasAnyCollisionFlag(swayString))
            return;

        var type = swayString.swayType;
        var isAccessory = type == global::SwayString.Type.AccessoryBundle || type == global::SwayString.Type.AccessoryPendulum;
        var isCloth = type == global::SwayString.Type.ClothBundle ||
                      type == global::SwayString.Type.ClothPointed ||
                      type == global::SwayString.Type.ClothSmooth;

        if (isCloth)
        {
            swayString.spineCollide = true;
            swayString.thighCollide = true;
            swayString.skirtCollide = true;
            swayString.armCollide = true;
            return;
        }

        swayString.headCollide = true;
        swayString.neckCollide = true;
        swayString.shoulderCollide = true;
        swayString.chestCollide = true;
        // Hair in the game is primarily constrained by head/neck/shoulder/chest.
        // Treating arms and hands as always-on hair colliders makes long hair
        // pop before visually touching the body during broad dance poses.
        swayString.armCollide = isAccessory;
        swayString.collideBothUpper = isAccessory;
    }

    static bool HasAnyCollisionFlag(PRISM.SwayString owner)
    {
        return owner != null &&
               (owner.headCollide || owner.headZCollide || owner.headXCollide ||
                owner.shoulderCollide || owner.spineCollide || owner.chestCollide ||
                owner.armCollide || owner.thighCollide || owner.skirtCollide ||
                owner.planeCollide || owner.sleeveCollide || owner.xzPlaneCollide ||
                owner.neckCollide || owner.collideBothUpper || owner.chestMoveCollide);
    }

    sealed class RuntimeColliderSource
    {
        public Transform marker;
        public Vector3 localPoint0;
        public Vector3 localPoint1;
        public float radius0;
        public float radius1;
        public string key;
        public string part;
        public int side;
    }

    static int ReconstructSwayStringColliders(PRISM.SwayString swayString, IReadOnlyList<RuntimeColliderSource> sources)
    {
        if (swayString == null || sources == null || sources.Count == 0)
            return 0;
        if (CountActiveColliders(swayString.colliderParam) > 0)
            return 0;

        var orderedSources = sources
            .Where(source => SourceAffectsSwayString(source, swayString))
            .OrderBy(source => SourcePriorityForSwayString(source, swayString))
            .ThenBy(source => SourceSidePenalty(source, swayString))
            .ThenBy(source => SourceExplicitColliderPriority(source))
            .ThenBy(source => source.marker != null && swayString.rootBone != null
                ? (source.marker.position - swayString.rootBone.position).sqrMagnitude
                : 0f);

        if (IsHairSway(swayString))
        {
            orderedSources = orderedSources
                .GroupBy(source => HairColliderBucket(source, swayString))
                .Select(group => group.First())
                .OrderBy(source => SourcePriorityForSwayString(source, swayString))
                .ThenBy(source => SourceSidePenalty(source, swayString))
                .ThenBy(source => SourceExplicitColliderPriority(source))
                .ThenBy(source => source.marker != null && swayString.rootBone != null
                    ? (source.marker.position - swayString.rootBone.position).sqrMagnitude
                    : 0f);
        }

        var selected = orderedSources
            .Take(MaxColliderCountForSwayString(swayString))
            .Select(source => new global::SwayString.ColliderParam
            {
                on = true,
                c0 = source.localPoint0,
                c1 = source.localPoint1,
                r0 = Mathf.Max(0f, source.radius0),
                r1 = Mathf.Max(0f, source.radius1),
                runtimeMarker = source.marker,
                runtimeKey = source.key
            })
            .ToArray();

        if (selected.Length == 0)
            return 0;

        swayString.colliderParam = selected;
        swayString.calcedParam = selected
            .Select(value => new global::SwayString.ColliderParam
            {
                on = value.on,
                c0 = value.c0,
                c1 = value.c1,
                r0 = value.r0,
                r1 = value.r1,
                runtimeMarker = value.runtimeMarker,
                runtimeKey = value.runtimeKey
            })
            .ToArray();

        var isHair = IsHairSway(swayString);
        var isAccessory = IsAccessorySway(swayString);
        if (swayString.angleCap <= 0)
            swayString.angleCap = DefaultRuntimeAngleCap(swayString);
        var defaultRoot = isHair ? (isAccessory ? 0.004f : 0.0015f) : 0.003f;
        var defaultEnd = isHair ? (isAccessory ? 0.006f : 0.0025f) : 0.006f;
        var restoredRoot = swayString.RestoredAdditionalCollisionRoot;
        var restoredEnd = swayString.RestoredAdditionalCollisionEnd;
        swayString.RuntimeSetCollisionTuning(
            swayString.RestoredColliderIndex,
            Mathf.Max(0f, swayString.RestoredColliderMinimum),
            restoredRoot > 0f ? restoredRoot : defaultRoot,
            restoredEnd > 0f ? restoredEnd : defaultEnd);

        return 1;
    }

    static int DefaultRuntimeAngleCap(PRISM.SwayString swayString)
    {
        if (swayString == null)
            return 45;
        if (IsAccessorySway(swayString))
            return 30;
        if (IsClothSway(swayString))
            return 38;
        if (swayString.swayType == global::SwayString.Type.HairLong ||
            swayString.swayType == global::SwayString.Type.HairBundle)
            return 48;
        if (swayString.swayType == global::SwayString.Type.HairFront)
            return 36;
        return 42;
    }

    static int SourceExplicitColliderPriority(RuntimeColliderSource source)
    {
        if (source == null || source.marker == null)
            return 2;
        return source.marker.name.IndexOf("Collider", System.StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1;
    }

    static string HairColliderBucket(RuntimeColliderSource source, PRISM.SwayString swayString)
    {
        if (source == null)
            return string.Empty;

        var part = source.part ?? string.Empty;
        if (part == "head" || part == "neck")
            return part;

        return part + ":" + source.side;
    }

    static int CountActiveColliders(global::SwayString.ColliderParam[] values) =>
        values == null ? 0 : values.Count(value => value != null && value.on);

    static int MaxColliderCountForSwayString(PRISM.SwayString swayString)
    {
        if (swayString == null)
            return 0;
        if (IsClothSway(swayString))
            return 10;
        if (IsAccessorySway(swayString))
            return 8;
        if (IsHairSway(swayString) && swayString.rootBone != null && InferNameSide(swayString.rootBone.name) != 0)
            return 4;
        return 6;
    }

    static int SourcePriorityForSwayString(RuntimeColliderSource source, PRISM.SwayString swayString)
    {
        if (source == null || swayString == null)
            return 999;

        var part = source.part ?? string.Empty;
        if (IsClothSway(swayString))
        {
            if (part == "hips") return 0;
            if (part == "thigh" || part == "leg") return 1;
            if (part == "spine") return 2;
            if (part == "arm" || part == "forearm") return 3;
            return 8;
        }

        if (IsAccessorySway(swayString))
        {
            if (part == "head") return 0;
            if (part == "neck") return 1;
            if (part == "shoulder") return 2;
            if (part == "chest") return 3;
            if (part == "arm" || part == "forearm") return 4;
            return 8;
        }

        if (part == "head") return 0;
        if (part == "neck") return 1;
        if (part == "shoulder") return 2;
        if (part == "chest") return 3;
        if (part == "spine") return 5;
        return 8;
    }

    static int SourceSidePenalty(RuntimeColliderSource source, PRISM.SwayString swayString)
    {
        if (source == null || swayString == null || swayString.rootBone == null)
            return 0;

        var rootSide = InferNameSide(swayString.rootBone.name);
        if (rootSide == 0 || source.side == 0)
            return 0;

        // Hair strands are split into L/R/C chains in the original setup.
        // Opposite-side shoulder/chest/arm capsules can push a strand before
        // it visually reaches the body, so keep them behind same-side sources.
        if (rootSide == source.side)
            return 0;

        var part = source.part ?? string.Empty;
        if (IsHairSway(swayString) &&
            (part == "shoulder" || part == "chest" || part == "arm" || part == "forearm"))
            return 50;

        return 8;
    }

    static bool SourceAffectsSwayString(RuntimeColliderSource source, PRISM.SwayString swayString)
    {
        if (source == null || swayString == null)
            return false;

        var part = source.part ?? string.Empty;
        if (IsHairSway(swayString) && swayString.rootBone != null)
        {
            var rootSide = InferNameSide(swayString.rootBone.name);
            if (rootSide != 0 && source.side != 0 && rootSide != source.side &&
                (part == "shoulder" || part == "chest" || part == "arm" || part == "forearm"))
                return false;
        }

        return part switch
        {
            "head" => swayString.headCollide || swayString.headXCollide || swayString.headZCollide,
            "neck" => swayString.neckCollide || swayString.headCollide,
            "shoulder" => swayString.shoulderCollide || swayString.collideBothUpper,
            "chest" => swayString.chestCollide || swayString.chestMoveCollide || swayString.collideBothUpper,
            "spine" => swayString.spineCollide,
            "forearm" => swayString.armCollide || swayString.sleeveCollide || swayString.collideBothUpper,
            "arm" => swayString.armCollide || swayString.sleeveCollide || swayString.collideBothUpper,
            "thigh" => swayString.thighCollide || swayString.skirtCollide,
            "leg" => swayString.thighCollide || swayString.skirtCollide,
            "hips" => swayString.skirtCollide,
            _ => false
        };
    }

    static bool IsHairSway(PRISM.SwayString swayString) =>
        swayString != null &&
        (swayString.swayType == global::SwayString.Type.HairPointed ||
         swayString.swayType == global::SwayString.Type.HairSmooth ||
         swayString.swayType == global::SwayString.Type.HairBundle ||
         swayString.swayType == global::SwayString.Type.HairFront ||
         swayString.swayType == global::SwayString.Type.HairLong);

    static bool IsAccessorySway(PRISM.SwayString swayString) =>
        swayString != null &&
        (swayString.swayType == global::SwayString.Type.AccessoryBundle ||
         swayString.swayType == global::SwayString.Type.AccessoryPendulum);

    static bool IsClothSway(PRISM.SwayString swayString) =>
        swayString != null &&
        (swayString.swayType == global::SwayString.Type.ClothBundle ||
         swayString.swayType == global::SwayString.Type.ClothPointed ||
         swayString.swayType == global::SwayString.Type.ClothSmooth);

    static List<RuntimeColliderSource> CollectRuntimeColliderSources(GameObject modelRoot)
    {
        var result = new List<RuntimeColliderSource>();
        if (modelRoot == null)
            return result;

        foreach (var component in modelRoot.GetComponentsInChildren<SwayBoneCollider>(true))
        {
            if (component == null)
                continue;

            var type = component.GetType();
            var c0 = FindField(type, "C0");
            var c1 = FindField(type, "C1");
            var r0 = FindField(type, "R0");
            var r1 = FindField(type, "R1");
            if (c0 == null || c1 == null || r0 == null || r1 == null)
                continue;

            AddRuntimeColliderSource(
                result,
                component.transform,
                (Vector3)c0.GetValue(component),
                (Vector3)c1.GetValue(component),
                (float)r0.GetValue(component),
                (float)r1.GetValue(component));
        }

        foreach (var component in modelRoot.GetComponentsInChildren<MagicaCloth2.ColliderComponent>(true))
        {
            if (component == null)
                continue;
            if (result.Any(source => source.marker == component.transform))
                continue;

            var typeName = component.GetType().FullName;
            if (typeName == "MagicaCloth2.MagicaCapsuleCollider")
            {
                var size = ReadMagicaSize(component);
                var radius0 = Mathf.Max(0f, size.x);
                var radius1 = Mathf.Max(0f, ReadBoolField(component, "radiusSeparation") ? size.y : size.x);
                var length = Mathf.Max(0f, size.z);
                var direction = ReadMagicaCapsuleDirection(component).normalized;
                if (direction.sqrMagnitude < 0.000001f)
                    direction = Vector3.up;

                var center = ReadVector3Field(component, "center");
                Vector3 localPoint0;
                Vector3 localPoint1;
                PrismMagicaColliderGeometry.CapsulePoints(center, direction, length,
                    radius0, radius1, ReadBoolField(component, "alignedOnCenter"),
                    out localPoint0, out localPoint1);

                AddRuntimeColliderSource(result, component.transform, localPoint0, localPoint1, radius0, radius1);
            }
            else if (typeName == "MagicaCloth2.MagicaSphereCollider")
            {
                var size = ReadMagicaSize(component);
                var radius = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
                var center = ReadVector3Field(component, "center");
                AddRuntimeColliderSource(result, component.transform, center, center, radius, radius);
            }
        }

        return result;
    }

    static void AddRuntimeColliderSource(
        List<RuntimeColliderSource> result,
        Transform marker,
        Vector3 localPoint0,
        Vector3 localPoint1,
        float radius0,
        float radius1)
    {
        if (result == null || marker == null)
            return;
        if (radius0 <= 0f && radius1 <= 0f)
            return;

        var key = GetColliderClassificationKey(marker).ToLowerInvariant();
        var part = GetBroadColliderPart(key);
        if (string.IsNullOrEmpty(part))
            return;
        // Keep Magica HairBack/HairFront colliders as body shells for hair.
        // Drop skirt/accessory self markers that are not body capsules.
        if (key.Contains("skirt") || key.Contains("accessory") || key.Contains("acce"))
            return;
        if (key.Contains("hair") &&
            !(key.Contains("hairback") || key.Contains("hairfront") || key.Contains("hair_")))
            return;

        result.Add(new RuntimeColliderSource
        {
            marker = marker,
            localPoint0 = localPoint0,
            localPoint1 = localPoint1,
            radius0 = radius0,
            radius1 = radius1,
            key = key,
            part = part,
            side = InferNameSide(key)
        });
    }

    static int InferNameSide(string name)
    {
        if (string.IsNullOrEmpty(name))
            return 0;

        var lower = name.ToLowerInvariant();
        if (lower.Contains("_l_") || lower.Contains("_l0") || lower.Contains("_l.") ||
            lower.Contains("left") || lower.Contains("chestl") ||
            lower.Contains("shoulderl") || lower.Contains("arm_l") || lower.Contains("hand_l"))
            return -1;
        if (lower.Contains("_r_") || lower.Contains("_r0") || lower.Contains("_r.") ||
            lower.Contains("right") || lower.Contains("chestr") ||
            lower.Contains("shoulderr") || lower.Contains("arm_r") || lower.Contains("hand_r"))
            return 1;
        return 0;
    }

    static string GetBroadColliderPart(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        if (key.Contains("head") || key.Contains("atama")) return "head";
        if (key.Contains("neck")) return "neck";
        if (key.Contains("forearm")) return "forearm";
        if (key.Contains("arm") || key.Contains("hand")) return "arm";
        if (key.Contains("shoulder") || key.Contains("kata")) return "shoulder";
        if (key.Contains("chest") || key.Contains("bust")) return "chest";
        if (key.Contains("spine")) return "spine";
        if (key.Contains("thigh") || key.Contains("upleg")) return "thigh";
        if (key.Contains("leg")) return "leg";
        if (key.Contains("hip")) return "hips";
        return string.Empty;
    }

    static string GetColliderClassificationKey(Transform marker)
    {
        if (marker == null)
            return string.Empty;

        foreach (var component in marker.GetComponents<Component>())
        {
            if (component == null)
                continue;
            var type = component.GetType();
            if (type.FullName == null ||
                !type.FullName.StartsWith("PRISM.Module.CustomMagicaCloth.", System.StringComparison.Ordinal))
                continue;

            var category = ReadStringPropertyOrField(component, "Category", "category");
            if (!string.IsNullOrEmpty(category))
                return category + " " + marker.name;
        }

        return marker.name + " " + GetParentNameKey(marker);
    }

    static string GetParentNameKey(Transform marker)
    {
        if (marker != null && !string.IsNullOrEmpty(GetBroadColliderPart(marker.name.ToLowerInvariant())))
            return string.Empty;
        for (var current = marker != null ? marker.parent : null; current != null; current = current.parent)
        {
            if (!string.IsNullOrEmpty(GetBroadColliderPart(current.name.ToLowerInvariant())))
                return current.name;
        }
        return string.Empty;
    }

    static bool IsMagicaColliderComponent(System.Type type)
    {
        for (var current = type; current != null; current = current.BaseType)
            if (current.FullName == "MagicaCloth2.ColliderComponent")
                return true;
        return false;
    }

    static Vector3 ReadMagicaSize(Component component)
    {
        var field = FindField(component.GetType(), "size");
        return field != null && field.GetValue(component) is Vector3 value ? value : Vector3.zero;
    }

    static Vector3 ReadVector3Field(Component component, string name)
    {
        var field = FindField(component.GetType(), name);
        return field != null && field.GetValue(component) is Vector3 value ? value : Vector3.zero;
    }

    static bool ReadBoolField(Component component, string name)
    {
        var field = FindField(component.GetType(), name);
        return field != null && field.GetValue(component) is bool value && value;
    }

    static Vector3 ReadMagicaCapsuleDirection(Component component)
    {
        var field = FindField(component.GetType(), "direction");
        var direction = field?.GetValue(component)?.ToString();
        var dir = direction switch
        {
            "X" => Vector3.right,
            "Y" => Vector3.up,
            "Z" => Vector3.forward,
            _ => Vector3.up,
        };
        return ReadBoolField(component, "reverseDirection") ? -dir : dir;
    }

    static string ReadStringPropertyOrField(Component component, string propertyName, string fieldName)
    {
        if (component == null)
            return null;

        var type = component.GetType();
        var property = type.GetProperty(propertyName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        if (property != null && property.GetValue(component) is string propertyValue)
            return propertyValue;

        var field = FindField(type, fieldName);
        return field != null && field.GetValue(component) is string fieldValue ? fieldValue : null;
    }

    static System.Reflection.FieldInfo FindField(System.Type type, string name)
    {
        for (var current = type; current != null; current = current.BaseType)
        {
            var field = current.GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (field != null)
                return field;
        }
        return null;
    }

    static int SetIfNull(ref GameObject target, Transform value)
    {
        if (target != null || value == null)
            return 0;

        target = value.gameObject;
        return 1;
    }

    static Transform FindBest(
        Transform[] all,
        Dictionary<string, Transform> transformsByName,
        params string[] names)
    {
        if (all == null || transformsByName == null || names == null)
            return null;

        foreach (var name in names)
        {
            if (transformsByName.TryGetValue(name, out var exact) && exact != null)
                return exact;
        }

        foreach (var name in names)
        {
            var contains = all.FirstOrDefault(t => t != null && t.name.IndexOf(name, System.StringComparison.OrdinalIgnoreCase) >= 0);
            if (contains != null)
                return contains;
        }

        return null;
    }

    static bool IsUnder(Transform child, Transform parent)
    {
        if (child == null || parent == null)
            return false;

        for (var current = child; current != null; current = current.parent)
            if (current == parent)
                return true;
        return false;
    }
}
