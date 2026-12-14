using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Shared FuySOS normal-camera effect for the standalone character preview and
// the isolated original stage pose. Neither route enables focus-camera DoF.
internal sealed class PrismSoftOverlayPreview : ScriptableRenderPass
{
    internal static bool Requested { get; set; }
    internal static float? ProbeWeight { get; set; }
    internal static int LastCompositeFrame { get; private set; } = -1;
    internal static int LastLevelCount { get; private set; }
    internal static int LastSosSmaaFrame { get; private set; } = -1;
    internal static int LastSosCompositeFrame { get; private set; } = -1;
    internal static Vector2Int LastSosBlurSize { get; private set; }

    private const int MaxLevels = 16;
    private const float Weight = .3f, ScalingWeight = .5f, Diffusion = 3f;
    private const int DownSampleLevel = 1; // Default of game SoftOverlay; profile does not override it.
    private static readonly int SourceId = Shader.PropertyToID("_OverlaySource");
    private static readonly int LevelId = Shader.PropertyToID("_OverlayLevel");
    private static readonly int ParamsId = Shader.PropertyToID("_OverlayParams");
    private static readonly MaterialPropertyBlock Props = new MaterialPropertyBlock();
    private readonly TextureHandle[] _down = new TextureHandle[MaxLevels];
    private readonly PostProcessData _postData;
    private Material _material;
    private Material _smaa;
    private bool _loggedResourceError, _loggedSmaaError;

    internal PrismSoftOverlayPreview(PostProcessData postData)
    {
        _postData = postData;
        // Queued directly after the native character composite. The pinned
        // URP renderer consumes cameraColor after this custom pass group.
        renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
        requiresIntermediateTexture = true;
    }

    internal static bool IsStandAlonePreview
    {
        get
        {
            var loader = CharacterLoader.Instance;
            return loader != null && (loader.CurrentModel != null || PrismSdPreview.RenderRoot != null) &&
                loader.CurrentScene == null && !loader.IsSceneLoadPending && !loader.IsHomeMvPreview;
        }
    }

    internal bool Prepare(in CameraData data)
    {
        var loader = CharacterLoader.Instance;
        var stage = loader?.IsViewingSosStage == true && loader.ActiveOriginalStageCamera != null;
        if (!(stage || Requested && IsStandAlonePreview) || data.camera == null || data.camera != Camera.main ||
            data.cameraType != CameraType.Game || data.renderType != CameraRenderType.Base || !data.resolveFinalTarget)
            return false;
        var desc = data.cameraTargetDescriptor;
        if (desc.dimension != TextureDimension.Tex2D || desc.msaaSamples != 1 || desc.useDynamicScale ||
            desc.width < 4 || desc.height < 4)
            return false;
        // This pre-post insertion has not been validated after URP DoF or any
        // other stock post effects. The normal Viewer camera has post off.
        if (data.postProcessEnabled)
            return false;
        if (_material == null)
        {
            if (_loggedResourceError) return false;
            var shader = Resources.Load<Shader>("PrismSoftOverlayPreview");
            if (shader == null || !shader.isSupported)
            {
                _loggedResourceError = true;
                Debug.LogError("[SoftOverlayPreview] required SoftOverlay shader is missing or unsupported");
                return false;
            }
            _material = CoreUtils.CreateEngineMaterial(shader);
        }
        return loader?.UsesAuthoredSosView != true || PrepareSmaa();
    }

    internal void Dispose()
    {
        CoreUtils.Destroy(_material);
        _material = null;
        CoreUtils.Destroy(_smaa);
        _smaa = null;
    }

