using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

public sealed partial class CharacterLoader
{
    PrismHomeMvCatalog.Scene _homeMvSource;
    PrismHomeMvSession _homeMv;
    PrismCoroutineBatch _homeMvLoad;
    Coroutine _homeMvRoutine;
    bool _homeActorLoader;

    internal bool IsHomeMvPreview => _homeMvSource != null;
    internal Camera HomeMvCamera => _homeMv?.Camera;
    internal Camera HomeReflectionCamera => _homeMv?.FloorReflection?.Camera;
    internal PrismHomeEnvironment HomeEnvironment => _homeMv?.Environment;
    internal bool CanOpenHomeMv => !IsLivePreview && !IsSceneLoadPending &&
        MvRecorder?.IsBusy != true && AnimationPlayer.Instance != null && PrismSdPreview.RenderRoot == null;

    internal IEnumerable<CharacterLoader> HomeMvActors => _homeMv?.Actors;

    internal bool SetHomeEnvironment(int hour, int weather, int season, int decoration)
    {
        return _homeMv != null && MvRecorder?.IsBusy != true &&
            _homeMv.Environment.Set(hour, weather, season, decoration, _homeMv.Time);
    }

    internal void ToggleHomeMv(PrismHomeMvCatalog.Scene source)
    {
        if (_homeMvSource == source) { StopSosStageVideo(); return; }
        if (!CanOpenHomeMv) return;
        ClearScene();
        AnimationPlayer.Instance.Stop();
        _homeMvSource = source;
        SosVideoStatus = "正在读取主界面待机场景…";
        _homeMvRoutine = StartCoroutine(RunHomeMv(source));
    }

    IEnumerator RunHomeMv(PrismHomeMvCatalog.Scene source)
    {
        yield return null;
        _homeMvLoad = new PrismCoroutineBatch(new[] { LoadHomeMv(source) }, concurrency: 1);
        yield return _homeMvLoad.Run();
        var error = _homeMvLoad.Error;
        _homeMvLoad.Dispose();
        _homeMvLoad = null;
        _homeMvRoutine = null;
        if (error != null) FailHomeMv(error);
    }

