using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Scripting;

/// <summary>
/// Headless-ish outline probe: -prismSelfTest
/// Auto-loads char 18 (or first with dresses), cycles OutlineDiagMode, screenshots + report.
/// Must mirror ViewerUI: only entries with .prefab containers (skip prebuilddata.asset).
/// </summary>
[Preserve]
public sealed class PrismOutlineSelfTest : MonoBehaviour
{
    const string Flag = "-prismSelfTest";
    const string FbxFlag = "-prismFbxSelfTest";
    const string FaceFlag = "-prismFaceSelfTest";
    static bool _started;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (_started)
            return;
        if (Application.isEditor)
            return;
        if (Environment.GetCommandLineArgs().All(a =>
                !string.Equals(a, Flag, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(a, FaceFlag, StringComparison.OrdinalIgnoreCase)))
            return;

        // Automated screenshot runs must keep advancing while Codex/PowerShell
        // owns foreground focus. Hidden windows still capture black, so the test
        // remains windowed but no longer pauses asset loading in the background.
        Application.runInBackground = true;
        _started = true;
        var go = new GameObject("PrismOutlineSelfTest")
        {
            hideFlags = HideFlags.HideAndDontSave
        };
        DontDestroyOnLoad(go);
        go.AddComponent<PrismOutlineSelfTest>();
        Debug.Log("[PrismSelfTest] boot " + Flag);
    }

    IEnumerator Start()
    {
        var outDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "PrismViewer_logs", "selftest");
        Directory.CreateDirectory(outDir);
        // Clear stale identical screenshots from broken runs.
        try
        {
            foreach (var old in Directory.GetFiles(outDir, "mode_*.png"))
                File.Delete(old);
            foreach (var old in Directory.GetFiles(outDir, "face_*.png"))
                File.Delete(old);
        }
        catch { /* ignore */ }

        var report = Path.Combine(outDir, "report.txt");
        File.WriteAllText(report, "PrismOutlineSelfTest start " + DateTime.Now + "\n");
        Append(report, "marker=" + RecoveredPrismRendererFeature.ForceDrawBuildMarker);

        RecoveredPrismRendererFeature.ForceDrawOutline = true;
        RecoveredPrismRendererFeature.UseEndCameraOverlay = true;
        RecoveredPrismRendererFeature.PreferUrpAnim2D3DDraw = false;
        // v70: exercise CharacterOutline native + lift (not bridge).
        RecoveredPrismRendererFeature.PreferNativeAnim2D3DBody = true;
        RecoveredPrismRendererFeature.OutlineDiagMode = 0;
        Append(report, "preferNativeBody=" + RecoveredPrismRendererFeature.PreferNativeAnim2D3DBody);

        for (var i = 0; i < 900 && (CharacterDatabase.Instance == null || !CharacterDatabase.Instance.IsLoaded); i++)
            yield return null;

        var db = CharacterDatabase.Instance;
        if (db == null || !db.IsLoaded)
        {
            Append(report, "FAIL: CharacterDatabase not loaded");
            Quit(1);
            yield break;
        }

        // Prefer idol 18 (used by other dump tools); fallback first with prefab dresses.
        var charId = db.ByCharacter.ContainsKey("18") ? "18" : null;
        if (charId == null)
        {
            charId = db.ByCharacter.Keys
                .OrderBy(k => k)
                .FirstOrDefault(k => PrefabEntries(db.GetDresses(k)).Count > 0);
        }

        if (string.IsNullOrEmpty(charId))
        {
            Append(report, "FAIL: no character with prefab dresses");
            Quit(1);
            yield break;
        }

        var bodies = PrefabEntries(db.GetDresses(charId));
        var heads = PrefabEntries(db.GetHeads(charId));
        var hairs = PrefabEntries(db.GetHairs(charId));
        var accessories = PrefabEntries(db.GetAccessories(charId));
        Append(report, "char=" + charId +
                       " bodyPrefab=" + bodies.Count +
                       " headPrefab=" + heads.Count +
                       " hairPrefab=" + hairs.Count +
                       " accessoryPrefab=" + accessories.Count);

        if (bodies.Count == 0)
        {
            Append(report, "FAIL: zero .prefab body entries (raw GetDresses includes prebuilddata only)");
            Quit(1);
            yield break;
        }

        var body = bodies[0];
        Append(report, "body=" + body.BundleName + " containers=" + ContainerSummary(body));

        var loader = CharacterLoader.Instance;
        if (loader == null)
        {
            Append(report, "FAIL: CharacterLoader null");
            Quit(1);
            yield break;
        }

        // Prefer already-on original path; avoid re-Preload if boot already enabled it.
        if (!CharacterLoader.UseOriginalGameShaders)
        {
            Append(report, "enabling OriginalGameShaders");
            loader.OriginalGameShaders = true;
            yield return null;
        }
        else
        {
            Append(report, "OriginalGameShaders already on");
        }

        if (BundleManager.Instance != null)
        {
            if (!BundleManager.Instance.IsDepMapReady)
            {
                Append(report, "waiting dep map");
                BundleManager.Instance.BeginPreloadDepMap();
                var waitStart = Time.realtimeSinceStartup;
                while (!BundleManager.Instance.IsDepMapReady &&
                       Time.realtimeSinceStartup - waitStart < 30f)
                    yield return null;
            }
            Append(report, "depMapReady=" + BundleManager.Instance.IsDepMapReady);
        }

        // Prefetch with wall-clock budget — concurrent AB IO can hang forever on some runs.
        Append(report, "prefetch body begin");
        {
            var pf = loader.PrefetchPartAsync(body);
            var t0 = Time.realtimeSinceStartup;
            while (pf.MoveNext())
            {
                yield return pf.Current;
                if (Time.realtimeSinceStartup - t0 > 45f)
                {
                    Append(report, "prefetch body TIMEOUT 45s — LoadBody without warm cache");
                    break;
                }
            }
        }
        Append(report, "LoadBody");
        try { loader.LoadBody(body); }
        catch (Exception ex) { Append(report, "LoadBody exception: " + ex.Message); }

        yield return new WaitForSeconds(0.6f);

        if (heads.Count > 0)
        {
            Append(report, "head=" + heads[0].BundleName);
            {
                var pf = loader.PrefetchPartAsync(heads[0]);
                var t0 = Time.realtimeSinceStartup;
                while (pf.MoveNext())
                {
                    yield return pf.Current;
                    if (Time.realtimeSinceStartup - t0 > 30f)
                    {
                        Append(report, "prefetch head TIMEOUT");
                        break;
                    }
                }
            }
            try { loader.LoadHead(heads[0]); } catch (Exception ex) { Append(report, "LoadHead: " + ex.Message); }
            yield return new WaitForSeconds(0.4f);
        }

        if (Environment.GetCommandLineArgs().Any(a =>
                string.Equals(a, FaceFlag, StringComparison.OrdinalIgnoreCase)))
        {
            yield return ValidateOriginalFacialAnimation(loader, report);
            if (loader.CurrentFacialController != null)
            {
                loader.CurrentFacialController.AutoBlink = false;
                loader.CurrentFacialController.SetPreset("smile");
            }
            yield return null;
            yield return null;
            Append(report, DescribeFacialWeights(loader.CurrentHead, loader.CurrentFaceAnimator));
            loader.FrameModelForViewer("FaceSelfTestSmile");
            var faceOrbit = Camera.main != null
                ? Camera.main.GetComponent<OrbitCamera>()
                : FindFirstObjectByType<OrbitCamera>();
            if (faceOrbit != null &&
                TryGetFaceBounds(loader.CurrentModel, out var expressionBounds, out var expressionBoundsSummary))
            {
                Append(report, expressionBoundsSummary);
                faceOrbit.FocusBounds(expressionBounds);
                faceOrbit.SetOrbitView(0f, 2f);
                yield return CaptureScreenshot(outDir, report, "face_expression_smile.png");
            }
            if (Environment.GetCommandLineArgs().Any(a =>
                    string.Equals(a, FbxFlag, StringComparison.OrdinalIgnoreCase)))
            {
                yield return null;
                yield return null;
                FbxExporter.ExportCurrentModel(loader.CurrentModel);
                Append(report, "facialFbx: status=" + FbxExporter.LastStatus +
                               " output=" + FbxExporter.LastOutputPath);
            }
            Quit(0);
            yield break;
        }