    public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
    {
        var resources = frame.Get<UniversalResourceData>();
        var camera = frame.Get<UniversalCameraData>();
        var input = resources.activeColorTexture;
        if (!input.IsValid() || resources.isActiveTargetBackBuffer)
            return;

        var desc = camera.cameraTargetDescriptor;
        var width = desc.width;
        var height = desc.height;
        var baseWidth = Mathf.FloorToInt(.5f * width / DownSampleLevel);
        var baseHeight = Mathf.FloorToInt(.5f * height / DownSampleLevel);
        var radius = Mathf.Log(Mathf.Max(baseWidth, baseHeight), 2f) + Mathf.Min(Diffusion, 10f) - 10f;
        var floor = Mathf.FloorToInt(radius);
        var count = Mathf.Clamp(floor, 1, MaxLevels);
        var sampleScale = .5f + radius - floor;

        if (CharacterLoader.Instance?.UsesAuthoredSosView == true)
        {
            // Original RDC: SMAA feeds each downsample, and UberPost binds
            // the deepest level (320x180 on the captured 1280x720 camera).
            // The game's upsample output isn't read by that final pass.
            var smooth = RecordSmaa(graph, input, width, height);
            var format = graph.GetTextureDesc(smooth);
            var currentLevel = smooth;
            int sourceW = width, sourceH = height, nextW = baseWidth, nextH = baseHeight;
            for (var i = 0; i < count; i++)
            {
                var next = NewLevel(graph, format, nextW, nextH, "Prism SOS SoftOverlay Down");
                AddStage(graph, "Prism SOS SoftOverlay Down", currentLevel, default, next, sourceW, sourceH, 0, 0, 0);
                currentLevel = next;
                sourceW = nextW; sourceH = nextH;
                nextW = Mathf.Max(1, nextW >> 1); nextH = Mathf.Max(1, nextH >> 1);
            }
            var result = NewLevel(graph, format, width, height, "Prism SOS SoftOverlay Result");
            AddStage(graph, "Prism SOS SoftOverlay Composite", currentLevel, smooth, result, sourceW, sourceH,
                2, sampleScale, ProbeWeight ?? Weight, count, new Vector2Int(sourceW, sourceH));
            resources.cameraColor = result;
            return;
        }

        // Use the actual Viewer camera encoding and precision. The original
        // game may choose a different format for its post-processing buffers.
        var inputDesc = graph.GetTextureDesc(input);
        TextureHandle current = input;
        int sw = width, sh = height;
        int w = baseWidth - 1, h = baseHeight - 1;
        for (var i = 0; i < count; i++)
        {
            var next = NewLevel(graph, inputDesc, w, h, "Prism SoftOverlay Down");
            AddStage(graph, "Prism SoftOverlay Down", current, default, next, sw, sh, 0, 0, 0);
            _down[i] = next;
            current = next;
            sw = w; sh = h;
            w = Mathf.Max(1, w >> 1);
            h = Mathf.Max(1, h >> 1);
        }
        for (var i = count - 2; i >= 0; i--)
        {
            w = Mathf.Max(1, (baseWidth - 1) >> i);
            h = Mathf.Max(1, (baseHeight - 1) >> i);
            var next = NewLevel(graph, inputDesc, w, h, "Prism SoftOverlay Up");
            AddStage(graph, "Prism SoftOverlay Up", current, _down[i], next, sw, sh, 1, sampleScale, ScalingWeight);
            current = next;
            sw = w; sh = h;
        }
        var output = NewLevel(graph, inputDesc, width, height, "Prism SoftOverlay Result");
        AddStage(graph, "Prism SoftOverlay Composite", current, input, output, sw, sh, 2, sampleScale,
            ProbeWeight ?? Weight, count);
        resources.cameraColor = output;
    }

    private static TextureHandle NewLevel(RenderGraph graph, TextureDesc source, int w, int h, string name)
    {
        return graph.CreateTexture(new TextureDesc(w, h)
        {
            colorFormat = source.colorFormat,
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            name = name,
        });
    }

    private sealed class Stage
    {
        internal TextureHandle Source, Level;
        internal Material Material;
        internal Vector4 Params;
        internal int Pass, LevelCount;
        internal Vector2Int SosBlurSize;
    }

    private void AddStage(RenderGraph graph, string name, TextureHandle source, TextureHandle level,
        TextureHandle output, int width, int height, int pass, float scale, float weight, int levelCount = 0,
        Vector2Int sosBlurSize = default)
    {
        using var builder = graph.AddRasterRenderPass<Stage>(name, out var data);
        data.Source = source;
        data.Level = level;
        data.Material = _material;
        data.Pass = pass;
        data.LevelCount = levelCount;
        data.SosBlurSize = sosBlurSize;
        data.Params = new Vector4(1f / width, 1f / height, scale, weight);
        builder.UseTexture(source);
        if (level.IsValid()) builder.UseTexture(level);
        builder.SetRenderAttachment(output, 0, AccessFlags.WriteAll);
        builder.SetRenderFunc(static (Stage stage, RasterGraphContext context) =>
        {
            Props.Clear();
            Props.SetTexture(SourceId, (Texture)stage.Source);
            if (stage.Level.IsValid()) Props.SetTexture(LevelId, (Texture)stage.Level);
            Props.SetVector(ParamsId, stage.Params);
            context.cmd.DrawProcedural(Matrix4x4.identity, stage.Material, stage.Pass,
                MeshTopology.Triangles, 3, 1, Props);
            if (stage.LevelCount > 0)
            {
                LastLevelCount = stage.LevelCount;
                LastCompositeFrame = Time.frameCount;
            }
            if (stage.SosBlurSize.x != 0)
            {
                LastSosBlurSize = stage.SosBlurSize;
                LastSosCompositeFrame = Time.frameCount;
            }
        });
    }

