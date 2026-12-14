using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

internal sealed class PrismHomeFloorReflection : IDisposable
{
    const int Resolution = 512;
    static readonly int ReflectionColor = Shader.PropertyToID("_ReflectionColor");
    static readonly int ReflectionTexture = Shader.PropertyToID("_PrismFloorReflection");
    static readonly int ReflectionWeight = Shader.PropertyToID("_PrismFloorReflectionWeight");

    readonly MeshRenderer _floor;
    readonly MaterialPropertyBlock _properties = new();
    readonly float _height;
    readonly float _clipOffset;
    readonly float _opacity;
    RenderTexture _texture;

    internal Camera Camera { get; }

    internal PrismHomeFloorReflection(PRISM.ReflectionPlane plane, Transform stage)
    {
        _floor = plane.GetComponent<MeshRenderer>();
        if (_floor == null || !_floor.enabled || _floor.sharedMaterials.Length != 1)
            throw new InvalidOperationException("主界面反射平面缺少地板网格：" + stage.name);
        _opacity = _floor.sharedMaterial.GetColor(ReflectionColor).a;
        if (_opacity <= 0f || _opacity > 1f)
            throw new InvalidOperationException("主界面地板缺少反射材质参数：" + stage.name);
        _height = _floor.bounds.center.y;
        _clipOffset = plane.clipPlaneOffset;

        var root = new GameObject("Home Floor Reflection");
        root.transform.SetParent(stage, false);
        Camera = root.AddComponent<Camera>();
        Camera.enabled = false;
        var settings = root.AddComponent<UniversalAdditionalCameraData>();
        settings.renderShadows = false;
        settings.renderPostProcessing = false;
        settings.requiresColorOption = CameraOverrideOption.Off;
        settings.requiresDepthOption = CameraOverrideOption.Off;
        RenderPipelineManager.beginCameraRendering += Render;
    }

    void Render(ScriptableRenderContext context, Camera source)
    {
        if (source != UnityEngine.Camera.main) return;

        var scale = (float)Resolution / Mathf.Max(source.pixelWidth, source.pixelHeight, Resolution);
        ResizeTarget(Mathf.Max(1, Mathf.RoundToInt(source.pixelWidth * scale)),
            Mathf.Max(1, Mathf.RoundToInt(source.pixelHeight * scale)));

        var mirror = Matrix4x4.Scale(new Vector3(1f, -1f, 1f));
        mirror.m13 = 2f * _height;
        var view = source.worldToCameraMatrix * mirror;
        var planePoint = view.MultiplyPoint(new Vector3(0f, _height + _clipOffset, 0f));
        var normal = view.MultiplyVector(Vector3.up).normalized;
        var clipPlane = new Vector4(normal.x, normal.y, normal.z, -Vector3.Dot(normal, planePoint));

        Camera.CopyFrom(source);
        Camera.enabled = false;
        Camera.targetTexture = _texture;
        Camera.rect = new Rect(0f, 0f, 1f, 1f);
        Camera.allowMSAA = false;
        Camera.useOcclusionCulling = false;
        Camera.clearFlags = CameraClearFlags.SolidColor;
        Camera.backgroundColor = Color.clear;
        Camera.transform.SetPositionAndRotation(mirror.MultiplyPoint(source.transform.position),
            Quaternion.LookRotation(mirror.MultiplyVector(source.transform.forward), -mirror.MultiplyVector(source.transform.up)));
        Camera.worldToCameraMatrix = view;
        Camera.projectionMatrix = source.CalculateObliqueMatrix(clipPlane);

        bool invertCulling = GL.invertCulling;
        bool hideFloor = _floor.forceRenderingOff;
        try
        {
            GL.invertCulling = !invertCulling;
            _floor.forceRenderingOff = true;
            // An auxiliary render inside the source camera callback shares its
            // frame and does not dispatch camera callbacks of its own.
#pragma warning disable CS0618
            UniversalRenderPipeline.RenderSingleCamera(context, Camera);
#pragma warning restore CS0618
        }
        finally
        {
            GL.invertCulling = invertCulling;
            _floor.forceRenderingOff = hideFloor;
        }
    }

    void ResizeTarget(int width, int height)
    {
        if (_texture != null && _texture.width == width && _texture.height == height) return;
        ReleaseTarget();
        _texture = new RenderTexture(width, height, 24, RenderTextureFormat.DefaultHDR)
        {
            name = "Home Floor Reflection",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        _floor.GetPropertyBlock(_properties);
        _properties.SetTexture(ReflectionTexture, _texture);
        _properties.SetFloat(ReflectionWeight, _opacity);
        _floor.SetPropertyBlock(_properties);
    }

    void ReleaseTarget()
    {
        if (_texture == null) return;
        Camera.targetTexture = null;
        _texture.Release();
        Object.Destroy(_texture);
    }

    public void Dispose()
    {
        RenderPipelineManager.beginCameraRendering -= Render;
        ReleaseTarget();
    }
}
