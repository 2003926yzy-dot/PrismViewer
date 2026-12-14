using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Explicit opt-in Player diagnostic: samples bones at rest; no export or UI changes.
public sealed class PrismPhysicsMotionProbe : MonoBehaviour
{
    readonly List<(float ms, float elapsed)> loadFrameHitches = new List<(float, float)>();
    bool measuringLoadFrames;
    float loadFrameProbeStart;
    float loadFrameProbePrevious;
    float loadFrameProbeMaxMs;
    int loadFrameProbeCount;
    int loadFrameProbeOver33;
    int loadFrameProbeOver100;
    RenderTexture renderProbeTarget;

    void OnEnable() => MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate += RenderProbe;
    void OnDisable() => MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate -= RenderProbe;

    void RenderProbe()
    {
        if (renderProbeTarget == null || Camera.main == null)
            return;
        RenderPipeline.SubmitRenderRequest(Camera.main, new UniversalRenderPipeline.SingleCameraRequest
        {
            destination = renderProbeTarget
        });
    }

    void OnDestroy()
    {
        if (renderProbeTarget == null) return;
        renderProbeTarget.Release();
        Destroy(renderProbeTarget);
    }

    void Update()
    {
        if (!measuringLoadFrames)
            return;

        var now = Time.realtimeSinceStartup;
        var ms = Mathf.Max(0f, now - loadFrameProbePrevious) * 1000f;
        loadFrameProbePrevious = now;
        loadFrameProbeCount++;
        loadFrameProbeMaxMs = Mathf.Max(loadFrameProbeMaxMs, ms);
        if (ms >= 33f)
        {
            loadFrameProbeOver33++;
            loadFrameHitches.Add((ms, now - loadFrameProbeStart));
        }
        if (ms >= 100f)
            loadFrameProbeOver100++;
    }

    void BeginLoadFrameProbe()
    {
        loadFrameHitches.Clear();
        loadFrameProbeStart = Time.realtimeSinceStartup;
        loadFrameProbePrevious = loadFrameProbeStart;
        loadFrameProbeMaxMs = 0f;
        loadFrameProbeCount = 0;
        loadFrameProbeOver33 = 0;
        loadFrameProbeOver100 = 0;
        measuringLoadFrames = true;
        Debug.Log("[LoadFrameProbe] begin character-load sampling");
    }

    void EndLoadFrameProbe()
    {
        measuringLoadFrames = false;
        var duration = Mathf.Max(0.001f, Time.realtimeSinceStartup - loadFrameProbeStart);
        Debug.Log($"[LoadFrameProbe] COMPLETE seconds={duration:F2} frames={loadFrameProbeCount} maxFrame={loadFrameProbeMaxMs:F1}ms over33={loadFrameProbeOver33} over100={loadFrameProbeOver100}");
        foreach (var hitch in loadFrameHitches.OrderByDescending(x => x.ms).Take(12))
            Debug.Log($"[LoadFrameProbe] hitch elapsed={hitch.elapsed:F2}s frame={hitch.ms:F1}ms");
    }

    void MarkLoadPhase(string label)
    {
        if (measuringLoadFrames)
            Debug.Log($"[LoadFrameProbe] phase={label} elapsed={Time.realtimeSinceStartup - loadFrameProbeStart:F2}s");
    }

    sealed class Motion
    {
        public Transform bone;
        public Quaternion previous;
        public Vector3 previousPosition;
        public bool magica;
        public float totalAngle, maxAngle, totalDistance, maxDistance, lateAngle, lateDistance;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (!Environment.GetCommandLineArgs().Contains("-prismPhysicsMotionProbe")) return;
        Application.runInBackground = true;
        new GameObject("PrismPhysicsMotionProbe").AddComponent<PrismPhysicsMotionProbe>();
    }

