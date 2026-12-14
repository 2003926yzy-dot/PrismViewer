using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// Static authored pose, not the game CameraworkManager's evaluated output.
internal sealed class PrismMvStageCamera
{
    internal const string SosBundle = "DXM62EGETS35NLXLNVAADZWKAM";
    internal const string SosPrefab = "LZEI3L4U7YGSMNYXIL3566XVQA";
    private const string SosRoot = "019_FuySOS";
    private const string SosNormalVolume = "gr_PostProcessVolume/Post-process Volume_Live";

    internal readonly Vector3 Position;
    internal readonly Quaternion Rotation;
    internal readonly float FieldOfView, Near, Far;
    internal readonly int CullingMask;
    internal readonly bool Hdr;
    internal readonly CameraClearFlags ClearFlags;
    internal readonly Color BackgroundColor;
    internal readonly bool OpeningAtWorldOrigin;
    internal (Vector3 target4, Vector3 target9) SosGazeTargets { get; private set; }

    private PrismMvStageCamera(Camera source, Transform stageRoot)
    {
        Position = source.transform.position;
        Rotation = source.transform.rotation;
        FieldOfView = source.fieldOfView;
        Near = source.nearClipPlane;
        Far = source.farClipPlane;
        CullingMask = source.cullingMask;
        Hdr = source.allowHDR;
        ClearFlags = source.clearFlags;
        BackgroundColor = source.backgroundColor;
        var characters = stageRoot.Find("Characters");
        OpeningAtWorldOrigin = characters != null && characters.position.sqrMagnitude < .000001f &&
            Quaternion.Angle(stageRoot.rotation, Quaternion.identity) < .001f;
    }

    internal static PrismMvStageCamera Read(string bundle, Scene source, string soloRoot = null)
    {
        if (bundle != SosBundle && soloRoot == null) return null;
        var roots = Array.FindAll(source.GetRootGameObjects(), root => root.name == (soloRoot ?? SosRoot));
        if (roots.Length != 1)
            throw new InvalidOperationException("找不到唯一的 Live 原始场景根节点");
        var rootTransform = roots[0].transform;
        var camera = rootTransform.Find("LiveCamera")?.GetComponent<Camera>();
        if (camera == null || camera.orthographic || camera.usePhysicalProperties ||
            !camera.TryGetComponent<UniversalAdditionalCameraData>(out var settings) ||
            !settings.renderPostProcessing)
            throw new InvalidOperationException("Live 原摄像机配置无法读取");
        if (soloRoot != null) return new PrismMvStageCamera(camera, rootTransform);
        var volume = rootTransform.Find(SosNormalVolume)?.GetComponent<Volume>();
        var profile = volume != null ? volume.sharedProfile : null;
        if (profile == null || profile.name != "Post-process Volume FuySOS" ||
            !profile.TryGet<DepthOfField>(out var dof) || dof.active)
            throw new InvalidOperationException("《SOS》普通镜头后处理配置与已核对的资源不符");
        var target4 = rootTransform.Find("EyeTargets/EyeTarget04");
        var target9 = rootTransform.Find("EyeTargets/EyeTarget09");
        if (target4 == null || target9 == null)
            throw new InvalidOperationException("《SOS》舞台缺少原版视线参考点");
        return new PrismMvStageCamera(camera, rootTransform)
        {
            SosGazeTargets = (target4.position, target9.position)
        };
    }

    internal void Apply(Camera camera, PrismSosOpeningMotion.Sample? sample = null)
    {
        camera.transform.SetPositionAndRotation(sample?.Position ?? Position, sample?.Rotation ?? Rotation);
        camera.fieldOfView = sample?.FieldOfView ?? FieldOfView;
        camera.nearClipPlane = Near;
        camera.farClipPlane = Far;
        camera.cullingMask = CullingMask;
        camera.allowHDR = Hdr;
    }
}