        if (hairs.Count > 0)
        {
            Append(report, "hair=" + hairs[0].BundleName);
            {
                var pf = loader.PrefetchPartAsync(hairs[0]);
                var t0 = Time.realtimeSinceStartup;
                while (pf.MoveNext())
                {
                    yield return pf.Current;
                    if (Time.realtimeSinceStartup - t0 > 30f)
                    {
                        Append(report, "prefetch hair TIMEOUT");
                        break;
                    }
                }
            }
            try { loader.LoadHair(hairs[0]); } catch (Exception ex) { Append(report, "LoadHair: " + ex.Message); }
            yield return new WaitForSeconds(0.4f);
        }

        // Regression: the UI commonly loads head/hair first, then the user
        // clicks another costume. This reverse body-switch path previously
        // lost the face binding and left back hair in front of the costume.
        var bodySwitch = bodies.FirstOrDefault(e =>
            e.containers != null && e.containers.Any(c =>
                !string.IsNullOrEmpty(c) &&
                c.EndsWith("m_dress_2220_18anim_00.prefab", StringComparison.OrdinalIgnoreCase)));
        if (bodySwitch != null && bodySwitch != body)
        {
            Append(report, "regression bodySwitch=" + bodySwitch.BundleName +
                           " containers=" + ContainerSummary(bodySwitch));
            var pf = loader.PrefetchPartAsync(bodySwitch);
            var t0 = Time.realtimeSinceStartup;
            while (pf.MoveNext())
            {
                yield return pf.Current;
                if (Time.realtimeSinceStartup - t0 > 45f)
                {
                    Append(report, "prefetch bodySwitch TIMEOUT");
                    break;
                }
            }
            try { loader.LoadBody(bodySwitch); }
            catch (Exception ex) { Append(report, "LoadBody switch exception: " + ex.Message); }
            yield return new WaitForSeconds(0.8f);
        }

        var hairSwitch = hairs.FirstOrDefault(e =>
            string.Equals(e.BundleName, "QF7QEF376O67RC5Y7BYMGWOVYA", StringComparison.OrdinalIgnoreCase));
        if (hairSwitch != null && hairSwitch != hairs.FirstOrDefault())
        {
            Append(report, "regression hairSwitch=" + hairSwitch.BundleName +
                           " containers=" + ContainerSummary(hairSwitch));
            var pf = loader.PrefetchPartAsync(hairSwitch);
            var t0 = Time.realtimeSinceStartup;
            while (pf.MoveNext())
            {
                yield return pf.Current;
                if (Time.realtimeSinceStartup - t0 > 35f)
                {
                    Append(report, "prefetch hairSwitch TIMEOUT");
                    break;
                }
            }
            try { loader.LoadHair(hairSwitch); }
            catch (Exception ex) { Append(report, "LoadHair switch exception: " + ex.Message); }
            yield return new WaitForSeconds(1.2f);
        }