    private bool PrepareSmaa()
    {
        if (_smaa != null) return true;
        if (_loggedSmaaError) return false;
        var shader = _postData?.shaders?.subpixelMorphologicalAntialiasingPS;
        var area = _postData?.textures?.smaaAreaTex;
        var search = _postData?.textures?.smaaSearchTex;
        if (shader == null || !shader.isSupported || area == null || search == null)
        {
            _loggedSmaaError = true;
            Debug.LogError("[SosPost] PC renderer is missing the URP SMAA shader or lookup textures");
            return false;
        }
        _smaa = CoreUtils.CreateEngineMaterial(shader);
        _smaa.EnableKeyword("_SMAA_PRESET_HIGH"); // 0.1 threshold, diagonal search and corner detection seen in RDC.
        _smaa.SetTexture("_AreaTexture", area);
        _smaa.SetTexture("_SearchTexture", search);
        _smaa.SetFloat("_StencilRef", 64);
        _smaa.SetFloat("_StencilMask", 64);
        return true;
    }

    private TextureHandle RecordSmaa(RenderGraph graph, TextureHandle color, int w, int h)
    {
        // URP's stock three SMAA shader passes, scheduled here so the native
        // character compositor has finished and SoftOverlay consumes their output.
        var edges = graph.CreateTexture(new TextureDesc(w, h)
        {
            colorFormat = GraphicsFormat.R8G8B8A8_UNorm, clearBuffer = true, clearColor = Color.clear,
            filterMode = FilterMode.Bilinear, name = "Prism SOS SMAA Edges",
        });
        var stencil = graph.CreateTexture(new TextureDesc(w, h)
        {
            depthBufferBits = DepthBits.Depth24, clearBuffer = true, name = "Prism SOS SMAA Stencil",
        });
        var weights = graph.CreateTexture(new TextureDesc(w, h)
        {
            colorFormat = GraphicsFormat.R8G8B8A8_UNorm, clearBuffer = true, clearColor = Color.clear,
            filterMode = FilterMode.Point, name = "Prism SOS SMAA Weights",
        });
        var result = NewLevel(graph, graph.GetTextureDesc(color), w, h, "Prism SOS SMAA Result");
        var metrics = new Vector4(1f / w, 1f / h, w, h);
        AddSmaaStage(graph, "Prism SOS SMAA Edges", color, edges, stencil, default, 0, metrics);
        AddSmaaStage(graph, "Prism SOS SMAA Weights", edges, weights, stencil, default, 1, metrics);
        AddSmaaStage(graph, "Prism SOS SMAA Neighborhood", color, result, default, weights, 2, metrics);
        return result;
    }

    private sealed class SmaaStage
    {
        internal TextureHandle Source, Weights;
        internal Material Material;
        internal int Pass;
        internal Vector4 Metrics;
    }

    private void AddSmaaStage(RenderGraph graph, string name, TextureHandle source, TextureHandle output,
        TextureHandle stencil, TextureHandle weights, int pass, Vector4 metrics)
    {
        using var builder = graph.AddRasterRenderPass<SmaaStage>(name, out var data);
        data.Source = source;
        data.Weights = weights;
        data.Pass = pass;
        data.Metrics = metrics;
        data.Material = _smaa;
        builder.UseTexture(source);
        builder.SetRenderAttachment(output, 0, pass == 2 ? AccessFlags.WriteAll : AccessFlags.Write);
        if (stencil.IsValid()) builder.SetRenderAttachmentDepth(stencil, pass == 0 ? AccessFlags.Write : AccessFlags.Read);
        if (weights.IsValid()) builder.UseTexture(weights);
        builder.SetRenderFunc(static (SmaaStage stage, RasterGraphContext context) =>
        {
            stage.Material.SetVector("_Metrics", stage.Metrics);
            if (stage.Weights.IsValid()) stage.Material.SetTexture("_BlendTexture", (Texture)stage.Weights);
            Blitter.BlitTexture(context.cmd, stage.Source, new Vector4(1, 1, 0, 0), stage.Material, stage.Pass);
            if (stage.Pass == 2) LastSosSmaaFrame = Time.frameCount;
        });
    }
}