    IEnumerator LoadHomeMv(PrismHomeMvCatalog.Scene source)
    {
        var manager = BundleManager.Instance;
        GameObject placement = null;
        if (source.IsLobby)
        {
            yield return LoadPrefabAsync(HomeEntry(PrismHomeMvCatalog.LobbyPlacement), loaded => placement = loaded);
            if (placement == null) throw new FileNotFoundException("缺少事务所角色与相机预设");
        }
        var shot = source.IsLobby ? default : PrismSosOpeningMotion.ReadHomeShot(manager.EffectiveBundleRoot, manager.gameInstallRoot, source);
        GameObject prefab = null;
        yield return LoadPrefabAsync(HomeEntry(new PrismHomeMvCatalog.Part(source.Bundle, source.Address)), loaded => prefab = loaded);
        if (prefab == null) throw new FileNotFoundException("缺少主界面场景：" + source.Address);

        var staging = new GameObject("PrismHomeMvLoading");
        staging.SetActive(false);
        PrismHomeMvSession session = null;
        CharacterLoader actor = null;
        var ready = false;
        try
        {
            var stage = Instantiate(prefab, staging.transform, false);
            stage.SetActive(false);
            stage.name = source.Key;
            var castRoot = stage.transform.Find("Characters");
            if (source.IsLobby)
            {
                castRoot = new GameObject("Characters").transform;
                castRoot.SetParent(stage.transform, false);
            }
            if (castRoot == null) throw new InvalidDataException("主界面场景缺少角色挂点：" + source.Address);
            var camera = source.IsLobby ? ConfigureHomeLobbyCamera(source, stage, placement) : ConfigureHomeCamera(source, stage, shot);
            var scrollers = stage.GetComponentsInChildren<PRISM.UVScroller>(true).Where(scroller => scroller.enabled).ToArray();
            DisableSceneRuntimeControllers(stage);
            DisableSceneCamerasAndListeners(new[] { stage });
            ForceScenePreviewMaterials(stage);
            session = new PrismHomeMvSession(source, stage, camera, scrollers);
            var authoredKey = session.ApplyAuthoredLighting();
            if (source.HasAnimatedProp) session.AddAuthoredProp();
            stage.transform.SetParent(null, false);

            for (int slot = 0; slot < source.Actors.Length; slot++)
            {
                var performer = source.Actors[slot];
                var parts = new[] { performer.Body, performer.Head, performer.Hair, performer.Accessory }
                    .Where(part => part != null).Select(HomeEntry).ToArray();
                foreach (var part in parts)
                {
                    yield return PrefetchPartAsync(part);
                    if (!IsPartPrefetched(part)) throw new FileNotFoundException("缺少待机角色部件：" + part.containers[0]);
                }

                AnimationClip clip;
                var actorPosition = performer.Position;
                var actorRotation = Quaternion.Euler(0f, performer.RotationY, 0f);
                if (source.IsLobby)
                {
                    var dummy = placement.transform.Find($"Characters/{source.LobbyLayout}/Character{slot}/DummyModel");
                    clip = dummy?.GetComponent<PRISM.Scenario.DummyModel>()?.Clip;
                    if (clip == null || !clip.isLooping || !clip.humanMotion || clip.length <= 0f)
                        throw new InvalidDataException("无法读取事务所角色预设动作：" + source.LobbyLayout + "/" + slot);
                    actorPosition = placement.transform.InverseTransformPoint(dummy.position);
                    actorRotation = Quaternion.Inverse(placement.transform.rotation) * dummy.rotation;
                }
                else
                {
                    AssetBundle motionBundle = null;
                    yield return manager.LoadWithDepsAsync(performer.Motion.Bundle, bundle => motionBundle = bundle, spreadDeps: true);
                    if (motionBundle == null) throw new FileNotFoundException("缺少待机动作：" + performer.Motion.Address);
                    var request = motionBundle.LoadAssetAsync<AnimationClip>(performer.Motion.Address);
                    yield return request;
                    clip = request.asset as AnimationClip;
                    if (clip == null || !clip.humanMotion || clip.length <= 0f)
                        throw new InvalidDataException("无法读取待机动作：" + performer.Motion.Address);
                }

                actor = CreateHomeActor(performer.Character);
                foreach (var part in parts)
                {
                    var key = GetPrefabCacheKey(part);
                    if (!TryGetCachedPrefab(key, out var cached)) throw new InvalidOperationException("待机预制体已失效：" + part.containers[0]);
                    actor.StorePrefabCache(key, cached);
                }
                actor.LoadBody(parts[0]);
                actor.LoadHead(parts[1]);
                actor.LoadHair(parts[2]);
                if (parts.Length == 4) actor.LoadAccessory(performer.Accessory.Address, parts[3]);
                if (!actor.IsCostumeAssemblyLoaded(parts[0], parts[2], parts.Length == 4 ? new[] { performer.Accessory.Address } : Array.Empty<string>()) ||
                    !actor.UseGameHumanoidAvatarForPreview())
                    throw new InvalidDataException("主界面角色组装失败：" + performer.Character);
                if (performer.RightHandAttachment != null)
                    actor.BindHomeHandAccessory(performer.Accessory.Address, performer.RightHandAttachment);
                actor.CurrentModel.name = "HomeActor_" + performer.Character;
                var position = new GameObject("HomePosition_" + performer.Character).transform;
                position.SetParent(castRoot, false);
                position.SetLocalPositionAndRotation(actorPosition, actorRotation);
                actor.CurrentModel.transform.SetParent(position, false);
                session.AddPerformer(actor, clip, !source.IsLobby && performer.HasRootMotion);
                actor = null;
            }

            if (CurrentModel != null && CurrentModel.activeSelf)
            {
                _liveHiddenPerformer = CurrentModel;
                CurrentModel.SetActive(false);
            }
            stage.SetActive(true);
            _homeMv = session;
            session.Start();
            RecoveredPrismRendererFeature.InvalidateDrawList();
            TryGetRendererBounds(new[] { stage }, out var bounds, out _, out _, out _, activeOnly: true);
            SceneLighting = new PrismSceneLighting(stage, bounds, authoredKey);
            FindFirstObjectByType<ViewerUI>()?.RefreshSceneLighting();
            SosVideoStatus = null;
            ready = true;
        }
        finally
        {
            Destroy(staging);
            if (actor != null) actor.DestroyHomeActor();
            if (!ready) { _homeMv = null; session?.Dispose(); }
            MagicaClothRuntimeActivator.CurrentCharacterId = CurrentCharacterId;
        }
    }

    static Camera ConfigureHomeLobbyCamera(PrismHomeMvCatalog.Scene source, GameObject stage, GameObject placement)
    {
        var preset = placement.transform.Find("Cameras/" + source.LobbyCamera)?.GetComponent<Camera>();
        if (preset == null) throw new InvalidDataException("缺少事务所相机预设：" + source.LobbyCamera);
        var camera = new GameObject(preset.name).AddComponent<Camera>();
        camera.CopyFrom(preset);
        if (source.LobbyFieldOfView > 0f) camera.fieldOfView = source.LobbyFieldOfView;
        camera.enabled = false;
        camera.tag = "Untagged";
        camera.transform.SetParent(stage.transform, false);
        camera.transform.SetLocalPositionAndRotation(placement.transform.InverseTransformPoint(preset.transform.position),
            Quaternion.Inverse(placement.transform.rotation) * preset.transform.rotation);
        return camera;
    }

