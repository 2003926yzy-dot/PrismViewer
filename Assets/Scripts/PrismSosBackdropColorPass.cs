using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

internal sealed class PrismSosBackdropColorPass : ScriptableRenderPass
{
    private static readonly int SourceId = Shader.PropertyToID("_PrismSosBackdropSource");
    private static readonly Vector4 FullTexture = new Vector4(1, 1, 0, 0);
    private readonly MaterialPropertyBlock _properties = new();
    private MeshRenderer _screen;
    private Material _material;

    internal PrismSosBackdropColorPass()
    {
        renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
        requiresIntermediateTexture = true;
    }

    internal bool Prepare(in CameraData data)
    {
        if (QualitySettings.activeColorSpace != ColorSpace.Linear || data.cameraType != CameraType.Game ||
            data.camera != Camera.main || data.renderType != CameraRenderType.Base)
            return false;

        _screen = CharacterLoader.Instance?.ActiveSosOpeningScreen;
        if (_screen == null || (data.camera.cullingMask & (1 << _screen.gameObject.layer)) == 0)
            return false;

        if (_material == null)
        {
            var shader = Resources.Load<Shader>("PrismSosBackdropColor");
            if (shader == null || !shader.isSupported)
                throw new System.InvalidOperationException("SOS backdrop color shader is missing or unsupported");
            _material = CoreUtils.CreateEngineMaterial(shader);
        }
        return true;
    }

    internal void Dispose() => CoreUtils.Destroy(_material);

    private sealed class PassData
    {
        internal TextureHandle Source;
        internal Mesh Mesh;
        internal Matrix4x4 Matrix;
        internal Material Material;
        internal MaterialPropertyBlock Properties;
    }

    public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
    {
        var resources = frame.Get<UniversalResourceData>();
        var source = resources.activeColorTexture;
        var depth = resources.activeDepthTexture;
        if (!source.IsValid() || !depth.IsValid() || resources.isActiveTargetBackBuffer)
            throw new System.InvalidOperationException("SOS backdrop requires the camera color and depth attachments");

        var desc = graph.GetTextureDesc(source);
        desc.name = "Prism SOS Backdrop Linear Color";
        desc.clearBuffer = false;
        var result = graph.CreateTexture(desc);

        using var builder = graph.AddRasterRenderPass<PassData>("Prism SOS Backdrop Color Conversion", out var data);
        data.Source = source;
        data.Mesh = _screen.GetComponent<MeshFilter>().sharedMesh;
        data.Matrix = _screen.localToWorldMatrix;
        data.Material = _material;
        data.Properties = _properties;
        builder.UseTexture(source);
        builder.SetRenderAttachmentDepth(depth, AccessFlags.Read);
        builder.SetRenderAttachment(result, 0, AccessFlags.WriteAll);
        builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
        {
            Blitter.BlitTexture(context.cmd, pass.Source, FullTexture, 0, false);
            pass.Properties.SetTexture(SourceId, (Texture)pass.Source);
            context.cmd.DrawMesh(pass.Mesh, pass.Matrix, pass.Material, 0, 0, pass.Properties);
        });
        // The original base and LED dots blend in display space. Decode their
        // combined pixels before the character and transparent stage effects.
        resources.cameraColor = result;
    }
}