        // Exact 18_025_00000 case: the hair code is zero, so headwear must
        // fall back to the selected 2220 dress coordinate.
        var coordinateHeadwear = accessories.FirstOrDefault(e =>
            string.Equals(e.BundleName, "FPMCNR5KO7JPUG7RGB4DNVOBGY", StringComparison.OrdinalIgnoreCase));
        if (hairSwitch != null && coordinateHeadwear != null)
        {
            var springBeforeHeadwear = loader.CurrentModel != null
                ? loader.CurrentModel.GetComponent<SimpleSpringBonePhysics>()
                : null;
            var springSegmentsBeforeHeadwear = springBeforeHeadwear != null
                ? springBeforeHeadwear.SegmentCount
                : -1;
            Append(report, "regression zeroCodeHairHeadwear=" + coordinateHeadwear.BundleName +
                           " containers=" + ContainerSummary(coordinateHeadwear));
            var pf = loader.PrefetchPartAsync(coordinateHeadwear);
            var t0 = Time.realtimeSinceStartup;
            while (pf.MoveNext())
            {
                yield return pf.Current;
                if (Time.realtimeSinceStartup - t0 > 35f)
                {
                    Append(report, "prefetch zeroCodeHairHeadwear TIMEOUT");
                    break;
                }
            }

            try { loader.LoadAccessory(coordinateHeadwear.BundleName, coordinateHeadwear); }
            catch (Exception ex) { Append(report, "LoadAccessory zero-code hair fallback exception: " + ex.Message); }
            yield return new WaitForSeconds(0.8f);
            var accessoryRoot = loader.CurrentModel == null ? null :
                loader.CurrentModel.GetComponentsInChildren<Transform>(true).FirstOrDefault(t =>
                    t != null && t.name.Equals(
                        "Accessory_" + coordinateHeadwear.BundleName,
                        StringComparison.OrdinalIgnoreCase));
            var accessoryRenderers = accessoryRoot != null
                ? accessoryRoot.GetComponentsInChildren<Renderer>(true)
                : Array.Empty<Renderer>();
            var accessorySkinBones = accessoryRenderers
                .OfType<SkinnedMeshRenderer>()
                .SelectMany(r => r.bones ?? Array.Empty<Transform>())
                .Where(t => t != null)
                .ToArray();
            var localAccessoryBones = new HashSet<Transform>(accessorySkinBones.Where(t =>
                t.name.Equals("acce", StringComparison.OrdinalIgnoreCase) ||
                t.name.StartsWith("acce_", StringComparison.OrdinalIgnoreCase) ||
                t.name.StartsWith("Ribbon_", StringComparison.OrdinalIgnoreCase)));
            var localDynamicBoneReferences = accessoryRenderers
                .OfType<SkinnedMeshRenderer>()
                .SelectMany(r => r.bones ?? Array.Empty<Transform>())
                .Count(localAccessoryBones.Contains);
            var currentHairBones = loader.CurrentHair == null
                ? new HashSet<Transform>()
                : new HashSet<Transform>(loader.CurrentHair
                    .GetComponentsInChildren<Transform>(true)
                    .Where(t => t != null &&
                                (t.name.Equals("HAIR", StringComparison.OrdinalIgnoreCase) ||
                                 t.name.StartsWith("HAIR_", StringComparison.OrdinalIgnoreCase))));
            if (loader.CurrentHair != null)
            {
                foreach (var cloth in loader.CurrentHair
                             .GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true))
                {
                    var roots = cloth?.SerializeData?.rootBones;
                    if (roots == null)
                        continue;
                    foreach (var root in roots)
                    {
                        if (root == null)
                            continue;
                        foreach (var bone in root.GetComponentsInChildren<Transform>(true))
                            if (bone != null &&
                                (bone.name.Equals("HAIR", StringComparison.OrdinalIgnoreCase) ||
                                 bone.name.StartsWith("HAIR_", StringComparison.OrdinalIgnoreCase)))
                                currentHairBones.Add(bone);
                    }
                }
            }
            var currentHairBoneReferences = accessoryRenderers
                .OfType<SkinnedMeshRenderer>()
                .SelectMany(r => r.bones ?? Array.Empty<Transform>())
                .Count(currentHairBones.Contains);
            var referencedLiveHairBones = accessoryRenderers
                .OfType<SkinnedMeshRenderer>()
                .SelectMany(r => r.bones ?? Array.Empty<Transform>())
                .Where(currentHairBones.Contains)
                .Distinct()
                .ToArray();
            var localShadowHairBones = accessoryRenderers
                .OfType<SkinnedMeshRenderer>()
                .SelectMany(r => r.bones ?? Array.Empty<Transform>())
                .Where(t => t != null &&
                            !currentHairBones.Contains(t) &&
                            (t.name.Equals("HAIR", StringComparison.OrdinalIgnoreCase) ||
                             t.name.StartsWith("HAIR_", StringComparison.OrdinalIgnoreCase)))
                .Distinct()
                .ToArray();
            var localShadowHairBoneReferences = accessoryRenderers
                .OfType<SkinnedMeshRenderer>()
                .SelectMany(r => r.bones ?? Array.Empty<Transform>())
                .Count(localShadowHairBones.Contains);
            foreach (var liveHairBone in referencedLiveHairBones
                         .OrderBy(t => GetTransformPath(t))
                         .Take(12))
                Append(report, "accessoryLiveHairBinding: " + GetTransformPath(liveHairBone));
            var detachedAcceRoot = accessorySkinBones.FirstOrDefault(t =>
                t.name.Equals("acce", StringComparison.OrdinalIgnoreCase));
            var acceAttachedToHead = detachedAcceRoot != null &&
                                     detachedAcceRoot.parent != null &&
                                     detachedAcceRoot.parent.name.Equals("Head", StringComparison.OrdinalIgnoreCase);
            foreach (var accessoryRenderer in accessoryRenderers.OfType<SkinnedMeshRenderer>())
                Append(report, DescribeAccessorySkinBinding(accessoryRenderer, accessoryRoot));
            var hairSkinRoot = referencedLiveHairBones
                .Select(bone => FindAncestorNamed(bone, "HAIR"))
                .FirstOrDefault(root => root != null);
            var gameHairTraversal = hairSkinRoot != null
                ? hairSkinRoot.GetComponentsInChildren<Transform>()
                : Array.Empty<Transform>();
            var gameExactHairBinding = hairSkinRoot != null &&
                                       referencedLiveHairBones.All(boundBone =>
                                           gameHairTraversal.FirstOrDefault(candidate =>
                                               candidate != null &&
                                               candidate.name == boundBone.name) == boundBone);
            var originalAccessoryWeightsPreserved = !accessoryRenderers
                .OfType<SkinnedMeshRenderer>()
                .Any(renderer =>
                    renderer != null &&
                    renderer.sharedMesh != null &&
                    renderer.sharedMesh.name.IndexOf(
                        "_RuntimeOriginalHairFixed",
                        StringComparison.OrdinalIgnoreCase) >= 0);
            var activeHeadwear = accessoryRenderers.Count(r =>
                r != null && r.enabled && r.gameObject.activeInHierarchy);
            var hasHeadwearBounds = false;
            var headwearBounds = new Bounds();
            foreach (var renderer in accessoryRenderers)
            {
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;
                if (!hasHeadwearBounds)
                {
                    headwearBounds = renderer.bounds;
                    hasHeadwearBounds = true;
                }
                else
                {
                    headwearBounds.Encapsulate(renderer.bounds);
                }
            }
            var placedAtHead = hasHeadwearBounds &&
                               Mathf.Abs(headwearBounds.center.x) < 0.75f &&
                               headwearBounds.center.y > 1.15f &&
                               headwearBounds.center.y < 1.85f &&
                               Mathf.Abs(headwearBounds.center.z) < 0.75f;
            Append(report, "zeroCodeHairHeadwear: " +
                           (activeHeadwear > 0 &&
                            placedAtHead &&
                            localDynamicBoneReferences > 0 &&
                            acceAttachedToHead &&
                            currentHairBoneReferences > 0 &&
                            localShadowHairBoneReferences == 0 &&
                            gameExactHairBinding &&
                            originalAccessoryWeightsPreserved
                               ? "OK"
                               : "FAIL") +
                           " activeRenderers=" + activeHeadwear +
                           " localDynamicBones=" + localAccessoryBones.Count +
                           " localDynamicBoneRefs=" + localDynamicBoneReferences +
                           " currentHairBoneRefs=" + currentHairBoneReferences +
                           " localShadowHairBoneRefs=" + localShadowHairBoneReferences +
                           " gameExactHairBinding=" + gameExactHairBinding +
                           " originalAccessoryWeightsPreserved=" + originalAccessoryWeightsPreserved +
                           " acceParent=" + (detachedAcceRoot != null && detachedAcceRoot.parent != null
                               ? detachedAcceRoot.parent.name
                               : "<none>") +
                           " parent=" + (accessoryRoot != null && accessoryRoot.parent != null
                               ? accessoryRoot.parent.name
                               : "<none>") +
                           " boundsCenter=" + (hasHeadwearBounds ? headwearBounds.center.ToString("F3") : "<none>") +
                           " boundsSize=" + (hasHeadwearBounds ? headwearBounds.size.ToString("F3") : "<none>"));
            loader.FrameModelForViewer("ZeroCodeHairHeadwear");
            yield return new WaitForSeconds(0.4f);
            yield return CaptureScreenshot(outDir, report, "zero_code_hair_headwear.png");
            // The accessory must point at the exact same Transform instances
            // that the selected hairstyle's Magica/Sway simulation drives.
            var liveHairRotationsBeforePhysics = referencedLiveHairBones
                .Where(t => t != null)
                .ToDictionary(t => t, t => t.localRotation);
            yield return new WaitForSeconds(2.2f);
            var accessorySpring = loader.CurrentModel != null
                ? loader.CurrentModel.GetComponent<SimpleSpringBonePhysics>()
                : null;
            var remainingAccessorySpringSegments = accessorySpring != null
                ? accessorySpring.SegmentCount
                : -1;
            var movedLiveHairBones = liveHairRotationsBeforePhysics.Count(pair =>
                pair.Key != null &&
                Quaternion.Angle(pair.Value, pair.Key.localRotation) > 0.02f);
            Append(report, "zeroCodeHairHeadwearPhysics: " +
                           (accessorySpring != null &&
                            referencedLiveHairBones.Length > 0 &&
                            currentHairBoneReferences > 0 &&
                            localShadowHairBoneReferences == 0
                               ? "OK"
                               : "FAIL") +
                           " baselineSpringSegments=" + springSegmentsBeforeHeadwear +
                           " withHeadwearSpringSegments=" + remainingAccessorySpringSegments +
                           " liveHairBoneRefs=" + currentHairBoneReferences +
                           " uniqueLiveHairBones=" + referencedLiveHairBones.Length +
                           " movedLiveHairBones=" + movedLiveHairBones +
                           "/" + liveHairRotationsBeforePhysics.Count);
            loader.ClearAccessory(coordinateHeadwear.BundleName);
        }

        // Regression: several hairstyles carry their headwear inside the hair
        // prefab instead of exposing a separate m_acce prefab.  These nodes are
        // frequently authored inactive and must become visible with the hair.
        var embeddedAccessoryHair = hairs.FirstOrDefault(e =>
            e.containers != null && e.containers.Any(c =>
                c.EndsWith("m_hair_18_001_42072.prefab", StringComparison.OrdinalIgnoreCase)));
        if (embeddedAccessoryHair != null)
        {
            Append(report, "regression embeddedAccessoryHair=" + embeddedAccessoryHair.BundleName +
                           " containers=" + ContainerSummary(embeddedAccessoryHair));
            var pf = loader.PrefetchPartAsync(embeddedAccessoryHair);
            var t0 = Time.realtimeSinceStartup;
            while (pf.MoveNext())
            {
                yield return pf.Current;
                if (Time.realtimeSinceStartup - t0 > 35f)
                {
                    Append(report, "prefetch embeddedAccessoryHair TIMEOUT");
                    break;
                }
            }
            try { loader.LoadHair(embeddedAccessoryHair); }
            catch (Exception ex) { Append(report, "LoadHair embedded accessory exception: " + ex.Message); }
            yield return new WaitForSeconds(1.2f);

            var activeAccessoryRenderers = loader.CurrentHair == null ? 0 :
                loader.CurrentHair.GetComponentsInChildren<Renderer>(true).Count(r =>
                    r != null && r.enabled && r.gameObject.activeInHierarchy &&
                    (GetTransformPath(r.transform).IndexOf("acce_geoGp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     GetTransformPath(r.transform).IndexOf("/hat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     GetTransformPath(r.transform).IndexOf("headwear", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     GetTransformPath(r.transform).IndexOf("headacce", StringComparison.OrdinalIgnoreCase) >= 0));
            Append(report, "embeddedHairAccessory: " +
                           (activeAccessoryRenderers > 0 ? "OK" : "FAIL") +
                           " activeRenderers=" + activeAccessoryRenderers);
        }

        loader.FrameModelForViewer("SelfTest");
        var smrN = 0;
        var verts = 0;
        if (loader.CurrentModel != null)
        {
            var smrs = loader.CurrentModel.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            smrN = smrs.Length;
            for (var i = 0; i < smrs.Length; i++)
                if (smrs[i] != null && smrs[i].sharedMesh != null)
                    verts += smrs[i].sharedMesh.vertexCount;
        }

        Append(report, "model=" + (loader.CurrentModel != null ? loader.CurrentModel.name : "null") +
                       " original=" + CharacterLoader.UseOriginalGameShaders +
                       " smr=" + smrN + " meshVerts=" + verts);
        Append(report, DescribeFaceRendererState(loader.CurrentModel));
        Append(report, DescribeEyeUvAndMaskState(loader.CurrentModel));
        yield return ValidateOriginalFacialAnimation(loader, report);

        if (smrN == 0 || verts < 100)
        {
            Append(report, "FAIL: model empty after load (smr/verts) — abort before false-negative screenshots");
            Quit(2);
            yield break;
        }

        if (Environment.GetCommandLineArgs().Any(a =>
                string.Equals(a, FbxFlag, StringComparison.OrdinalIgnoreCase)))
        {
            yield return RunRuntimeFbxSelfTest(db, charId, loader, report);
            yield break;
        }

        // Wait force-draw inventory
        RecoveredPrismRendererFeature.InvalidateDrawList();
        for (var i = 0; i < 120; i++)
        {
            yield return null;
            if (i == 40 || i == 80)
                RecoveredPrismRendererFeature.InvalidateDrawList();
        }

        var modes = new[] { 0, 3, 1 };
        var labels = new[] { "bodyShellAfter", "skip", "inflate2x" };

        // Hide UI so ScreenCapture is mostly the 3D view (force-draw writes CameraTarget/backbuffer).
        var canvases = UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        var canvasPrev = new bool[canvases.Length];
        for (var i = 0; i < canvases.Length; i++)
        {
            canvasPrev[i] = canvases[i] != null && canvases[i].enabled;
            if (canvases[i] != null)
                canvases[i].enabled = false;
        }

        // v74: photograph both longitudinal camera directions with and without
        // the hair part. This separates a missing face from camera reversal or a
        // hair/bone occlusion without changing material bindings.
        var orbit = Camera.main != null
            ? Camera.main.GetComponent<OrbitCamera>()
            : FindFirstObjectByType<OrbitCamera>();
        if (orbit != null && TryGetFaceBounds(loader.CurrentModel, out var faceBounds, out var faceBoundsSummary))
        {
            Append(report, faceBoundsSummary);
            orbit.FocusBounds(faceBounds);
            RecoveredPrismRendererFeature.OutlineDiagMode = 0;
            RecoveredPrismRendererFeature.InvalidateDrawList();
            yield return new WaitForSeconds(1.2f);

            orbit.SetOrbitView(0f, 2f);
            yield return CaptureScreenshot(outDir, report, "face_yaw000_with_hair.png");
            orbit.SetOrbitView(180f, 2f);
            yield return CaptureScreenshot(outDir, report, "face_yaw180_with_hair.png");

            orbit.SetOrbitView(0f, 2f);
            var disabledFaceLine = DisableActiveRenderers(
                loader.CurrentModel,
                n => n == "faceline");
            RecoveredPrismRendererFeature.InvalidateDrawList();
            yield return CaptureScreenshot(outDir, report, "face_probe_no_faceline.png");
            RestoreRenderers(disabledFaceLine);

            var disabledMouthDetails = DisableActiveRenderers(
                loader.CurrentModel,
                n => n == "mouthline" || n == "teeth" || n == "tongue" || n == "mouth_inner");
            RecoveredPrismRendererFeature.InvalidateDrawList();
            yield return CaptureScreenshot(outDir, report, "face_probe_no_mouth_details.png");
            RestoreRenderers(disabledMouthDetails);

            var disabledEyeDetails = DisableActiveRenderers(
                loader.CurrentModel,
                n => n.Contains("eyelash") || n.Contains("eyebrow"));
            RecoveredPrismRendererFeature.InvalidateDrawList();
            yield return CaptureScreenshot(outDir, report, "face_probe_eyes_sclera_only.png");
            RestoreRenderers(disabledEyeDetails);

            // v82 diagnostic: CharacterLoader normally disables the game's
            // stencil writers/readers. Temporarily re-enable each half of the
            // mask chain so screenshots prove whether the missing mouth/iris is
            // caused by those renderers, without changing the normal viewer.
            var enabledMouthMasks = EnableRenderers(
                loader.CurrentModel,
                n => n.Contains("mouth_hole") || n == "mouth_inner");
            RecoveredPrismRendererFeature.InvalidateDrawList();
            yield return CaptureScreenshot(outDir, report, "face_probe_mouth_masks_enabled.png");
            RestoreRendererStates(enabledMouthMasks);

            var enabledEyeMasks = EnableRenderers(
                loader.CurrentModel,
                n => n.Contains("eye_hole"));
            RecoveredPrismRendererFeature.InvalidateDrawList();
            yield return CaptureScreenshot(outDir, report, "face_probe_eye_masks_enabled.png");
            RestoreRendererStates(enabledEyeMasks);

            SetEyeDebugMode(loader.CurrentModel, 1f);
            yield return CaptureScreenshot(outDir, report, "face_probe_eye_raw_iris_rgb.png");
            SetEyeDebugMode(loader.CurrentModel, 2f);
            yield return CaptureScreenshot(outDir, report, "face_probe_eye_raw_iris_alpha.png");
            SetEyeDebugMode(loader.CurrentModel, 0f);

            var hiddenOutsideHead = DisableRenderersOutsideRoot(
                loader.CurrentModel,
                loader.CurrentHead);
            RecoveredPrismRendererFeature.InvalidateDrawList();
            yield return CaptureScreenshot(outDir, report, "face_probe_head_only.png");
            RestoreRendererStates(hiddenOutsideHead);
            RecoveredPrismRendererFeature.InvalidateDrawList();

            var hairRoot = loader.CurrentHair;
            var hairWasActive = hairRoot != null && hairRoot.activeSelf;
            if (hairRoot != null)
                hairRoot.SetActive(false);
            RecoveredPrismRendererFeature.InvalidateDrawList();
            yield return new WaitForSeconds(0.5f);
            orbit.SetOrbitView(0f, 2f);
            yield return CaptureScreenshot(outDir, report, "face_yaw000_no_hair.png");
            orbit.SetOrbitView(180f, 2f);
            yield return CaptureScreenshot(outDir, report, "face_yaw180_no_hair.png");
            if (hairRoot != null)
                hairRoot.SetActive(hairWasActive);
            RecoveredPrismRendererFeature.InvalidateDrawList();
        }
        else
        {
            Append(report, "FAIL: no active face/eye renderer bounds for front capture");
        }

        // Restore the full-body front view before the existing outline modes.
        loader.FrameModelForViewer("SelfTestFullBodyFront");
        orbit = Camera.main != null
            ? Camera.main.GetComponent<OrbitCamera>()
            : FindFirstObjectByType<OrbitCamera>();
        if (orbit != null)
            orbit.SetOrbitView(OrbitCamera.DefaultModelYaw, OrbitCamera.DefaultModelPitch);
        yield return new WaitForSeconds(0.5f);

        for (var m = 0; m < modes.Length; m++)
        {
            RecoveredPrismRendererFeature.OutlineDiagMode = modes[m];
            RecoveredPrismRendererFeature.InvalidateDrawList();
            Append(report, "mode=" + modes[m] + " " + labels[m] + " begin");

            // Settle bake + force-draw under the new mode (real player frame, not cam.Render).
            yield return new WaitForSeconds(1.5f);
            yield return new WaitForEndOfFrame();

            var shot = Path.Combine(outDir, "mode_" + modes[m] + "_" + labels[m] + ".png");
            try
            {
                ScreenCapture.CaptureScreenshot(shot);
                Append(report, "screenshot screen queued " + shot);
            }
            catch (Exception ex)
            {
                Append(report, "screenshot fail: " + ex.Message);
            }

            // CaptureScreenshot is async to end of this/next frame
            yield return new WaitForSeconds(0.9f);
            yield return new WaitForEndOfFrame();
            for (var t = 0; t < 90 && !File.Exists(shot); t++)
                yield return null;

            if (File.Exists(shot))
            {
                Append(report, "screenshot ok bytes=" + new FileInfo(shot).Length);
                if (modes[m] == 0)
                {
                    Append(report, AnalyzeOrientation(shot));
                    Append(report, AnalyzeBodyCoverage(shot));
                }
            }
            else
                Append(report, "screenshot MISSING " + shot);
        }

        for (var i = 0; i < canvases.Length; i++)
        {
            if (canvases[i] != null)
                canvases[i].enabled = canvasPrev[i];
        }

        Append(report, "done " + DateTime.Now);
        Append(report,
            "INTERPRET v84-depth-stencil-eye-bridge:\n" +
            "- Path A STILL ON: CharacterOutline body + native FORWARD_OUTLINE\n" +
            "- v70 lift + v71 outline + v72: all-slot ScaleZ/OutlineAdjust/Eye; PL pin; face_sd shade; SS keyword if map\n" +
            "- v73-v75: face/eye inventory + yaw0/180 captures with Hair root active/inactive\n" +
            "- v76: direct CameraTarget depth clear rejected (color discard / black frame)\n" +
            "- v77: isolated depth attachment rejected (CameraTarget color unavailable)\n" +
            "- v78: full semantic ordering rejected (late helper mesh covered frame)\n" +
            "- v79: move Hair root first only; preserve all other hierarchy ordering; front yaw=0\n" +
            "- v80: classify Hair by Anim2D3D/Hair shader first; hierarchy is fallback\n" +
            "- v81: backHair before face, frontHair after face; alpha face details keep clip/blend\n" +
            "- v83: private color+24-bit depth/stencil composite; MaskTexture ColorMask0 Ref16/32 writer\n" +
            "- v84: force-draw collector includes Prism/EyeBall; direct sclera+iris+highlight bridge\n" +
            "- rim/spec keywords only when mat slots already hold maps (no invent)\n" +
            "- material CB packs: auto_cb empty — not inventable; capture SB only for PL/Dither/AngelRing\n" +
            "- cover: character center; mode3 = force-draw sole source\n");

        RecoveredPrismRendererFeature.OutlineDiagMode = 0;
        yield return new WaitForSeconds(0.5f);
        Quit(0);
    }

    static IEnumerator RunRuntimeFbxSelfTest(
        CharacterDatabase db,
        string charId,
        CharacterLoader loader,
        string report)
    {
        var animations = db.GetAnimations(charId);
        CharacterDatabase.BundleEntry selectedEntry = null;
        string selectedClip = null;

        foreach (var entry in animations)
        {
            if (entry?.assets == null) continue;
            var clipAsset = entry.assets.FirstOrDefault(asset =>
                asset != null &&
                string.Equals(asset.type, "AnimationClip", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(asset.name) &&
                asset.name.IndexOf("eye", StringComparison.OrdinalIgnoreCase) < 0 &&
                asset.name.IndexOf("lip", StringComparison.OrdinalIgnoreCase) < 0 &&
                asset.name.IndexOf("face", StringComparison.OrdinalIgnoreCase) < 0 &&
                asset.name.IndexOf("camera", StringComparison.OrdinalIgnoreCase) < 0);
            if (clipAsset == null) continue;
            selectedEntry = entry;
            selectedClip = clipAsset.name;
            break;
        }

        if (selectedEntry == null || string.IsNullOrEmpty(selectedClip) ||
            AnimationPlayer.Instance == null)
        {
            Append(report, "runtimeFbx: FAIL no animation candidate/player");
            Quit(4);
            yield break;
        }

        Append(report, "runtimeFbx: play bundle=" + selectedEntry.BundleName +
                       " clip=" + selectedClip);
        AnimationPlayer.Instance.PlayAsync(selectedEntry.BundleName, selectedClip);
        var deadline = Time.realtimeSinceStartup + 90f;
        while (AnimationPlayer.Instance.CurrentClip == null &&
               Time.realtimeSinceStartup < deadline)
            yield return null;

        if (AnimationPlayer.Instance.CurrentClip == null)
        {
            Append(report, "runtimeFbx: FAIL animation load timeout");
            Quit(5);
            yield break;
        }

        yield return new WaitForSeconds(1.0f);
        Append(report, "runtimeFbx: activeClip=" +
                       AnimationPlayer.Instance.CurrentClip.name +
                       " length=" + AnimationPlayer.Instance.CurrentClip.length.ToString("0.###"));

        // Player builds intentionally reject the old synchronous exporter;
        // drive the same yielding path as ViewerUI so FBX self-tests actually
        // exercise runtime baking instead of reporting a false failure.
        var exportRoutine = FbxExporter.ExportCurrentModelRoutine(loader.CurrentModel, exportAnimation: true);
        while (exportRoutine != null && exportRoutine.MoveNext())
            yield return exportRoutine.Current;
        var output = FbxExporter.LastOutputPath;
        var ok = !string.IsNullOrEmpty(output) &&
                 output.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) &&
                 File.Exists(output) &&
                 new FileInfo(output).Length > 1024;
        Append(report, "runtimeFbx: " + (ok ? "OK" : "FAIL") +
                       " status=" + FbxExporter.LastStatus +
                       " output=" + output +
                       " bytes=" + (File.Exists(output) ? new FileInfo(output).Length : 0));
        Quit(ok ? 0 : 6);
    }

    static IEnumerator ValidateOriginalFacialAnimation(CharacterLoader loader, string report)
    {
        var head = loader != null ? loader.CurrentHead : null;
        var controller = loader != null ? loader.CurrentFacialController : null;
        var animator = loader != null ? loader.CurrentFaceAnimator : null;
        var dynamicFace = head == null
            ? null
            : head.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(smr =>
                smr != null && smr.sharedMesh != null &&
                ((smr.gameObject.name + " " + smr.sharedMesh.name)
                    .IndexOf("face_close", StringComparison.OrdinalIgnoreCase) >= 0));

        Append(report,
            "facialSetup: " +
            (controller != null && controller.IsReady ? "OK" : "FAIL") +
            " controller=" + (controller != null ? controller.ControllerName : "null") +
            " params=" + (controller != null ? controller.AvailableStandardParameterCount : 0) +
            "/" + PrismFacialController.StandardParameters.Length +
            " layers=" + (animator != null ? animator.layerCount : 0) +
            " dynamicFace=" + (dynamicFace != null ? dynamicFace.name : "null") +
            " active=" + (dynamicFace != null && dynamicFace.enabled && dynamicFace.gameObject.activeInHierarchy) +
            " bones=" + (dynamicFace != null && dynamicFace.bones != null ? dynamicFace.bones.Length : 0) +
            " blendShapes=" + (dynamicFace != null && dynamicFace.sharedMesh != null ? dynamicFace.sharedMesh.blendShapeCount : 0) +
            " clips=" + (animator != null && animator.runtimeAnimatorController != null
                ? animator.runtimeAnimatorController.animationClips.Length : 0));

        if (controller == null || !controller.IsReady || animator == null || dynamicFace == null)
            yield break;

        var mouth = head.GetComponentsInChildren<Transform>(true).FirstOrDefault(t =>
            t != null && t.name.Equals("MOUTH", StringComparison.OrdinalIgnoreCase));
        var brow = head.GetComponentsInChildren<Transform>(true).FirstOrDefault(t =>
            t != null && t.name.Equals("EYE_BROW_L", StringComparison.OrdinalIgnoreCase));
        var mouthPos = mouth != null ? mouth.localPosition : Vector3.zero;
        var mouthRot = mouth != null ? mouth.localRotation : Quaternion.identity;
        var browPos = brow != null ? brow.localPosition : Vector3.zero;
        var browRot = brow != null ? brow.localRotation : Quaternion.identity;
        var shapeRenderers = head.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(smr => smr != null && smr.sharedMesh != null && smr.sharedMesh.blendShapeCount > 0)
            .ToArray();
        var shapeWeights = shapeRenderers
            .Select(smr => Enumerable.Range(0, smr.sharedMesh.blendShapeCount)
                .Select(smr.GetBlendShapeWeight).ToArray())
            .ToArray();

        controller.ResetExpression();
        controller.SetParameter("Mouth_O", 1f);
        controller.SetParameter("EyeBrowUp", 1f);
        controller.SetParameter("EyeLClose", 1f);
        animator.Update(1f / 30f);
        yield return null;
        yield return null;

        var mouthDelta = mouth == null ? 0f :
            Vector3.Distance(mouthPos, mouth.localPosition) +
            Quaternion.Angle(mouthRot, mouth.localRotation) / 180f;
        var browDelta = brow == null ? 0f :
            Vector3.Distance(browPos, brow.localPosition) +
            Quaternion.Angle(browRot, brow.localRotation) / 180f;
        var shapeDelta = 0f;
        var changedShapes = 0;
        for (var rendererIndex = 0; rendererIndex < shapeRenderers.Length; rendererIndex++)
        {
            var smr = shapeRenderers[rendererIndex];
            for (var shapeIndex = 0; shapeIndex < shapeWeights[rendererIndex].Length; shapeIndex++)
            {
                var delta = Mathf.Abs(
                    smr.GetBlendShapeWeight(shapeIndex) -
                    shapeWeights[rendererIndex][shapeIndex]);
                shapeDelta += delta;
                if (delta > 0.01f)
                    changedShapes++;
            }
        }
        Append(report,
            "facialMotion: " + (shapeDelta > 0.01f || mouthDelta > 0.00001f || browDelta > 0.00001f ? "OK" : "FAIL") +
            " shapeDelta=" + shapeDelta.ToString("F3") +
            " changedShapes=" + changedShapes +
            " mouthDelta=" + mouthDelta.ToString("F6") +
            " browDelta=" + browDelta.ToString("F6") +
            " Mouth_O=" + animator.GetFloat("Mouth_O").ToString("F2") +
            " EyeLClose=" + animator.GetFloat("EyeLClose").ToString("F2"));
        controller.ResetExpression();
        animator.Update(1f / 30f);
    }

    static List<CharacterDatabase.BundleEntry> PrefabEntries(List<CharacterDatabase.BundleEntry> src)
    {
        if (src == null)
            return new List<CharacterDatabase.BundleEntry>();
        return src.Where(e =>
                e != null &&
                e.containers != null &&
                e.containers.Any(c =>
                    !string.IsNullOrEmpty(c) &&
                    c.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    static string DescribeFacialWeights(GameObject head, Animator animator)
    {
        var samples = new List<string>();
        if (head != null)
        {
            foreach (var smr in head.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null || smr.sharedMesh == null || smr.sharedMesh.blendShapeCount == 0)
                    continue;
                var active = new List<string>();
                for (var i = 0; i < smr.sharedMesh.blendShapeCount; i++)
                {
                    var weight = smr.GetBlendShapeWeight(i);
                    if (Mathf.Abs(weight) > 0.01f)
                        active.Add(smr.sharedMesh.GetBlendShapeName(i) + "=" + weight.ToString("0.0"));
                }
                if (active.Count > 0)
                    samples.Add(smr.name + "[" + string.Join(",", active) + "]");
            }
        }
        return "facialWeights: EyeLClose=" +
               (animator != null ? animator.GetFloat("EyeLClose").ToString("0.00") : "null") +
               " EyeRClose=" +
               (animator != null ? animator.GetFloat("EyeRClose").ToString("0.00") : "null") +
               " active=[" + string.Join("; ", samples) + "]";
    }

    static IEnumerator CaptureScreenshot(string outDir, string report, string fileName)
    {
        var path = Path.Combine(outDir, fileName);
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { /* ignore stale cleanup */ }

        yield return new WaitForSeconds(0.7f);
        yield return new WaitForEndOfFrame();
        try
        {
            ScreenCapture.CaptureScreenshot(path);
            Append(report, "face screenshot queued " + path);
        }
        catch (Exception ex)
        {
            Append(report, "face screenshot fail " + fileName + ": " + ex.Message);
        }

        yield return new WaitForSeconds(0.9f);
        yield return new WaitForEndOfFrame();
        for (var t = 0; t < 90 && !File.Exists(path); t++)
            yield return null;
        Append(report, File.Exists(path)
            ? "face screenshot ok " + fileName + " bytes=" + new FileInfo(path).Length
            : "FAIL: face screenshot MISSING " + fileName);
    }

    static string DescribeFaceRendererState(GameObject model)
    {
        if (model == null)
            return "faceState: FAIL model=null";

        var activeFace = 0;
        var texturedFace = 0;
        var activeEyes = 0;
        var completeEyes = 0;
        var activeDetails = 0;
        var samples = new List<string>();

        foreach (var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (renderer == null || renderer.sharedMesh == null)
                continue;

            var name = (renderer.gameObject.name ?? string.Empty).ToLowerInvariant();
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy)
                continue;

            if (name == "face" || name == "face_close")
            {
                activeFace++;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (material == null)
                        continue;
                    if (material.mainTexture != null || HasTexture(material, "_MainTex", "_BaseMap"))
                        texturedFace++;
                    samples.Add("face:" + material.shader.name + "/" +
                                (material.mainTexture != null ? material.mainTexture.name : "no-main"));
                }
            }
            else if (name.Contains("eyesclera"))
            {
                activeEyes++;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (material == null)
                        continue;
                    if (HasTexture(material, "_BaseTex") && HasTexture(material, "_IrisTex"))
                        completeEyes++;
                    samples.Add(name + ":" + material.shader.name);
                }
            }
            else if (IsFaceDetailName(name))
            {
                activeDetails++;
            }
        }

        var ok = activeFace > 0 && texturedFace > 0 && activeEyes >= 2 && completeEyes >= 2;
        return "faceState: " + (ok ? "OK" : "INCOMPLETE") +
               " face=" + activeFace +
               " texturedFace=" + texturedFace +
               " eyes=" + activeEyes +
               " completeEyes=" + completeEyes +
               " activeDetails=" + activeDetails +
               " sample=[" + string.Join(", ", samples.Take(6)) + "]";
    }

    static string DescribeEyeUvAndMaskState(GameObject model)
    {
        if (model == null)
            return "faceDiag: model=null";

        var lines = new List<string> { "faceDiag:" };
        foreach (var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (renderer == null || renderer.sharedMesh == null)
                continue;
            var name = (renderer.gameObject.name ?? string.Empty).ToLowerInvariant();
            var isEye = name.Contains("eyesclera");
            var isMask = name.Contains("mouth_hole") || name.Contains("eye_hole") ||
                         name == "mouth_inner";
            if (!isEye && !isMask)
                continue;

            var mesh = renderer.sharedMesh;
            var parts = new List<string>
            {
                renderer.gameObject.name,
                "active=" + renderer.gameObject.activeInHierarchy,
                "enabled=" + renderer.enabled,
                "verts=" + mesh.vertexCount
            };
            if (isEye)
            {
                for (var channel = 0; channel < 4; channel++)
                    parts.Add(DescribeUvRange(mesh, channel));
                var colors = mesh.colors;
                if (colors != null && colors.Length > 0)
                {
                    var minColor = new Color(float.PositiveInfinity, float.PositiveInfinity,
                        float.PositiveInfinity, float.PositiveInfinity);
                    var maxColor = new Color(float.NegativeInfinity, float.NegativeInfinity,
                        float.NegativeInfinity, float.NegativeInfinity);
                    foreach (var color in colors)
                    {
                        minColor.r = Mathf.Min(minColor.r, color.r);
                        minColor.g = Mathf.Min(minColor.g, color.g);
                        minColor.b = Mathf.Min(minColor.b, color.b);
                        minColor.a = Mathf.Min(minColor.a, color.a);
                        maxColor.r = Mathf.Max(maxColor.r, color.r);
                        maxColor.g = Mathf.Max(maxColor.g, color.g);
                        maxColor.b = Mathf.Max(maxColor.b, color.b);
                        maxColor.a = Mathf.Max(maxColor.a, color.a);
                    }
                    parts.Add("color=" + minColor + ".." + maxColor);
                }
                else
                    parts.Add("color=none");
            }

            foreach (var material in renderer.sharedMaterials)
            {
                if (material == null)
                    continue;
                var mat = "mat=" + material.name +
                          " shader=" + (material.shader != null ? material.shader.name : "null");
                foreach (var property in new[]
                         {
                             "_StencilRef", "_StencilReadMask", "_StencilWriteMask",
                             "_StencilComp", "_StencilPass", "_StencilFail", "_StencilZFail",
                             "_ZTest", "_ZWrite", "_IrisUV", "_Flip"
                         })
                {
                    if (!material.HasProperty(property))
                        continue;
                    mat += property == "_IrisUV"
                        ? " " + property + "=" + material.GetVector(property)
                        : " " + property + "=" + material.GetFloat(property).ToString("0.###");
                }

                foreach (var property in new[] { "_BaseTex", "_IrisTex", "_HighLightTex", "_MaskTex", "_MainTex" })
                {
                    if (!material.HasProperty(property))
                        continue;
                    var texture = material.GetTexture(property);
                    mat += " " + property + "=" + (texture != null
                        ? texture.name + "(" + texture.width + "x" + texture.height + ")"
                        : "null");
                }
                parts.Add(mat);
            }
            lines.Add("  " + string.Join(" | ", parts));
        }
        return string.Join("\n", lines);
    }

    static string DescribeUvRange(Mesh mesh, int channel)
    {
        var uv = new List<Vector4>();
        mesh.GetUVs(channel, uv);
        if (uv.Count == 0)
            return "uv" + channel + "=none";

        var min = new Vector4(float.PositiveInfinity, float.PositiveInfinity,
            float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector4(float.NegativeInfinity, float.NegativeInfinity,
            float.NegativeInfinity, float.NegativeInfinity);
        foreach (var value in uv)
        {
            min = Vector4.Min(min, value);
            max = Vector4.Max(max, value);
        }
        return "uv" + channel + "=" + min + ".." + max;
    }

    static bool TryGetFaceBounds(GameObject model, out Bounds bounds, out string summary)
    {
        bounds = default;
        summary = "faceBounds: unavailable";
        if (model == null)
            return false;

        var count = 0;
        var verts = 0;
        foreach (var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (renderer == null || renderer.sharedMesh == null ||
                !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                continue;

            var name = (renderer.gameObject.name ?? string.Empty).ToLowerInvariant();
            if (name != "face" && !name.Contains("eyesclera") && !IsFaceDetailName(name))
                continue;

            if (count == 0)
                bounds = renderer.bounds;
            else
                bounds.Encapsulate(renderer.bounds);
            count++;
            verts += renderer.sharedMesh.vertexCount;
        }

        if (count == 0 || bounds.size == Vector3.zero)
            return false;

        summary = "faceBounds: OK renderers=" + count +
                  " verts=" + verts +
                  " center=" + bounds.center +
                  " size=" + bounds.size;
        return true;
    }

    static bool IsFaceDetailName(string name)
    {
        return name.Contains("eyebrow") ||
               name.Contains("eyelash") ||
               name.Contains("faceline") ||
               name.Contains("mouth") ||
               name.Contains("cheek") ||
               name.Contains("teeth") ||
               name.Contains("tongue");
    }

    static List<GameObject> DisableActiveRenderers(GameObject model, Func<string, bool> predicate)
    {
        var disabled = new List<GameObject>();
        if (model == null || predicate == null)
            return disabled;
        foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || renderer.gameObject == null ||
                !renderer.gameObject.activeInHierarchy)
                continue;
            var name = (renderer.gameObject.name ?? string.Empty).ToLowerInvariant();
            if (!predicate(name))
                continue;
            disabled.Add(renderer.gameObject);
            renderer.gameObject.SetActive(false);
        }
        return disabled;
    }

    static void RestoreRenderers(List<GameObject> renderers)
    {
        if (renderers == null)
            return;
        foreach (var go in renderers)
            if (go != null)
                go.SetActive(true);
    }

    sealed class RendererActivationState
    {
        public Renderer Renderer;
        public bool ActiveSelf;
        public bool Enabled;
    }

    static List<RendererActivationState> EnableRenderers(GameObject model, Func<string, bool> predicate)
    {
        var states = new List<RendererActivationState>();
        if (model == null || predicate == null)
            return states;
        foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || renderer.gameObject == null)
                continue;
            var name = (renderer.gameObject.name ?? string.Empty).ToLowerInvariant();
            if (!predicate(name))
                continue;
            states.Add(new RendererActivationState
            {
                Renderer = renderer,
                ActiveSelf = renderer.gameObject.activeSelf,
                Enabled = renderer.enabled
            });
            renderer.gameObject.SetActive(true);
            renderer.enabled = true;
        }
        return states;
    }

    static List<RendererActivationState> DisableRenderersOutsideRoot(GameObject model, GameObject keepRoot)
    {
        var states = new List<RendererActivationState>();
        if (model == null || keepRoot == null)
            return states;
        foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || renderer.gameObject == null ||
                !renderer.gameObject.activeInHierarchy)
                continue;
            var t = renderer.transform;
            if (t == keepRoot.transform || t.IsChildOf(keepRoot.transform))
                continue;
            states.Add(new RendererActivationState
            {
                Renderer = renderer,
                ActiveSelf = renderer.gameObject.activeSelf,
                Enabled = renderer.enabled
            });
            renderer.gameObject.SetActive(false);
        }
        return states;
    }

    static void SetEyeDebugMode(GameObject model, float mode)
    {
        if (model == null)
            return;
        foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null ||
                (renderer.gameObject.name ?? string.Empty).IndexOf(
                    "eyesclera", StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            foreach (var material in renderer.sharedMaterials)
                if (material != null && material.HasProperty("_EyeDebugMode"))
                    material.SetFloat("_EyeDebugMode", mode);
        }
        RecoveredPrismRendererFeature.InvalidateDrawList();
    }

    static void RestoreRendererStates(List<RendererActivationState> states)
    {
        if (states == null)
            return;
        foreach (var state in states)
        {
            if (state == null || state.Renderer == null)
                continue;
            state.Renderer.enabled = state.Enabled;
            state.Renderer.gameObject.SetActive(state.ActiveSelf);
        }
    }

    static bool HasTexture(Material material, params string[] properties)
    {
        if (material == null || properties == null)
            return false;
        foreach (var property in properties)
        {
            if (material.HasProperty(property) && material.GetTexture(property) != null)
                return true;
        }
        return false;
    }

    /// <summary>
    /// v51: dark thin rim + ToonLite MainTex body. Fail solid magenta blob or fully dead dark fill.
    /// </summary>
    static string AnalyzeBodyCoverage(string pngPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(pngPath);
            if (bytes.Length < 64 || bytes[0] != 0x89)
                return "cover: skip (not png)";

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(bytes, false))
            {
                UnityEngine.Object.Destroy(tex);
                return "cover: LoadImage fail";
            }

            var px = tex.GetPixels32();
            var tw = tex.width;
            var th = tex.height;
            UnityEngine.Object.Destroy(tex);

            var massN = 0;
            var magN = 0;
            var darkN = 0;
            var bodyBrightN = 0;
            // v63: UI pollutes mass — top bar (~y<0.16) and right rail (~x>0.68) use near-black fills.
            var yUi = Mathf.Max(8, th / 6);
            var xRail = (tw * 2) / 3;
            for (var y = 0; y < th; y += 2)
            {
                if (y < yUi)
                    continue;
                for (var x = 0; x < tw; x += 2)
                {
                    if (x > xRail)
                        continue;
                    var c = px[y * tw + x];
                    // OrbitCamera stage: v61=(~31,31,36) dark; legacy gray 112.
                    // Do not treat dark purple shell (15,5,20) as background.
                    var bgNew = Math.Abs(c.r - 31) + Math.Abs(c.g - 31) + Math.Abs(c.b - 36);
                    var bgOld = Math.Abs(c.r - 112) + Math.Abs(c.g - 112) + Math.Abs(c.b - 112);
                    if (bgNew <= 22 || bgOld <= 40)
                        continue;
                    // Known UI panel fills (not character)
                    if (c.r == 15 && c.g == 17 && c.b == 20)
                        continue;
                    if (c.r == 20 && c.g == 22 && c.b == 27)
                        continue;
                    massN++;
                    // Fat diagnostic magenta only (v49). Thin dark rim is expected.
                    var magRim = c.r > 180 && c.b > 180 && c.g < 90;
                    if (magRim)
                    {
                        magN++;
                        continue;
                    }
                    if (c.r < 45 && c.g < 45 && c.b < 55)
                        darkN++;
                    else if (Math.Max(c.r, Math.Max(c.g, c.b)) > 70)
                        bodyBrightN++;
                }
            }

            if (massN < 80)
                return "cover: insufficient mass=" + massN;

            var magRatio = magN / (float)massN;
            var darkRatio = darkN / (float)massN;
            var brightRatio = bodyBrightN / (float)massN;
            // Magenta fat blob = fail. Near-total dark with no bright albedo = fail.
            var solidShell = magRatio > 0.12f;
            var deadBody = darkRatio > 0.85f && brightRatio < 0.08f;
            var ok = !solidShell && !deadBody && brightRatio >= 0.10f;
            var tag = ok ? "OK" : (solidShell ? "SOLID_SHELL_BLOB" : "DEAD_BODY_DARK");
            return "cover: " + tag +
                   " magRatio=" + magRatio.ToString("F2") +
                   " darkRatio=" + darkRatio.ToString("F2") +
                   " brightRatio=" + brightRatio.ToString("F2") +
                   " magN=" + magN +
                   " darkN=" + darkN +
                   " brightN=" + bodyBrightN +
                   " massN=" + massN;
        }
        catch (Exception ex)
        {
            return "cover: err " + ex.Message;
        }
    }

    /// <summary>
    /// Magenta shell concentrates near hair → should sit in upper half of non-gray bbox when upright.
    /// </summary>
    static string AnalyzeOrientation(string pngPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(pngPath);
            if (bytes.Length < 64 || bytes[0] != 0x89)
                return "orient: skip (not png)";

            // Minimal PNG IHDR: width@16, height@20 big-endian.
            var w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            var h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            if (w <= 0 || h <= 0 || w > 8192 || h > 8192)
                return "orient: bad size " + w + "x" + h;

            // Decode via Texture2D (player has full PNG loader).
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(bytes, false))
            {
                UnityEngine.Object.Destroy(tex);
                return "orient: LoadImage fail";
            }

            var px = tex.GetPixels32();
            var tw = tex.width;
            var th = tex.height;
            UnityEngine.Object.Destroy(tex);

            var minY = th;
            var maxY = 0;
            long massSumY = 0;
            var massN = 0;
            long rimSumY = 0;
            var rimN = 0;
            for (var y = 0; y < th; y += 2)
            {
                for (var x = 0; x < tw; x += 2)
                {
                    var c = px[y * tw + x];
                    // OrbitCamera stage: v61 dark (~31,31,36) or legacy gray 112.
                    var bgNew = Math.Abs(c.r - 31) + Math.Abs(c.g - 31) + Math.Abs(c.b - 36);
                    var bgOld = Math.Abs(c.r - 112) + Math.Abs(c.g - 112) + Math.Abs(c.b - 112);
                    if (bgNew <= 22 || bgOld <= 40)
                        continue;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    massSumY += y;
                    massN++;
                    // Dark shell rim (near-black purple) OR legacy magenta diagnostic.
                    var darkRim = c.r < 50 && c.g < 40 && c.b < 55 && (bgOld > 80 || bgNew > 20);
                    var magRim = c.r > 180 && c.b > 180 && c.g < 90;
                    if (darkRim || magRim)
                    {
                        rimSumY += y;
                        rimN++;
                    }
                }
            }

            if (massN < 80 || maxY <= minY)
                return "orient: insufficient mass=" + massN + " bboxY=" + minY + "-" + maxY;

            var mid = (minY + maxY) * 0.5f;
            // Prefer full non-bg mass (works with dark rim). Magenta rim was hair-biased.
            var massMean = massSumY / (float)massN;
            // Unity GetPixels32: y=0 is bottom. Screen top = high y → upright when massMean > mid.
            var upright = massMean > mid;
            return "orient: " + (upright ? "UPRIGHT" : "UPSIDE_DOWN") +
                   " massMeanY=" + massMean.ToString("F0") +
                   " midY=" + mid.ToString("F0") +
                   " bboxY=" + minY + "-" + maxY +
                   " massN=" + massN +
                   " rimN=" + rimN +
                   " (texY0=bottom)";
        }
        catch (Exception ex)
        {
            return "orient: err " + ex.Message;
        }
    }

    static string ContainerSummary(CharacterDatabase.BundleEntry e)
    {
        if (e?.containers == null || e.containers.Count == 0)
            return "(none)";
        return string.Join("|", e.containers.Take(3));
    }

    static string DescribeAccessorySkinBinding(
        SkinnedMeshRenderer renderer,
        Transform accessoryRoot)
    {
        if (renderer == null || renderer.sharedMesh == null)
            return "accessorySkin: <missing>";

        var bones = renderer.bones ?? Array.Empty<Transform>();
        var weights = renderer.sharedMesh.boneWeights;
        var used = new Dictionary<int, float>();
        foreach (var weight in weights)
        {
            AccumulateBoneWeight(used, weight.boneIndex0, weight.weight0);
            AccumulateBoneWeight(used, weight.boneIndex1, weight.weight1);
            AccumulateBoneWeight(used, weight.boneIndex2, weight.weight2);
            AccumulateBoneWeight(used, weight.boneIndex3, weight.weight3);
        }

        var bindingSummary = used
            .OrderByDescending(pair => pair.Value)
            .Take(24)
            .Select(pair =>
            {
                var bone = pair.Key >= 0 && pair.Key < bones.Length ? bones[pair.Key] : null;
                var owner = bone == null
                    ? "NULL"
                    : accessoryRoot != null &&
                      (bone == accessoryRoot || bone.IsChildOf(accessoryRoot))
                        ? "ACCE"
                        : GetTransformPath(bone).IndexOf("/Hair_", StringComparison.OrdinalIgnoreCase) >= 0
                            ? "HAIR"
                            : "MODEL";
                return (bone != null ? bone.name : "#" + pair.Key) +
                       "@" + owner + ":" + pair.Value.ToString("0.##");
            });

        return "accessorySkin: go=" + renderer.name +
               " mesh=" + renderer.sharedMesh.name +
               " root=" + (renderer.rootBone != null
                   ? renderer.rootBone.name + "@" +
                     (accessoryRoot != null &&
                      (renderer.rootBone == accessoryRoot ||
                       renderer.rootBone.IsChildOf(accessoryRoot))
                         ? "ACCE"
                         : "MODEL")
                   : "NULL") +
               " used=[" + string.Join(", ", bindingSummary) + "]";
    }

    static void AccumulateBoneWeight(
        Dictionary<int, float> totals,
        int boneIndex,
        float weight)
    {
        if (weight <= 0.0001f)
            return;
        totals.TryGetValue(boneIndex, out var current);
        totals[boneIndex] = current + weight;
    }

    static string GetTransformPath(Transform transform)
    {
        if (transform == null)
            return "";
        var names = new Stack<string>();
        for (var current = transform; current != null; current = current.parent)
            names.Push(current.name);
        return string.Join("/", names);
    }

    static Transform FindAncestorNamed(Transform transform, string exactName)
    {
        for (var current = transform; current != null; current = current.parent)
            if (current.name == exactName)
                return current;
        return null;
    }

    static void Append(string path, string line)
    {
        Debug.Log("[PrismSelfTest] " + line);
        try { File.AppendAllText(path, line + "\n"); } catch { /* ignore */ }
    }

    static void Quit(int code)
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit(code);
#endif
    }
}