    IEnumerator Start()
    {
        if (Environment.GetCommandLineArgs().Contains("-prismPhysicsDisableMagica"))
        {
            MagicaClothRuntimeActivator.EnableGameActivation = false;
            Debug.Log("[PhysicsMotionProbe] diagnostic override: Magica activation disabled");
        }
        var fpsArg = Environment.GetCommandLineArgs().FirstOrDefault(s => s.StartsWith("-prismPhysicsFps=", StringComparison.Ordinal));
        if (fpsArg != null && int.TryParse(fpsArg.Substring("-prismPhysicsFps=".Length), out var fps) && fps > 0)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = fps;
            Debug.Log("[PhysicsMotionProbe] targetFps=" + fps);
        }
        var deadline = Time.realtimeSinceStartup + 120f;
        while (CharacterDatabase.Instance == null || !CharacterDatabase.Instance.IsLoaded || CharacterLoader.Instance == null)
        {
            if (Time.realtimeSinceStartup > deadline) { Debug.LogError("[PhysicsMotionProbe] database timeout"); Application.Quit(1); yield break; }
            yield return null;
        }
        var db = CharacterDatabase.Instance;
        var loader = CharacterLoader.Instance;
        var arg = Environment.GetCommandLineArgs().FirstOrDefault(s => s.StartsWith("-prismPhysicsCharacter=", StringComparison.Ordinal));
        var id = arg == null ? "20" : arg.Substring("-prismPhysicsCharacter=".Length);
        var gameFixture=Environment.GetCommandLineArgs().Contains("-prismPhysicsGameFixture");
        if(gameFixture) id="18";
        // Match ViewerUI's visible default-part selection. The raw catalog's
        // first entries can be non-prefab bundles, making a probe silently test
        // a missing body/head while the real UI loads a completely different rig.
        Func<CharacterDatabase.BundleEntry, bool> hasPrefab = e => e != null &&
            e.containers != null && e.containers.Any(c => !string.IsNullOrEmpty(c) &&
                c.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase));
        var body = id == "20" ? db.GetDresses(id).FirstOrDefault(e => e.BundleName == "2NIFPVV4SMAZQ2DHA6T2VVYHWQ") : db.GetDresses(id).FirstOrDefault(hasPrefab);
        var head = id == "20" ? db.GetHeads(id).FirstOrDefault(e => e.BundleName == "O2JWFNARYNKO77PWJ7DCZIM7HQ") : db.GetHeads(id).FirstOrDefault(hasPrefab);
        var hair = id == "20" ? db.GetHairs(id).FirstOrDefault(e => e.BundleName == "3L254VPST26ASE5HYPTPM3HESA") : db.GetHairs(id).FirstOrDefault(hasPrefab);
        if(gameFixture)
        {
            body=db.AllEntries.Single(e=>e.BundleName=="SYANRNGELMQKZ6FC7LSN2DY6YY");
            head=db.AllEntries.Single(e=>e.BundleName=="6RSREOSPEZX7TUOQCQ3LDESBTU");
            hair=db.AllEntries.Single(e=>e.BundleName=="HTH3DDIQBVTMM7YUNPTCAQSNXY");
        }
        if (body == null || head == null || hair == null) { Debug.LogError("[PhysicsMotionProbe] missing parts id=" + id); Application.Quit(1); yield break; }
        MagicaClothRuntimeActivator.CurrentCharacterId = id;
        if (Environment.GetCommandLineArgs().Contains("-prismPhysicsRenderProbe"))
        {
            renderProbeTarget = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32);
            renderProbeTarget.Create();
            Debug.Log("[LoadFrameProbe] explicit URP rendering enabled 1600x900");
            // Normal UI has rendered before a user can select a character.
            // Warm the diagnostic camera too, so URP/skybox startup is not
            // mistaken for a character-loading hitch.
            for (var warmFrame = 0; warmFrame < 3; warmFrame++)
                yield return null;
        }
        BeginLoadFrameProbe();
        var uiLoad = Environment.GetCommandLineArgs().Contains("-prismPhysicsUiLoad")
            ? UnityEngine.Object.FindFirstObjectByType<ViewerUI>() : null;
        if (uiLoad != null)
        {
            MarkLoadPhase("ui-selection-start");
            uiLoad.QueueCharacterSelection(id);
            var uiDeadline = Time.realtimeSinceStartup + 120f;
            do
            {
                yield return null;
                if (Time.realtimeSinceStartup > uiDeadline)
                {
                    Debug.LogError("[PhysicsMotionProbe] UI load timeout");
                    Application.Quit(1);
                    yield break;
                }
            } while (uiLoad.IsCharacterLoadPending);
            MarkLoadPhase("ui-parts-complete");
        }
        else
        {
        loader.SuspendSpringPhysicsRefresh();
        MarkLoadPhase("prefetch-body-start");
        yield return loader.PrefetchPartAsync(body);
        MarkLoadPhase("load-body-start");
        loader.LoadBody(body);
        MarkLoadPhase("load-body-end");
        yield return null;
        MarkLoadPhase("prefetch-head-start");
        yield return loader.PrefetchPartAsync(head);
        MarkLoadPhase("load-head-start");
        loader.LoadHead(head);
        MarkLoadPhase("load-head-end");
        yield return null;
        MarkLoadPhase("prefetch-hair-start");
        yield return loader.PrefetchPartAsync(hair);
        MarkLoadPhase("load-hair-start");
        loader.LoadHair(hair);
        MarkLoadPhase("load-hair-end");
        if(gameFixture)
        {
            var accessory=db.AllEntries.Single(e=>e.BundleName=="FWWGH23VTTARIMLAS2T6QADDDU");
            yield return loader.PrefetchPartAsync(accessory);
            loader.LoadAccessory(accessory.BundleName,accessory);
        }
        if (Environment.GetCommandLineArgs().Contains("-prismPhysicsSkipRebuild"))
            Debug.Log("[PhysicsMotionProbe] diagnostic override: spring physics rebuild skipped");
        else
        {
            loader.ResumeSpringPhysicsRefresh();
            var springPerf = loader.CurrentModel != null ? loader.CurrentModel.GetComponent<SimpleSpringBonePhysics>() : null;
            if (springPerf != null)
                springPerf.logSimulationPerformance = true;
        }
        }
        var loadCompletionDeadline = Time.realtimeSinceStartup + 60f;
        while (loader.IsSpringPhysicsRefreshPending ||
               (loader.CurrentModel != null && loader.CurrentModel.GetComponent<MagicaActivationRunner>() != null &&
                loader.CurrentModel.GetComponent<MagicaActivationRunner>().IsRunning) ||
               (uiLoad != null && uiLoad.IsIconLoadPending))
        {
            if (Time.realtimeSinceStartup > loadCompletionDeadline)
            {
                Debug.LogError("[PhysicsMotionProbe] character loading timed out while physics was rebuilding");
                break;
            }
            yield return null;
        }
        EndLoadFrameProbe();
        if (BundleManager.Instance != null)
            Debug.Log($"[GameResourceProbe] root={BundleManager.Instance.EffectiveBundleRoot}; resolved={BundleManager.Instance.ResolvedBundleCount}; wrapped={BundleManager.Instance.WrappedBundleCount}; aliased={BundleManager.Instance.AliasedBundleCount}; unavailable={BundleManager.Instance.MissingBundleCount}");
        var model = loader.CurrentModel;
        if (model == null) { Debug.LogError("[PhysicsMotionProbe] model missing"); Application.Quit(1); yield break; }
        var args = Environment.GetCommandLineArgs();
        string Arg(string prefix) => args.FirstOrDefault(s => s.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
        var selectedBody = Arg("-prismPhysicsBodyBundle=");
        var selectedHair = Arg("-prismPhysicsHairBundle=");
        if (selectedBody != null || selectedHair != null)
        {
            loader.SuspendSpringPhysicsRefresh();
            try
            {
                if (selectedBody != null)
                {
                    var part = db.GetDresses(id).Single(e => e.BundleName == selectedBody);
                    yield return loader.PrefetchPartAsync(part);
                    loader.LoadBody(part);
                }
                if (selectedHair != null)
                {
                    var part = db.GetHairs(id).Single(e => e.BundleName == selectedHair);
                    yield return loader.PrefetchPartAsync(part);
                    loader.LoadHair(part);
                }
            }
            finally { loader.ResumeSpringPhysicsRefresh(); }
        }
        deadline = Time.realtimeSinceStartup + 90f;
        while (true)
        {
            var runner = model.GetComponent<MagicaActivationRunner>();
            if (!loader.IsSpringPhysicsRefreshPending && (runner == null || !runner.IsRunning)) break;
            if (Time.realtimeSinceStartup > deadline) { Debug.LogError("[PhysicsMotionProbe] activation timeout"); Application.Quit(1); yield break; }
            yield return null;
        }
        var managed = MagicaClothRuntimeActivator.CollectManagedBones(model);
        var spring = model.GetComponent<SimpleSpringBonePhysics>();
        if (spring != null && Environment.GetCommandLineArgs().Contains("-prismPhysicsLegacyPreview"))
            spring.useFixedPreviewStep = false;
        Debug.Log("[PhysicsMotionProbe] fixedPreview=" + (spring != null && spring.useFixedPreviewStep));
        var cloths = model.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true).Where(c => c != null && c.IsValid()).ToArray();
        var teamTimeStart = cloths.ToDictionary(c => c, c => MagicaCloth2.MagicaManager.Team.GetTeamDataRef(c.Process.TeamId).time);
        foreach (var cloth in cloths)
        {
            var culling = cloth.SerializeData.cullingSettings;
            var team = MagicaCloth2.MagicaManager.Team.GetTeamDataRef(cloth.Process.TeamId);
            Debug.Log($"[PhysicsMotionProbe] cloth={cloth.name} active={cloth.Process.IsEnable} running={cloth.Process.IsRunning()} cull={culling?.cameraCullingMode} invisible={cloth.Process.IsCameraCullingInvisible()} distanceInvisible={cloth.Process.IsDistanceCullingInvisible()} skip={cloth.Process.IsSkipWriting()} gravity={cloth.SerializeData.gravity} falloff={cloth.SerializeData.gravityFalloff} gravityRatio={team.gravityRatio:F3} updateMode={team.updateMode} time={team.time:F3} nowTimeScale={team.nowTimeScale:F3} particles={team.particleChunk.dataLength}");
            var bound = cloth.GetSerializeData2()?.preBuildData?.uniquePreBuildData?.proxyMesh?.transformData?.transformArray;
            if (bound != null)
                Debug.Log($"[PhysicsMotionProbe] proxy={cloth.name} count={bound.Length} null={bound.Count(t => t == null)} managed={bound.Count(t => t != null && managed.Contains(t))} names={string.Join(",", bound.Take(16).Select(t => t != null ? t.name : "<null>"))}");
            if (cloth.name == "HAIR_Side_Tail" && bound != null)
                foreach (var t in bound.Where(t => t != null))
                    Debug.Log($"[PhysicsMotionProbe] proxy-node={t.name} parent={(t.parent != null ? t.parent.name : "<null>")} children={string.Join(",", Enumerable.Range(0, t.childCount).Select(i => t.GetChild(i).name))}");
            if (Environment.GetCommandLineArgs().Contains("-prismPhysicsNoCull") && culling != null)
                culling.cameraCullingMode = MagicaCloth2.CullingSettings.CameraCullingMode.Off;
        }
        var motions = model.GetComponentsInChildren<Transform>(true)
            .Where(t => t != null && (t.name.IndexOf("hair", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      t.name.IndexOf("skirt", StringComparison.OrdinalIgnoreCase) >= 0))
            .Select(t => new Motion { bone = t, previous = t.localRotation, previousPosition = t.position,
                                      magica = managed.Contains(t) }).ToList();
        Debug.Log("[PhysicsMotionProbe] start id=" + id + " tracked=" + motions.Count + " managed=" + managed.Count);
        var start = Time.realtimeSinceStartup;
        var last = start;
        var count = 0;
        var playbackStarted = false;
        var animation = AnimationPlayer.Instance;
        var probeClip = Arg("-prismPhysicsClip=");
        var clipBundle = Arg("-prismPhysicsClipBundle=");
        var nudge = Environment.GetCommandLineArgs().Contains("-prismPhysicsNudge");
        var bodyNudge = Environment.GetCommandLineArgs().Contains("-prismPhysicsBodyNudge");
        var modelOriginal = model.transform.position;
        var headBone = model.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Head" && t.GetComponentsInChildren<Transform>(true).Any(x => x.name == "HAIR"));
        var headOriginal = headBone != null ? headBone.localRotation : Quaternion.identity;
        Debug.Log($"[PhysicsMotionProbe] nudge={nudge} head={(headBone != null ? headBone.name : "MISSING")} timeScale={Time.timeScale} magicaScale={MagicaCloth2.MagicaManager.GetGlobalTimeScale()}");
        // Magica restores rest transforms in EarlyUpdate and writes simulation
        // later in the frame. Sampling a coroutine in Update observes the rest
        // transforms instead of the resulting motion. The post-simulation event
        // runs after the write jobs have completed, even for a hidden Player.
        Action sample = () =>
        {
            var now = Time.realtimeSinceStartup;
            if (now - last < .1f) return;
            var delta = Mathf.Max(now - last, .0001f);
            last = now;
            foreach (var m in motions)
            {
                if (m.bone == null) continue;
                var angle = Quaternion.Angle(m.previous, m.bone.localRotation);
                var distance = Vector3.Distance(m.previousPosition, m.bone.position);
                m.totalAngle += angle; m.maxAngle = Mathf.Max(m.maxAngle, angle / delta);
                m.totalDistance += distance; m.maxDistance = Mathf.Max(m.maxDistance, distance / delta);
                if (now - start >= 8f) { m.lateAngle += angle; m.lateDistance += distance; }
                m.previous = m.bone.localRotation; m.previousPosition = m.bone.position;
            }
            count++;
        };
        MagicaCloth2.MagicaManager.OnPostSimulation += sample;
        while (Time.realtimeSinceStartup - start < 12f)
        {
            yield return null;
            var now = Time.realtimeSinceStartup;
            if (probeClip != null && !playbackStarted && now - start > 2f)
            {
                animation.PlayAsync(clipBundle, probeClip, true);
                playbackStarted = true;
            }
            if (nudge && headBone != null)
                headBone.localRotation = now - start >= 1f && now - start < 1.7f ? headOriginal * Quaternion.Euler(0f, 25f, 0f) : headOriginal;
            if (bodyNudge)
                model.transform.position = now - start >= 1f && now - start < 1.7f ? modelOriginal + Vector3.right * .08f : modelOriginal;
        }
        MagicaCloth2.MagicaManager.OnPostSimulation -= sample;
        var duration = Time.realtimeSinceStartup - start;
        if (headBone != null && nudge) headBone.localRotation = headOriginal;
        if (bodyNudge) model.transform.position = modelOriginal;
        foreach (var cloth in cloths)
        {
            var team = MagicaCloth2.MagicaManager.Team.GetTeamDataRef(cloth.Process.TeamId);
            Debug.Log($"[PhysicsMotionProbe] end-cloth={cloth.name} active={cloth.Process.IsEnable} running={cloth.Process.IsRunning()} invisible={cloth.Process.IsCameraCullingInvisible()} distanceInvisible={cloth.Process.IsDistanceCullingInvisible()} skip={cloth.Process.IsSkipWriting()} gravityRatio={team.gravityRatio:F3} updateMode={team.updateMode} time={team.time:F3} advanced={team.time-teamTimeStart[cloth]:F3} nowTimeScale={team.nowTimeScale:F3} particles={team.particleChunk.dataLength}");
        }
        foreach (var m in motions.Where(m => m.magica).OrderByDescending(m => m.totalAngle).Take(8))
            Debug.Log($"[PhysicsMotionProbe] managed-bone={m.bone.name} angleTotal={m.totalAngle:F3}deg avg={m.totalAngle/duration:F3}deg/s peak={m.maxAngle:F3}deg/s lateAngle={m.lateAngle:F3}deg lateWorld={m.lateDistance:F5}m worldTotal={m.totalDistance:F5}m peak={m.maxDistance:F5}m/s");
        foreach (var m in motions.OrderByDescending(m => m.lateAngle).Take(8))
            Debug.Log($"[PhysicsMotionProbe] late-bone={m.bone.name} magica={m.magica} lateAngle={m.lateAngle:F3}deg lateWorld={m.lateDistance:F5}m");
        foreach (var m in motions.OrderByDescending(m => m.totalAngle).Take(25))
            Debug.Log($"[PhysicsMotionProbe] bone={m.bone.name} magica={m.magica} angleTotal={m.totalAngle:F3}deg avg={m.totalAngle/duration:F3}deg/s peak={m.maxAngle:F3}deg/s worldTotal={m.totalDistance:F5}m peak={m.maxDistance:F5}m/s");
        if (args.Contains("-prismAssertPreviewPhysics"))
        {
            bool Advanced(MagicaCloth2.MagicaCloth c) => !c.Process.IsCameraCullingInvisible() &&
                MagicaCloth2.MagicaManager.Team.GetTeamDataRef(c.Process.TeamId).time - teamTimeStart[c] > .5f;
            var skirt = cloths.Any(c => c.name.Equals("Skirt", StringComparison.OrdinalIgnoreCase) && Advanced(c));
            var hairAdvanced = cloths.Any(c => c.name.StartsWith("HAIR_", StringComparison.OrdinalIgnoreCase) && Advanced(c));
            var weightedBones = new HashSet<Transform>(model.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(s => s.sharedMesh != null && s.enabled && s.gameObject.activeInHierarchy).SelectMany(s => s.bones));
            var skirtMotion = motions.Where(m => m.magica && weightedBones.Contains(m.bone) && m.bone.name.StartsWith("Skirt_")).Sum(m => m.totalAngle);
            var hairMotion = motions.Where(m => m.magica && weightedBones.Contains(m.bone) && m.bone.name.StartsWith("HAIR_")).Sum(m => m.totalAngle);
            var clipPlaying = probeClip == null || animation.CurrentClip != null && animation.IsPreviewActive;
            Debug.Log($"[PhysicsMotionProbe] ASSERT skirtAdvanced={skirt} hairAdvanced={hairAdvanced} skirtSkinBoneDegrees={skirtMotion:F3} hairSkinBoneDegrees={hairMotion:F3} clipPlaying={clipPlaying}");
            if (!skirt || !hairAdvanced || skirtMotion < .5f || hairMotion < .5f || !clipPlaying)
            { Application.Quit(1); yield break; }
        }
        Debug.Log($"[PhysicsMotionProbe] COMPLETE id={id} seconds={duration:F2} samples={count} tracked={motions.Count}");
        Application.Quit(0);
    }
}