    static Camera ConfigureHomeCamera(PrismHomeMvCatalog.Scene source, GameObject stage, PrismSosOpeningMotion.Sample shot)
    {
        Camera camera;
        if (source.UsePrefabCamera)
            camera = stage.GetComponentsInChildren<Camera>(true).Single();
        else
        {
            // Home's menu camera is instantiated at runtime from the camera JSON.
            // Stage cameras can have clip planes set for background capture.
            var view = new GameObject("Home Camera");
            view.transform.SetParent(stage.transform, false);
            camera = view.AddComponent<Camera>();
            camera.nearClipPlane = .02f;
            camera.farClipPlane = 500f;
        }
        camera.enabled = false;
        camera.tag = "Untagged";
        camera.transform.SetPositionAndRotation(stage.transform.TransformPoint(shot.Position), stage.transform.rotation * shot.Rotation);
        camera.fieldOfView = shot.FieldOfView;
        return camera;
    }

    void BindHomeHandAccessory(string key, string attachmentName)
    {
        // The phone's prefab carries a search bone in rest space. Bind its
        // attachment (and authored acceSMP offset) to the animated hand.
        var attachment = _accessoryInstances[key].GetComponentsInChildren<Transform>(true)
            .Single(bone => bone.name == attachmentName);
        var hand = CurrentModel.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.RightHand);
        if (hand == null) throw new InvalidDataException("主界面角色缺少右手挂点：" + CurrentCharacterId);
        attachment.SetParent(hand, false);
    }

    internal void InitializeHomeActorPhysics()
    {
        _springRefreshSuspendCount = 0;
        RefreshSpringBonePhysics();
    }

    CharacterLoader CreateHomeActor(string character)
    {
        // Keep authoring and physics in the same loader used for wardrobe
        // models. The separate instance owns only one Home performer's parts.
        var host = new GameObject("HomeActorLoader_" + character);
        host.SetActive(false);
        var actor = host.AddComponent<CharacterLoader>();
        actor._homeActorLoader = true;
        actor._currentCharacterId = character;
        actor._catalogAssetHashCache = _catalogAssetHashCache;
        actor._catalogAssetsByHashCache = _catalogAssetsByHashCache;
        actor.SuspendSpringPhysicsRefresh();
        host.SetActive(true);
        return actor;
    }

    static CharacterDatabase.BundleEntry HomeEntry(PrismHomeMvCatalog.Part part) => new()
    { file = part.Bundle, containers = new List<string> { part.Address } };

    internal void ApplyHomeActorFacePose(double time)
    {
        foreach (var follower in CurrentModel.GetComponentsInChildren<PrismFaceRigFollower>(true))
            if (follower.enabled) follower.ApplyNow();
        if (CurrentFacialController is { } face)
        {
            face.SetTimelineBlinkTime(time);
            face.ApplyNow();
        }
        ApplyCostumeFacePaintPose();
    }

    internal void DestroyHomeActor()
    {
        if (_modelRoot != null)
        {
            _modelRoot.SetActive(false);
            Destroy(_modelRoot);
        }
        if (_fallbackMat != null) Destroy(_fallbackMat);
        Destroy(gameObject);
    }

    internal void TickHomeMv()
    {
        try { _homeMv?.Tick(); }
        catch (Exception error) { FailHomeMv(error); }
    }

    void StopHomeMv()
    {
        if (!IsHomeMvPreview) return;
        if (_homeMvRoutine != null) StopCoroutine(_homeMvRoutine);
        _homeMvLoad?.Dispose();
        _homeMvRoutine = null;
        _homeMvLoad = null;
        _homeMvSource = null;
        _homeMv?.Dispose();
        _homeMv = null;
        SceneLighting = null;
        RecoveredPrismRendererFeature.InvalidateDrawList();
        Camera.main?.GetComponent<OrbitCamera>()?.ReleaseOriginalStageCamera();
        FindFirstObjectByType<ViewerUI>()?.RefreshSceneLighting();
    }

    void FailHomeMv(Exception error)
    {
        StopSosStageVideo();
        SosVideoStatus = "主界面待机未能播放 · " + error.Message;
        Debug.LogWarning("[HomeMV] " + error);
    }
}
