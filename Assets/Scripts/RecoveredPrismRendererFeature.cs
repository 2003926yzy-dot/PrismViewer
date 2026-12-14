using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Scripting;

/// <summary>
/// 1) Bind reconstructed CharacterShaderManager buffers.
/// 2) Force-draw recovered Anim2D3D materials (body FORWARD + optional FORWARD_OUTLINE).
///
/// Why not RendererList alone:
/// - Game pass Names are FORWARD / FORWARD_OUTLINE, but URP filters LightMode tags.
/// - DrawRenderer alone still produced zero visible pixels for skinned characters.
///
/// force-draw-pass-v81-layered-hair-alpha-face:
/// - Path A body = CharacterOutline/Hair (no Character.bundle). BakeMesh+FORWARD when isSupported.
/// - v70: native lift — BrightColor mid→white; LightInfluence low; ShadeOff body; PL pin.
/// - v71: native FORWARD_OUTLINE inventory; rim/spec keywords when maps on mat.
/// - v72: all-slot ScaleZ/OutlineAdjust/Eye defaults; capture PL force; face shade when face_sd;
///        native self-shadow keyword when cast map valid; outline width floor + setting group.
/// - Bridge remains fallback if shader dead / EyeBall.
/// - Material CB packs: unrecoverable (D3D12 auto_cb empty) — not invented.
/// </summary>
[Preserve]
public sealed class RecoveredPrismRendererFeature : ScriptableRendererFeature
{
    // Survives managed stripping / marker string probes in player builds.
    public const string ForceDrawBuildMarker = "force-draw-pass-v98-view-correct-face-cards";

    // Path 3 default OFF: Unlit underlay was pink/purple see-through and is not game parity.
    // Toggle via GameRenderParity.SolidFallbackEnabled or RecoveredPrismRendererFeature.DrawSolidFallbackFirst.
    public static bool DrawSolidFallbackFirst = false;

    /// <summary>
    /// Diagnostic: draw _MainTex via Unlit before game passes.
    /// v11 proved RT path; default OFF so we judge real Anim2D3D output.
    /// </summary>
    public static bool DrawMainTexProbe = false;

    /// <summary>
    /// Select the shared native compositor rather than the direct draw probe.
    /// Ignored when PreferUrpAnim2D3DDraw is true (URP tag path owns drawing).
    /// </summary>
    public static bool UseEndCameraOverlay = true;
    // Production always resolves the character before the screen-space UI.
    // False is reserved for paired legacy readback probes.
    internal static bool CompositeBeforePostProcessing = true;
    internal static int LastPrePostCompositeFrame { get; private set; } = -1;

    /// <summary>
    /// Diagnostic-only: keep force-draw renderers suppressed from normal URP draws
    /// when the RenderGraph fallback is selected, preventing a double render.
    /// The fallback probe opts in explicitly; production defaults remain unchanged.
    /// </summary>
    public static bool SuppressUrpForRenderGraphFallback = false;

    /// <summary>
    /// Path A: force-draw body with recovered Anim2D3D material (CharacterOutline/Hair)
    /// instead of Prism bridge. EndCamera BakeMesh still required (DrawRenderer=0 pixels).
    /// Falls back to bridge when shader missing / unsupported / EyeBall.
    /// v70: native lift applied per-draw; default ON to exercise CharacterOutline path.
    /// </summary>
    public static bool PreferNativeAnim2D3DBody = true;

    /// <summary>
    /// Opt-in: try URP DrawRenderers with ShaderTagId FORWARD / FORWARD_OUTLINE.
    /// Historical skinned path often draws 0 pixels — keep false for production preview.
    /// When true, endCamera force-draw is skipped so results are not mixed.
    /// </summary>
    public static bool PreferUrpAnim2D3DDraw = false;

    /// <summary>
    /// Force-draw second pass / outline diagnostics.
    /// Default OFF for Viewer: no character silhouette outline.
    /// Killswitch for silhouette regressions (set false → v13 body-only).
    /// </summary>
    public static bool ForceDrawOutline = false;
    public static bool RespectMaterialRenderQueue = true;

    /// <summary>
    /// 0=expand shell+body (default attempt)
    /// 1=inflate bake verts×2 from center (single draw)
    /// 2=zero bake verts (single draw) — if still visible, shader ignores mesh positions
    /// 3=skip all force-draws — if still visible, another path paints the character
    /// 4=matrix scale×2 only (v31 nuclear)
    /// </summary>
    public static int OutlineDiagMode = 0;

    public static int DrawListVersion;
#if UNITY_EDITOR
    public static bool RejectFaceCardsForRegression;
    public static bool BypassFaceCardVisibilityForRegression;
#endif
    private static bool _endCameraHookInstalled;
    private static bool _beginCameraHookInstalled;
    private static bool _overlayBusy;
    private static int _lastOverlayFrame = -1;
    private static bool _loggedUrpProbe;

    public static void InvalidateDrawList()
    {
        DrawListVersion++;
        // Soft invalidate: keep bake meshes (Destroy mid-frame caused stalls).
        DrawAnim2D3DForwardPass.SoftInvalidateDrawList();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallEndCameraOverlay()
    {
        if (_endCameraHookInstalled)
            return;
        _endCameraHookInstalled = true;
        RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
        RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
        if (!_beginCameraHookInstalled)
        {
            _beginCameraHookInstalled = true;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }
        Debug.Log("[RecoveredPrism] " + ForceDrawBuildMarker + " endCamera hook installed" +
                  " probe=" + DrawMainTexProbe + " solidFallback=" + DrawSolidFallbackFirst +
                  " outline=" + ForceDrawOutline + " preferUrp=" + PreferUrpAnim2D3DDraw +
                  " nativeBody=" + PreferNativeAnim2D3DBody +
                  " diagMode=" + OutlineDiagMode +
                  " urpSuppress=True dither0=True safeSubmit=True shellAfterBody=True");
    }

    /// <summary>
    /// Before URP draws: turn off GameObject renderers we will force-draw, so silhouette
    /// comes only from endCamera BakeMesh path (otherwise URP can hide all outline experiments).
    /// When Original is off, clear suppression so Prism preview path works again.
    /// </summary>
    private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
    {
        RecoveredPrismShaderGlobals.UpdateCameraClipBias(camera);
        if (camera == null || camera.cameraType != CameraType.Game)
            return;
        var main = Camera.main;
        if (main != null && camera != main)
            return;

        if (PreferUrpAnim2D3DDraw ||
            (!UseEndCameraOverlay && !SuppressUrpForRenderGraphFallback) ||
            !CharacterLoader.UseOriginalGameShaders)
        {
            DrawAnim2D3DForwardPass.ClearUrpSuppressionForForceDrawRenderers();
            return;
        }

        DrawAnim2D3DForwardPass.SuppressUrpForForceDrawRenderers();
    }

    private static void OnEndCameraRendering(ScriptableRenderContext context, Camera camera)
    {
        // URP tag probe owns the frame when enabled — avoid double-draw over force-draw.
        if (PreferUrpAnim2D3DDraw)
            return;
        if (!UseEndCameraOverlay || CompositeBeforePostProcessing)
            return;
        if (!CharacterLoader.UseOriginalGameShaders)
            return;
        if (camera == null || camera.cameraType != CameraType.Game)
            return;
        // One force-draw per frame; avoid UI/aux Game cameras stacking work.
        if (_lastOverlayFrame == Time.frameCount)
            return;
        if (_overlayBusy)
            return;
        // Prefer MainCamera only when present (viewer single-view).
        var main = Camera.main;
        if (main != null && camera != main)
            return;
        _overlayBusy = true;
        _lastOverlayFrame = Time.frameCount;
        try
        {
            DrawAnim2D3DForwardPass.ExecuteEndCameraOverlay(context, camera);
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning("[RecoveredPrism] endCamera overlay aborted: " + ex.Message);
        }
        finally
        {
            _overlayBusy = false;
        }
    }

    private BindCharacterBuffersPass _bindPass;
    private DrawAnim2D3DForwardPass _drawPass;
    private Anim2D3DUrpTagPass _urpTagPass;
    private NativeCompositeBeforePostPass _nativePrePostPass;
    private NativeCompositeBeforePostPass _nativeWithSceneDepth;
    private PrismSosBackdropColorPass _sosBackdrop;
    private PrismSoftOverlayPreview _softOverlay;
    [SerializeField] private PostProcessData sosPostProcessData;

    public override void Create()
    {
        InstallEndCameraOverlay();
        _bindPass = new BindCharacterBuffersPass
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingOpaques
        };
        _drawPass = new DrawAnim2D3DForwardPass
        {
            // Fallback only when UseEndCameraOverlay=false and PreferUrp=false.
            renderPassEvent = RenderPassEvent.AfterRenderingTransparents
        };
        _urpTagPass = new Anim2D3DUrpTagPass
        {
            renderPassEvent = RenderPassEvent.AfterRenderingOpaques
        };
        _nativePrePostPass = new NativeCompositeBeforePostPass
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing,
            requiresIntermediateTexture = true
        };
        _nativeWithSceneDepth = new NativeCompositeBeforePostPass(mergeSceneDepth: true)
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents,
            requiresIntermediateTexture = true
        };
        _sosBackdrop?.Dispose();
        _sosBackdrop = new PrismSosBackdropColorPass();
        _softOverlay?.Dispose();
        _softOverlay = new PrismSoftOverlayPreview(sosPostProcessData);
    }

    protected override void Dispose(bool disposing)
    {
        _sosBackdrop?.Dispose();
        _sosBackdrop = null;
        _softOverlay?.Dispose();
        _softOverlay = null;
        base.Dispose(disposing);
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        var lights = renderingData.lightData;
        var mainIndex = lights.mainLightIndex;
        if (mainIndex >= lights.visibleLights.Length) mainIndex = -1;
        UniversalRenderPipeline.InitializeLightConstants_Common(lights.visibleLights, mainIndex,
            out var mainPosition, out var mainColor, out _, out _, out _);
        RecoveredPrismShaderGlobals.UpdateMainLight(mainPosition, mainColor);
        // Evaluate authored head/camera-dependent ring data before buffers are bound.
        RecoveredPrismAngelRing.UpdateForCamera(renderingData.cameraData.camera);

        if (_bindPass == null || _drawPass == null || _urpTagPass == null || _nativePrePostPass == null ||
            _nativeWithSceneDepth == null || _sosBackdrop == null || _softOverlay == null)
            Create();

        renderer.EnqueuePass(_bindPass);
        if (_sosBackdrop.Prepare(renderingData.cameraData))
            renderer.EnqueuePass(_sosBackdrop);

        if (!CharacterLoader.UseOriginalGameShaders)
            return;

        // Opt-in URP ShaderTag path (diagnostic). Mutually exclusive with force-draw overlay.
        if (PreferUrpAnim2D3DDraw)
        {
            renderer.EnqueuePass(_urpTagPass);
            return;
        }

        var camera = renderingData.cameraData.camera;
        var loader = CharacterLoader.Instance;
        if (UseEndCameraOverlay && CompositeBeforePostProcessing &&
            camera != null && camera.cameraType == CameraType.Game)
        {
            if (camera == loader?.HomeReflectionCamera)
            {
                renderer.EnqueuePass(_nativeWithSceneDepth);
                return;
            }
            if (camera == Camera.main)
            {
                if (PrismSdPreview.RenderRoot != null || loader != null &&
                    (loader.HomeMvCamera != null || loader.CurrentModel != null || loader.CurrentHead != null))
                    renderer.EnqueuePass(loader?.UsesAuthoredSosView == true || loader?.HomeMvCamera != null
                        ? _nativeWithSceneDepth : _nativePrePostPass);
                if (_softOverlay.Prepare(renderingData.cameraData))
                    renderer.EnqueuePass(_softOverlay);
                return;
            }
        }

        // The direct force-draw probe remains separate from the compositor.
        if (!UseEndCameraOverlay)
            renderer.EnqueuePass(_drawPass);
    }

    private sealed class NativeCompositeBeforePostPass : ScriptableRenderPass
    {
        private readonly bool _mergeSceneDepth;
        internal NativeCompositeBeforePostPass(bool mergeSceneDepth = false) => _mergeSceneDepth = mergeSceneDepth;

        private sealed class PassData
        {
            public TextureHandle Output, SceneDepth;
            public Camera Camera;
            public int Width, Height;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            var camera = frameData.Get<UniversalCameraData>();
            var color = resources.activeColorTexture;
            if (!color.IsValid() || resources.isActiveTargetBackBuffer)
                return;
            var sceneDepth = _mergeSceneDepth ? resources.activeDepthTexture : default;
            if (_mergeSceneDepth && !sceneDepth.IsValid())
                throw new System.InvalidOperationException("Character compositing requires scene depth before transparent stage effects");

            // The shared compositor writes native self-shadow and private
            // character depth/stencil targets before blending into scene color.
            // URP's UnsafePass sample uses this API for in-pass target changes.
            using var builder = renderGraph.AddUnsafePass<PassData>(_mergeSceneDepth ?
                "Prism Character Color and Depth Before Transparencies" : "Prism Native Character Before Post", out var data);
            data.Output = color;
            data.SceneDepth = sceneDepth;
            data.Camera = camera.camera;
            data.Width = camera.cameraTargetDescriptor.width;
            data.Height = camera.cameraTargetDescriptor.height;
            builder.UseTexture(color, AccessFlags.ReadWrite);
            if (sceneDepth.IsValid()) builder.UseTexture(sceneDepth, AccessFlags.ReadWrite);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) =>
            {
                var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                RenderTargetIdentifier? depth = default;
                if (pass.SceneDepth.IsValid()) depth = (RenderTargetIdentifier)pass.SceneDepth;
                if (!DrawAnim2D3DForwardPass.QueueNativeComposite(cmd, pass.Camera, pass.Output, pass.Width, pass.Height,
                    intermediate: true, sceneDepth: depth))
                    return;
                LastPrePostCompositeFrame = Time.frameCount;
            });
        }
    }

    /// <summary>
    /// Opt-in: DrawRenderers with game pass names as ShaderTagId.
    /// Logs once; if skinned still invisible, leave PreferUrpAnim2D3DDraw=false.
    /// </summary>
    private sealed class Anim2D3DUrpTagPass : ScriptableRenderPass
    {
        private static readonly ShaderTagId TagForward = new ShaderTagId("FORWARD");
        private static readonly ShaderTagId TagOutline = new ShaderTagId("FORWARD_OUTLINE");
        private static readonly ShaderTagId TagOutlineShort = new ShaderTagId("OUTLINE");
        private static readonly ShaderTagId TagSrpDefault = new ShaderTagId("SRPDefaultUnlit");

        private const string PassName = "Recovered Anim2D3D URP Tag Probe";

        [System.Obsolete]
        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            if (!PreferUrpAnim2D3DDraw || !CharacterLoader.UseOriginalGameShaders)
                return;

            var cam = renderingData.cameraData.camera;
            if (cam == null || cam.cameraType != CameraType.Game)
                return;

            var sorting = new SortingSettings(cam) { criteria = SortingCriteria.CommonOpaque };
            var filter = new FilteringSettings(RenderQueueRange.all);

            var cmd = CommandBufferPool.Get(PassName);
            RecoveredPrismShaderGlobals.Bind(cmd);
            context.ExecuteCommandBuffer(cmd);
            cmd.Clear();
            CommandBufferPool.Release(cmd);

            DrawTag(context, ref renderingData, sorting, filter, TagForward, "FORWARD");
            if (ForceDrawOutline)
            {
                DrawTag(context, ref renderingData, sorting, filter, TagOutline, "FORWARD_OUTLINE");
                DrawTag(context, ref renderingData, sorting, filter, TagOutlineShort, "OUTLINE");
            }

            // Fallback tag some stripped variants use.
            DrawTag(context, ref renderingData, sorting, filter, TagSrpDefault, "SRPDefaultUnlit");

            if (!_loggedUrpProbe)
            {
                _loggedUrpProbe = true;
                Debug.Log("[RecoveredPrism] force-draw-pass-v22-anim2d3d-outline URP tag probe active " +
                          "(PreferUrp=true). If character is black, set PreferUrpAnim2D3DDraw=false " +
                          "to restore endCamera force-draw + outline.");
            }
        }

        private static void DrawTag(
            ScriptableRenderContext context,
            ref RenderingData renderingData,
            SortingSettings sorting,
            FilteringSettings filter,
            ShaderTagId tag,
            string label)
        {
            var drawing = new DrawingSettings(tag, sorting)
            {
                perObjectData = PerObjectData.None,
                enableDynamicBatching = false,
                enableInstancing = false
            };
            context.DrawRenderers(renderingData.cullResults, ref drawing, ref filter);
            if (!_loggedUrpProbe)
                Debug.Log("[RecoveredPrism] URP DrawRenderers tag=" + label + " id=" + tag.name);
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            // Unity 6 RG path: Execute obsolete may not run. Use unsafe pass + legacy draw is limited.
            // Prefer forcing non-RG Execute via compatibility; if only RG runs, log once.
            if (!PreferUrpAnim2D3DDraw)
                return;
            if (_loggedUrpProbe)
                return;
            // RecordRenderGraph without cullResults cannot call DrawRenderers safely here.
            // Obsolete Execute still fires on Forward renderer when native RP path allows it.
        }
    }

    private sealed class BindCharacterBuffersPass : ScriptableRenderPass
    {
        private const string PassName = "Recovered PRISM Character Buffers";

        private sealed class PassData
        {
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            using (var builder = renderGraph.AddUnsafePass<PassData>(PassName, out var passData))
            {
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((PassData data, UnsafeGraphContext context) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                    RecoveredPrismShaderGlobals.Bind(cmd);
                });
            }
        }

        [System.Obsolete]
        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            var commandBuffer = CommandBufferPool.Get(PassName);
            RecoveredPrismShaderGlobals.Bind(commandBuffer);
            context.ExecuteCommandBuffer(commandBuffer);
            CommandBufferPool.Release(commandBuffer);
        }
    }

    private sealed class DrawAnim2D3DForwardPass : ScriptableRenderPass
    {
        private const string PassName = "Recovered Anim2D3D FORCE DRAW";
        private const string Marker = RecoveredPrismRendererFeature.ForceDrawBuildMarker;
        // Floor for game _OutlineWidth (many assets store tiny values).
        private const float OutlineWidthFloor = 0.05f;
        // Near-black outline (game CharacterOutline-like). Magenta was diagnostic-only (v49).
        private static readonly Color OutlineShellColor = new Color(0.06f, 0.02f, 0.08f, 1f);
        // Local uniform scale for matrix-scale diag (mode 4).
        private const float OutlineScale = 2.0f;

        // Cull Off: recovered shaders often hardcode Cull; soft _Cull is unreliable.
        // Albedo comes from MainTex when Anim2D3D is near-black.
        private static CullMode _forceDrawBodyCull = CullMode.Off;
        private static bool _forceDrawUsesDepthStencil;
        private static readonly int CharacterCompositeRt =
            Shader.PropertyToID("_PrismCharacterCompositeRT");
        private static readonly int CharacterCompositeDepth = Shader.PropertyToID("_PrismCharacterCompositeDepth");

        private static bool _loggedOutlineBridge;
        private static int _outlineDrawCount;
        private static bool _loggedOutlineDraws;
        // Reused MPB for shell draw — tint without clone / without mutating shared body mat.
        private static MaterialPropertyBlock _shellMpb;
        // Shell material clones — kept for optional paths; v30 shell does not use clones.
        private static readonly Dictionary<int, Material> OutlineMaterialClones = new Dictionary<int, Material>(64);
        // Dedicated ViewerOutline / solid shell mats (never mutate shared body mats).
        private static Material _viewerOutlineShellMat;
        private static Material _solidMagentaShellMat;
        private static Material _depthOnlyMat;
        private static Material _eyeStencilMat;
        private static readonly Dictionary<int, Material> FaceCardMaterials = new Dictionary<int, Material>();
        private static float _faceCardDepthBiasScale = 1f;
        private static bool _loggedFaceCardVisibility;
        private static MaterialPropertyBlock _eyeStencilProperties;
        private static bool _eyeStencilReady;
        private static bool _missingEyeForwardPassLogged;
        private static GameObject _cachedEyeMaskHead;
        private static SkinnedMeshRenderer _cachedEyeMaskLeft, _cachedEyeMaskRight;
        private static int _eyeClosureChannelLeft, _eyeClosureChannelRight;
        private static bool _eyeStencilDiagnosticLogged;
        private static GameObject _mouthStencilHead;
        private static DrawItem _mouthMask, _mouthInterior;
        private static MaterialPropertyBlock _mouthStencilProperties;
        private static bool _mouthStencilDiagnosticLogged;
        private static readonly Dictionary<int, Material> MaskWriterMaterials =
            new Dictionary<int, Material>(4);
        // CPU-expanded meshes only when source.isReadable (bake meshes).
        private static readonly Dictionary<int, Mesh> ExpandedMeshes = new Dictionary<int, Mesh>(64);
        private static readonly Dictionary<int, int> ExpandSourceVerts = new Dictionary<int, int>(64);
        private static readonly HashSet<int> ExpandSkipKeys = new HashSet<int>();
        // Thin radial inflate (object space). v49 0.018–0.07 made a fat diagnostic blob.
        private const float ExpandMin = 0.0025f;
        private const float ExpandMax = 0.008f;
        private const float ExpandBoundsFactor = 0.005f;
        // Bump when expand constants change so cached shells rebuild.
        private const int ExpandCacheVersion = 50;
        private static Material _screenOutlineMaterial;
        private static readonly int ScreenOutlineTempId = Shader.PropertyToID("_PrismSSOutlineTemp");
        private static readonly int ForceDrawCompositeId = Shader.PropertyToID("_PrismFDComposite");
        private static bool _loggedScreenOutline;
        private static Material _fullscreenTintMaterial;
        private static Material _fullscreenCompositeMaterial;
        private static Mesh _fullscreenNdcQuad;
        private static bool _loggedNuclearDiag;
        private static float _lastShellLogTime = -999f;

        // Body color only in PreferredPassNames. Outline is appended explicitly after FORWARD
        // (never via Preferred list, so SkipPassNameTokens OUTLINE still protects index scan).
        private static readonly string[] PreferredPassNames =
        {
            "FORWARD",
            "pass_0",
            "Unnamed Pass 0",
        };

        private static readonly string[] SkipPassNameTokens =
        {
            "SHADOW", "DEPTH", "DEPTHONLY", "DEPTHNORMAL", "META", "MOTION",
            "REFLECTION", "LDRBLOOM", "PRISMSELFSHADOW", "PICKING", "SELECTION",
            "OUTLINE",
        };

        private static readonly string[] OutlinePassNames =
        {
            "FORWARD_OUTLINE",
            "OUTLINE",
        };

        private static bool _loggedPassTags;
        private static Material _solidFallbackMaterial;
        // Per game-mat Prism/Toon|Hair|Face clone for force-draw body (textures from source only).
        private static readonly Dictionary<int, Material> PrismBridgeMaterials = new Dictionary<int, Material>(64);
        // Per game-mat ViewerUnlit body — MUST be per-src: CommandBuffer.DrawMesh reads mat at execute.
        private static readonly Dictionary<int, Material> UnlitBodyMaterials = new Dictionary<int, Material>(64);
        private static readonly List<Material> MaterialScratch = new List<Material>(8);
        private static readonly List<DrawItem> CachedItems = new List<DrawItem>(128);
        private static readonly HashSet<int> SanitizedMaterialIds = new HashSet<int>();
        // All surfaces and shadow casters must use the SAME frame's final pose.
        // A 12-frame body/hair cache with per-frame facial skins made the face
        // detach visually and old hair/arm silhouettes cast shadows on its new pose.
        // Reuse each bake across shadow/color/mask/outline draws within this frame.
        private static readonly Dictionary<int, Mesh> BakedMeshes = new Dictionary<int, Mesh>(64);
        private static readonly Dictionary<int, int> BakeFrameBySmr = new Dictionary<int, int>(64);
        private sealed class BakeUvRepair
        {
            public Mesh Source;
            public int VertexCount;
            public Vector2[] Uv0;
            public Vector2[] Uv1;
        }
        private static readonly Dictionary<int, BakeUvRepair> BakeUvRepairs = new Dictionary<int, BakeUvRepair>(64);
        private static int _cachedListVersion = -1;
        private static int _cachedFrame = -999;
        private const int CollectIntervalFrames = 60;

        public static void ClearSanitizeCache()
        {
            ClearUrpSuppressionForForceDrawRenderers();
            SanitizedMaterialIds.Clear();
            CachedItems.Clear();
            _cachedEyeMaskHead = null;
            _cachedEyeMaskLeft = _cachedEyeMaskRight = null;
            _cachedListVersion = -1;
            // Keep _loggedPassTags so diagnostics don't spam every invalidate.
            ClearBakeCache();
            ClearOutlineMaterialClones();
            ClearPrismBridgeMaterials();
        }

        /// <summary>
        /// List/material changed: rebuild draw list next frame. Do not Destroy bake meshes.
        /// </summary>
        public static void SoftInvalidateDrawList()
        {
            // Never discard the only references to renderers currently hidden
            // with forceRenderingOff. Body/hair/material switches can move a
            // renderer out of the force-draw set; leaving the old flag behind
            // made the face disappear while the separately bridged eyes stayed.
            ClearUrpSuppressionForForceDrawRenderers();
            CachedItems.Clear();
            _cachedEyeMaskHead = null;
            _cachedEyeMaskLeft = _cachedEyeMaskRight = null;
            _cachedListVersion = -1;
            // Allow sanitize again for new material instances only.
            SanitizedMaterialIds.Clear();
            // Mark all bakes stale without Destroy (reuse Mesh objects).
            BakeFrameBySmr.Clear();
            ClearOutlineMaterialClones();
            ClearPrismBridgeMaterials();
        }

        private static void ClearPrismBridgeMaterials()
        {
            foreach (var material in FaceCardMaterials.Values)
                if (material != null) Object.Destroy(material);
            FaceCardMaterials.Clear();
            foreach (var kv in PrismBridgeMaterials)
            {
                if (kv.Value != null)
                    UnityEngine.Object.Destroy(kv.Value);
            }
            PrismBridgeMaterials.Clear();
            foreach (var kv in UnlitBodyMaterials)
            {
                if (kv.Value != null)
                    UnityEngine.Object.Destroy(kv.Value);
            }
            UnlitBodyMaterials.Clear();
        }

        private static void ClearOutlineMaterialClones()
        {
            foreach (var kv in OutlineMaterialClones)
            {
                if (kv.Value != null)
                    Object.Destroy(kv.Value);
            }
            OutlineMaterialClones.Clear();
        }

        private static void ClearBakeCache()
        {
            foreach (var kv in BakedMeshes)
            {
                if (kv.Value != null)
                    Object.Destroy(kv.Value);
            }
            BakedMeshes.Clear();
            BakeFrameBySmr.Clear();
            BakeUvRepairs.Clear();
            ClearExpandedMeshes();
        }

        private static void ClearExpandedMeshes()
        {
            foreach (var kv in ExpandedMeshes)
            {
                if (kv.Value != null)
                    Object.Destroy(kv.Value);
            }
            ExpandedMeshes.Clear();
            ExpandSourceVerts.Clear();
            ExpandSkipKeys.Clear();
        }

        /// <summary>
        /// Prevent URP DrawRenderers from painting the same SMR/Mesh we force-draw.
        /// Must run beginCamera (before URP), not only endCamera.
        /// </summary>
        public static void SuppressUrpForForceDrawRenderers()
        {
            var items = GetCachedDrawItems();
            for (var i = 0; i < items.Count; i++)
            {
                var r = items[i].Renderer;
                if (r == null)
                    continue;
                // forceRenderingOff keeps component "enabled" for bake/animator; URP skips draw.
                r.forceRenderingOff = true;
            }
        }

        public static void ClearUrpSuppressionForForceDrawRenderers()
        {
            // Only clear on renderers we still track; new parts default false from loader.
            var items = CachedItems;
            for (var i = 0; i < items.Count; i++)
            {
                var r = items[i].Renderer;
                if (r == null)
                    continue;
                r.forceRenderingOff = false;
            }
        }

        /// <summary>
        /// Legacy readback probe: submit onto CameraTarget without re-entry.
        /// </summary>
        public static void ExecuteEndCameraOverlay(ScriptableRenderContext context, Camera cam)
        {
            if (cam == null)
                return;

            var cmd = CommandBufferPool.Get(PassName + " ENDCAM");
            try
            {
                var cameraTarget = cam.targetTexture != null
                    ? new RenderTargetIdentifier(cam.targetTexture)
                    : new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
                if (!QueueNativeComposite(cmd, cam, cameraTarget, cam.pixelWidth, cam.pixelHeight))
                    return;
                // Never Graphics.ExecuteCommandBuffer here; that re-enters URP.
                context.ExecuteCommandBuffer(cmd);
                context.Submit();
            }
            finally
            {
                cmd.Clear();
                CommandBufferPool.Release(cmd);
            }
        }

        // One renderer for both camera routes. In RenderGraph this only
        // records commands, leaving scheduling and submission to URP.
        public static bool QueueNativeComposite(CommandBuffer cmd, Camera cam, RenderTargetIdentifier output, int width, int height,
            bool intermediate = false, RenderTargetIdentifier? sceneDepth = null)
        {
            if (cam == null || (ForceDrawOutline && OutlineDiagMode == 3))
                return false;
            var items = GetCachedDrawItems();
            var composite = items.Count > 0 ? GetFullscreenCompositeMaterial() : null;
            if (composite == null)
                return false;
            // Both camera target types render this pass into a private RT.
            // Use RT-oriented GPU matrices and composite matching integer
            // pixels. URP's final resolve owns any target-dependent Y flip.

            SuppressUrpForForceDrawRenderers();
            MaybeLogPassDiagnostics(items, cam);
            RecoveredPrismShaderGlobals.Bind(cmd);
            CastCharSelfShadow(cmd, cam, items);

            // Keep the native face, teeth, mouth and outline on one private
            // stencil. Only the SOS MV copies the finished character depth
            // to the scene so the following original spot particles can test it.
            var format = cam.allowHDR ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default;
            cmd.GetTemporaryRT(CharacterCompositeRt, Mathf.Max(1, width), Mathf.Max(1, height),
                24, FilterMode.Bilinear, format, RenderTextureReadWrite.Default, 1, true);
            cmd.SetRenderTarget(CharacterCompositeRt);
            cmd.ClearRenderTarget(true, true, Color.clear);
            _forceDrawBodyCull = CullMode.Off;
            _forceDrawUsesDepthStencil = true;
            try
            {
                var view = cam.worldToCameraMatrix;
                var projection = GetForceDrawProjection(cam);
                if (intermediate)
                    RenderingUtils.SetViewAndProjectionMatrices(cmd, view,
                        GL.GetGPUProjectionMatrix(projection, renderIntoTexture: true), setInverseMatrices: true);
                else
                    cmd.SetViewProjectionMatrices(view, projection);
                BindMainLight(cmd);
                var head = CharacterLoader.Instance?.CurrentHead;
                var follower = head != null ? head.GetComponent<PrismFaceRigFollower>() : null;
                _faceCardDepthBiasScale = follower != null
                    ? Mathf.Clamp01(Vector3.Dot(follower.FaceForward, -cam.transform.forward)) : 1f;
                DrawForceItemList(cmd, items, colorPassOnly: true);
            }
            finally
            {
                _forceDrawUsesDepthStencil = false;
            }
            if (sceneDepth.HasValue)
            {
                cmd.SetGlobalTexture(CharacterCompositeDepth, new RenderTargetIdentifier(CharacterCompositeRt), RenderTextureSubElement.Depth);
                cmd.SetRenderTarget(output, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store,
                    sceneDepth.Value, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                cmd.DrawProcedural(Matrix4x4.identity, composite, 2, MeshTopology.Triangles, 3, 1);
            }
            else if (intermediate)
            {
                cmd.SetRenderTarget(output);
                cmd.DrawProcedural(Matrix4x4.identity, composite, 1, MeshTopology.Triangles, 3, 1);
            }
            else
            {
                cmd.SetRenderTarget(output);
                cmd.Blit(CharacterCompositeRt, output, composite, 0);
            }
            cmd.ReleaseTemporaryRT(CharacterCompositeRt);
            return true;
        }

        /// <summary>
        /// Ortho depth cast for all force-draw SMR/MeshRenderer bounds (game volume defaults).
        /// </summary>
        private static void CastCharSelfShadow(CommandBuffer cmd, Camera cam, List<DrawItem> items)
        {
            if (cmd == null || cam == null || items == null || items.Count == 0)
                return;

            var has = false;
            var bounds = new Bounds(Vector3.zero, Vector3.one);
            for (var i = 0; i < items.Count; i++)
            {
                var r = items[i].Renderer;
                if (r == null) continue;
                PrismCharSelfShadow.Encapsulate(ref bounds, has, r, out has);
            }
            if (!has)
            {
                PrismCharSelfShadow.BindUnshadowed(cmd);
                return;
            }

            // Unique renderers for caster draws (avoid multi-pass body redraws in shadow map).
            var seen = new HashSet<(int, int)>();
            PrismCharSelfShadow.RenderAndBind(cmd, cam, bounds, (c, casterMat) =>
            {
                if (casterMat == null) return;
                for (var i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    var r = item.Renderer;
                    if (r == null) continue;
                    if (!item.IsColorPass || !seen.Add((r.GetInstanceID(), item.Submesh))) continue;
                    var native = item.Material;
                    var casterPass = native != null ? native.FindPass("PRISMSELFSHADOWCASTER") : -1;
                    // Match the game's shader-tag selection. Do not cast opaque
                    // silhouettes for masks/eyes which have no native caster pass.
                    if (casterPass < 0) continue;

                    if (r is SkinnedMeshRenderer smr)
                    {
                        var mesh = GetOrBakeMesh(smr);
                        if (mesh == null || mesh.vertexCount == 0) continue;
                        var matrix = GetBakeDrawMatrix(smr);
                        c.DrawMesh(mesh, matrix, native, item.Submesh, casterPass);
                    }
                    else if (r is MeshRenderer)
                    {
                        var filter = r.GetComponent<MeshFilter>();
                        if (filter == null || filter.sharedMesh == null) continue;
                        var mesh = filter.sharedMesh;
                        c.DrawMesh(mesh, r.localToWorldMatrix, native, item.Submesh, casterPass);
                    }
                }
            });
        }

        // Compatibility wrapper (obsolete path / tests).
        public static void ExecuteEndCameraOverlay(Camera cam)
        {
            // No safe SRC available — skip rather than Graphics.ExecuteCommandBuffer.
            if (cam == null) return;
            GetCachedDrawItems();
            MaybeLogPassDiagnostics(CachedItems, cam);
        }

        private sealed class DrawItem
        {
            public int Sequence;
            public Renderer Renderer;
            public Material Material;
            public int Submesh;
            public int Pass;
            public bool IsColorPass;
            public DrawItem Outline;
        }

        private sealed class PassData
        {
            public TextureHandle Color;
            public TextureHandle Depth;
            public List<DrawItem> Items;
            public bool SolidFallback;
            public Matrix4x4 ViewMatrix;
            public Matrix4x4 ProjMatrix;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            try
            {
                if (!frameData.Contains<UniversalResourceData>() ||
                    !frameData.Contains<UniversalCameraData>())
                    return;

                var resourceData = frameData.Get<UniversalResourceData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                var cam = cameraData.camera;

                if (cam == null || cam.cameraType != CameraType.Game)
                    return;

                // Prefer activeColor — samples/docs draw into this after transparents.
                var color = resourceData.activeColorTexture.IsValid()
                    ? resourceData.activeColorTexture
                    : resourceData.cameraColor;
                var depth = resourceData.activeDepthTexture.IsValid()
                    ? resourceData.activeDepthTexture
                    : resourceData.cameraDepth;

                if (!color.IsValid())
                    return;

                var items = GetCachedDrawItems();
                if (items.Count == 0)
                    return;

                MaybeLogPassDiagnostics(items, cam);

                // Safe matrices only (no cameraData.GetGPUProjectionMatrix → NRE).
                var view = cam.worldToCameraMatrix;
                var proj = GetForceDrawProjection(cam);

                using (var builder = renderGraph.AddRasterRenderPass<PassData>(PassName, out var passData))
                {
                    // Attachments replace manual SetRenderTarget — required for RG visibility.
                    builder.SetRenderAttachment(color, 0, AccessFlags.Write);
                    if (depth.IsValid())
                        builder.SetRenderAttachmentDepth(depth, AccessFlags.ReadWrite);

                    builder.AllowPassCulling(false);
                    builder.AllowGlobalStateModification(true);

                    passData.Color = color;
                    passData.Depth = depth;
                    passData.Items = items;
                    passData.SolidFallback = DrawSolidFallbackFirst;
                    passData.ViewMatrix = view;
                    passData.ProjMatrix = proj;

                    builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                    {
                        var cmd = context.cmd;
                        RecoveredPrismShaderGlobals.Bind(cmd);
                        BindMainLight(cmd);

                        cmd.SetViewProjectionMatrices(data.ViewMatrix, data.ProjMatrix);
                        // This opt-in fallback must use depth-tested material state. Without
                        // it the game materials are forced to ZTest Always/ZWrite Off, so the
                        // last hair/head draw covers the face and skin regardless of depth.
                        var priorDepthStencil = _forceDrawUsesDepthStencil;
                        var priorCull = _forceDrawBodyCull;
                        _forceDrawUsesDepthStencil = true;
                        _forceDrawBodyCull = CullMode.Off;
                        try
                        {
                            DrawForceItemList(cmd, data.Items, colorPassOnly: true, data.SolidFallback);
                        }
                        finally
                        {
                            _forceDrawUsesDepthStencil = priorDepthStencil;
                            _forceDrawBodyCull = priorCull;
                            RestoreBodyStateAfterOutline(data.Items);
                        }
                        // RG path: screen outline needs CommandBuffer.Blit — skip (endCamera is primary).
                    });
                }
            }
            catch (System.Exception ex)
            {
                if (!_loggedPassTags)
                {
                    _loggedPassTags = true;
                    Debug.LogWarning("[RecoveredPrism] RecordRenderGraph aborted: " + ex.Message);
                }
            }
        }

        [System.Obsolete]
        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            if (!CharacterLoader.UseOriginalGameShaders)
                return;

            if (renderingData.cameraData.camera == null ||
                renderingData.cameraData.camera.cameraType != CameraType.Game)
                return;

            var items = GetCachedDrawItems();
            if (items.Count == 0)
                return;

            MaybeLogPassDiagnostics(items, renderingData.cameraData.camera);

            var cmd = CommandBufferPool.Get(PassName);
            RecoveredPrismShaderGlobals.Bind(cmd);
            BindMainLight(cmd);
            var cam = renderingData.cameraData.camera;
            cmd.SetViewProjectionMatrices(
                cam.worldToCameraMatrix,
                GetForceDrawProjection(cam));
            DrawForceItemList(cmd, items, colorPassOnly: true);

            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }

        private static void DrawForceItemList(CommandBuffer cmd, List<DrawItem> items, bool colorPassOnly)
        {
            if (PrismSdPreview.RenderRoot != null)
            {
                foreach (var item in items)
                {
                    if (!item.IsColorPass || item.Renderer == null || !item.Renderer.enabled ||
                        !item.Renderer.gameObject.activeInHierarchy)
                        continue;
                    // Fill the contour behind its own surface. A late, depth-writing
                    // shell can leave dark fragments over cloth and facial cards.
                    if (ForceDrawOutline && item.Outline != null)
                        TryDrawCharacterOutline(cmd, item.Outline);
                    DrawForceItem(cmd, item);
                }
                return;
            }
            _eyeStencilReady = false;
            var eyeMasksSubmitted = false;
            var mode = OutlineDiagMode;
            var shellDrawn = 0;
            var bodyDrawn = 0;

            // Mode 3: prove whether force-draw is the only pixel source.
            if (ForceDrawOutline && mode == 3)
            {
                if (Time.unscaledTime - _lastShellLogTime > 3f)
                {
                    _lastShellLogTime = Time.unscaledTime;
                    Debug.Log("[RecoveredPrism] " + Marker + " diagMode=3 SKIP all force-draw" +
                              " expect: invisible character if force-draw is sole source");
                }
                return;
            }

            // Native outlines test against the completed character depth.
            if (mode == 0 && PreferNativeAnim2D3DBody)
            {
                var hairProjections = GetHairProjections(items);
                // In Home, draw each character outline immediately before its
                // surface. The surface owns depth and covers the shell where
                // the two overlap, leaving the exposed contour visible.
                var pairHomeOutlines = CharacterLoader.Instance?.IsHomeMvPreview == true;
                foreach (var item in items)
                {
                    if (!ShouldDrawItem(item, true) || IsMouthDetail(item)) continue;
                    if (!eyeMasksSubmitted && IsEyeBridge(item.Material))
                    {
                        eyeMasksSubmitted = true;
                        _eyeStencilReady = _forceDrawUsesDepthStencil && DrawEyeStencilMasks(cmd);
                    }
                    SanitizeMaterialOnce(item.Material);
                    ApplyBodyDrawState(item.Material);
                    SetHairProjectionStencil(item, hairProjections != null);
                    if (ForceDrawOutline && item.Outline != null && (pairHomeOutlines || OutlineBeforeSurface(item)))
                        TryDrawCharacterOutline(cmd, item.Outline, writeDepth: false);
                    DrawForceItem(cmd, item);
                }
                // The stencil-gated cavity must follow opaque depth, but sit
                // below independently drawn lips, teeth and tongue.
                DrawNativeMouthInterior(cmd);
                foreach (var item in items)
                {
                    if (!ShouldDrawItem(item, true) || !IsMouthDetail(item)) continue;
                    SanitizeMaterialOnce(item.Material);
                    ApplyBodyDrawState(item.Material);
                    if (ForceDrawOutline && pairHomeOutlines && item.Outline != null)
                        TryDrawCharacterOutline(cmd, item.Outline, writeDepth: false);
                    DrawForceItem(cmd, item);
                }
                if (ForceDrawOutline && !pairHomeOutlines)
                {
                    foreach (var item in items)
                        if (ShouldDrawItem(item, false) && !OutlineBeforeSurface(item))
                            TryDrawCharacterOutline(cmd, item, writeDepth: _forceDrawUsesDepthStencil);
                }
                if (hairProjections != null)
                {
                    foreach (var slot in hairProjections)
                        if (slot.IsVisible &&
                            GetOrBakeMesh(slot.Hair) is { vertexCount: > 0 } mesh && slot.Submesh < mesh.subMeshCount)
                            cmd.DrawMesh(mesh, GetBakeDrawMatrix(slot.Hair), slot.Material, slot.Submesh, 0);
                }
                return;
            }

            // Legacy diagnostic mode only.
            // Path A: prefer native FORWARD_OUTLINE from inventory; CPU ViewerOutline only if none drew.
            // v78: CameraTarget cannot safely clear or replace its depth attachment
            // at endCamera on this player. Composite opaque groups back-to-front by
            // semantic hierarchy so Hair can no longer be the final full-face layer.
            if (ForceDrawOutline && mode == 0)
            {
                var nativeOutline = 0;
                if (PreferNativeAnim2D3DBody)
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        // Outline items are IsColorPass=false — do NOT use colorPassOnly filter.
                        if (item.IsColorPass)
                            continue;
                        if (!ShouldDrawItem(item, colorPassOnly: false))
                            continue;
                        if (TryDrawCharacterOutline(cmd, item))
                            nativeOutline++;
                    }
                }

                if (nativeOutline == 0)
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        if (!ShouldDrawItem(item, colorPassOnly) || !item.IsColorPass)
                            continue;
                        if (TryDrawExpandShell(cmd, item))
                            shellDrawn++;
                    }
                }
                else
                {
                    shellDrawn = nativeOutline;
                }

                for (var priority = 0; priority <= 2; priority++)
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        if (!ShouldDrawItem(item, colorPassOnly) || !item.IsColorPass)
                            continue;
                        if (GetOrderedCompositePriority(item) != priority)
                            continue;
                        if (!eyeMasksSubmitted && IsEyeBridge(item.Material))
                        {
                            eyeMasksSubmitted = true;
                            _eyeStencilReady = _forceDrawUsesDepthStencil && DrawEyeStencilMasks(cmd);
                        }
                        SanitizeMaterialOnce(item.Material);
                        ApplyBodyDrawState(item.Material);
                        // Path A: native CharacterOutline/Hair when PreferNative; else Prism bridge.
                        DrawMainTexProbeOrSolid(cmd, item);
                        bodyDrawn++;
                    }
                }
            }
            else
            {
                for (var i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (!ShouldDrawItem(item, colorPassOnly))
                        continue;
                    if (!item.IsColorPass)
                        continue;

                    if (!eyeMasksSubmitted && IsEyeBridge(item.Material))
                    {
                        eyeMasksSubmitted = true;
                        _eyeStencilReady = _forceDrawUsesDepthStencil && DrawEyeStencilMasks(cmd);
                    }

                    SanitizeMaterialOnce(item.Material);
                    ApplyBodyDrawState(item.Material);

                    if (!ForceDrawOutline)
                    {
                        if (DrawMainTexProbe || DrawSolidFallbackFirst)
                            DrawMainTexProbeOrSolid(cmd, item);
                        DrawForceItem(cmd, item);
                        bodyDrawn++;
                        continue;
                    }

                    switch (mode)
                    {
                        case 1: // inflate bake ×2, single body draw
                            if (TryDrawBakeMutatedBody(cmd, item, inflateFromCenter: 2f, zeroVerts: false))
                                bodyDrawn++;
                            break;
                        case 2: // zero verts
                            if (TryDrawBakeMutatedBody(cmd, item, inflateFromCenter: 1f, zeroVerts: true))
                                bodyDrawn++;
                            break;
                        case 4: // matrix scale only
                            if (TryDrawScaledBody(cmd, item, OutlineScale))
                                bodyDrawn++;
                            break;
                        default:
                            if (DrawMainTexProbe || DrawSolidFallbackFirst)
                                DrawMainTexProbeOrSolid(cmd, item);
                            DrawForceItem(cmd, item);
                            bodyDrawn++;
                            break;
                    }
                }
            }

            if (ForceDrawOutline && Time.unscaledTime - _lastShellLogTime > 3f)
            {
                _lastShellLogTime = Time.unscaledTime;
                Debug.Log("[RecoveredPrism] " + Marker +
                          " diagMode=" + mode +
                          " shell=" + shellDrawn +
                          " body=" + bodyDrawn +
                          " (0=body+shellAfter 1=inflate×2 2=zeroVerts 3=skip 4=matrix×2)");
            }
        }

        private static void DrawForceItemList(
            RasterCommandBuffer cmd, List<DrawItem> items, bool colorPassOnly, bool solidFallback)
        {
            _eyeStencilReady = false;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (PrismSdPreview.UsesAuthoredMaterial(item.Material))
                {
                    if (item.IsColorPass && item.Renderer != null && item.Renderer.enabled &&
                        item.Renderer.gameObject.activeInHierarchy)
                        DrawForceItem(cmd, item);
                    continue;
                }
                if (!ShouldDrawItem(item, colorPassOnly))
                    continue;

                if (!item.IsColorPass)
                    continue;

                SanitizeMaterialOnce(item.Material);
                    ApplyBodyDrawState(item.Material);

                if (DrawMainTexProbe || solidFallback)
                    DrawMainTexProbeOrSolid(cmd, item);

                DrawForceItem(cmd, item);
            }
        }

        /// <summary>
        /// Exact body DrawMesh path, but local scale on the object matrix. No MPB, no second draw.
        /// </summary>
        private static bool TryDrawScaledBody(CommandBuffer cmd, DrawItem item, float scale)
        {
            if (cmd == null || item == null || item.Material == null)
                return false;
            if (!TryGetForceDrawMesh(item, out var mesh, out var matrix, out var sub))
                return false;

            var s = Mathf.Max(0.01f, scale);
            var shellMatrix = matrix * Matrix4x4.Scale(new Vector3(s, s, s));
            var submesh = sub >= 0 && sub < mesh.subMeshCount ? sub : 0;
            cmd.DrawMesh(mesh, shellMatrix, item.Material, submesh, item.Pass);
            return true;
        }

        /// <summary>
        /// Mutate a temp copy of bake verts (inflate from center or zero). Shared mat, same matrix.
        /// Proves whether mesh vertex buffer drives the visible silhouette.
        /// </summary>
        private static bool TryDrawBakeMutatedBody(
            CommandBuffer cmd, DrawItem item, float inflateFromCenter, bool zeroVerts)
        {
            if (cmd == null || item == null || item.Material == null)
                return false;
            if (!TryGetForceDrawMesh(item, out var mesh, out var matrix, out var sub))
                return false;
            if (!mesh.isReadable)
                return false;

            var key = mesh.GetInstanceID() ^ (zeroVerts ? 0x5a5a : 0x1111);
            if (!ExpandedMeshes.TryGetValue(key, out var copy) || copy == null)
            {
                copy = new Mesh
                {
                    name = zeroVerts ? "PrismZeroVerts" : "PrismInflateBody",
                    hideFlags = HideFlags.HideAndDontSave
                };
                ExpandedMeshes[key] = copy;
            }

            // Rebuild when source rebaked (vertex count change) or first time.
            ExpandSourceVerts.TryGetValue(key, out var last);
            if (copy.vertexCount != mesh.vertexCount || last != mesh.vertexCount)
            {
                try
                {
                    var verts = mesh.vertices;
                    if (verts == null || verts.Length == 0)
                        return false;
                    if (zeroVerts)
                    {
                        for (var i = 0; i < verts.Length; i++)
                            verts[i] = Vector3.zero;
                    }
                    else
                    {
                        var c = mesh.bounds.center;
                        var s = Mathf.Max(0.01f, inflateFromCenter);
                        for (var i = 0; i < verts.Length; i++)
                            verts[i] = c + (verts[i] - c) * s;
                    }

                    copy.Clear();
                    copy.indexFormat = mesh.indexFormat;
                    copy.vertices = verts;
                    if (mesh.normals != null && mesh.normals.Length == verts.Length)
                        copy.normals = mesh.normals;
                    TryCopyMeshChannel(mesh, copy, verts.Length);
                    copy.subMeshCount = mesh.subMeshCount;
                    for (var sIdx = 0; sIdx < mesh.subMeshCount; sIdx++)
                        copy.SetIndices(mesh.GetIndices(sIdx), mesh.GetTopology(sIdx), sIdx, true);
                    copy.RecalculateBounds();
                    ExpandSourceVerts[key] = mesh.vertexCount;
                }
                catch (System.Exception ex)
                {
                    Debug.LogWarning("[RecoveredPrism] bake mutate failed: " + ex.Message);
                    return false;
                }
            }

            var submesh = sub >= 0 && sub < copy.subMeshCount ? sub : 0;
            cmd.DrawMesh(copy, matrix, item.Material, submesh, item.Pass);
            return true;
        }

        /// <summary>
        /// CPU camera projection for CommandBuffer.SetViewProjectionMatrices.
        /// Do not pass an already GPU-adjusted/reversed-Z matrix to this API.
        /// GPU projection is still needed when setting shader matrices directly;
        /// that is a separate contract (e.g. custom self-shadow shader globals).
        /// </summary>
        private static Matrix4x4 GetForceDrawProjection(Camera cam)
        {
            if (cam == null)
                return Matrix4x4.identity;
            return cam.projectionMatrix;
        }

        /// <summary>
        /// Write mesh depth only (ColorMask 0). Required so shell LEqual can form a rim.
        /// </summary>
        private static bool TryDrawDepthOnly(CommandBuffer cmd, DrawItem item)
        {
            if (cmd == null || item == null)
                return false;
            if (!TryGetForceDrawMesh(item, out var mesh, out var matrix, out var sub))
                return false;
            var depthMat = GetDepthOnlyMaterial();
            if (depthMat == null)
                return false;
            var submesh = sub >= 0 && sub < mesh.subMeshCount ? sub : 0;
            cmd.DrawMesh(mesh, matrix, depthMat, submesh, 0);
            return true;
        }

        private static Material GetDepthOnlyMaterial()
        {
            if (_depthOnlyMat != null)
                return _depthOnlyMat;

            var template = Resources.Load<Material>("PrismViewerDepthOnly");
            if (template != null && template.shader != null &&
                template.shader.name == "Prism/ViewerDepthOnly")
            {
                _depthOnlyMat = new Material(template)
                {
                    name = "PrismFD_DepthOnly",
                    hideFlags = HideFlags.HideAndDontSave
                };
                return _depthOnlyMat;
            }

            var shader = Shader.Find("Prism/ViewerDepthOnly");
            if (shader == null)
                return null;
            _depthOnlyMat = new Material(shader)
            {
                name = "PrismFD_DepthOnly",
                hideFlags = HideFlags.HideAndDontSave
            };
            return _depthOnlyMat;
        }

        /// <summary>
        /// CPU radial-expand shell + ViewerOutline solid fill (shell first → body covers → rim).
        /// Radial from center: does not depend on bake normal direction (avoids inward "反面" shell).
        /// </summary>
        private static bool TryDrawExpandShell(CommandBuffer cmd, DrawItem item)
        {
            if (cmd == null || item == null || item.Material == null)
                return false;
            if (!TryGetForceDrawMesh(item, out var mesh, out var matrix, out var sub))
                return false;

            // Never fall back to solid unlit shell — that paints a magenta blob.
            var shellMat = GetViewerOutlineShellMaterial();
            if (shellMat == null)
                return false;

            if (shellMat.HasProperty("_OutlineColor"))
                shellMat.SetColor("_OutlineColor", OutlineShellColor);
            if (shellMat.HasProperty("_Color"))
                shellMat.SetColor("_Color", OutlineShellColor);

            // Prefer CPU radial expand (readable bake). Shader width only as fallback push.
            // Mode 0 draws shell BEFORE body so body covers the fill and leaves the rim.
            var key = mesh.GetInstanceID() ^ (ExpandCacheVersion * 397);
            var expanded = GetOrBuildExpandedMesh(key, mesh);
            Mesh drawMesh;
            if (expanded != null)
            {
                drawMesh = expanded;
                // CPU already expanded — no extra object-space normal push.
                if (shellMat.HasProperty("_OutlineWidth"))
                    shellMat.SetFloat("_OutlineWidth", 0f);
            }
            else
            {
                drawMesh = mesh;
                if (shellMat.HasProperty("_OutlineWidth"))
                    shellMat.SetFloat("_OutlineWidth", 0.03f);
            }

            var submesh = sub >= 0 && sub < drawMesh.subMeshCount ? sub : 0;
            cmd.DrawMesh(drawMesh, matrix, shellMat, submesh, 0);
            return true;
        }

        private static Material GetViewerOutlineShellMaterial()
        {
            if (_viewerOutlineShellMat != null)
                return _viewerOutlineShellMat;

            var template = PrismShaderBootstrap.ViewerOutlineTemplate;
            if (template != null)
            {
                _viewerOutlineShellMat = new Material(template)
                {
                    name = "PrismFD_ViewerOutlineShell",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
            else
            {
                var shader = PrismShaderBootstrap.ViewerOutlineShader;
                if (shader == null)
                    shader = Shader.Find("Prism/ViewerOutline");
                if (shader == null)
                    return null;
                _viewerOutlineShellMat = new Material(shader)
                {
                    name = "PrismFD_ViewerOutlineShell",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }

            if (_viewerOutlineShellMat.HasProperty("_OutlineColor"))
                _viewerOutlineShellMat.SetColor("_OutlineColor", OutlineShellColor);
            if (_viewerOutlineShellMat.HasProperty("_Color"))
                _viewerOutlineShellMat.SetColor("_Color", OutlineShellColor);
            if (_viewerOutlineShellMat.HasProperty("_OutlineWidth"))
                _viewerOutlineShellMat.SetFloat("_OutlineWidth", 0.05f);
            return _viewerOutlineShellMat;
        }

        private static Material GetSolidMagentaShellMaterial()
        {
            if (_solidMagentaShellMat != null)
                return _solidMagentaShellMat;

            var template = PrismShaderBootstrap.ViewerUnlitTemplate;
            Shader shader = null;
            if (template != null && template.shader != null)
                shader = template.shader;
            if (shader == null)
                shader = PrismShaderBootstrap.ViewerUnlitShader;
            if (shader == null)
                shader = Shader.Find("Prism/ViewerUnlit");
            if (shader == null)
                shader = Shader.Find("Unlit/Color");
            if (shader == null)
                return null;

            _solidMagentaShellMat = new Material(shader)
            {
                name = "PrismFD_SolidMagentaShell",
                hideFlags = HideFlags.HideAndDontSave,
                color = OutlineShellColor
            };
            if (_solidMagentaShellMat.HasProperty("_Color"))
                _solidMagentaShellMat.SetColor("_Color", OutlineShellColor);
            if (_solidMagentaShellMat.HasProperty("_BaseColor"))
                _solidMagentaShellMat.SetColor("_BaseColor", OutlineShellColor);
            if (_solidMagentaShellMat.HasProperty("_MainTex"))
                _solidMagentaShellMat.SetTexture("_MainTex", Texture2D.whiteTexture);
            return _solidMagentaShellMat;
        }

        /// <summary>
        /// Same mesh as body, SHARED body material + MPB tint, local scale.
        /// Kept for later once single-draw scale is proven.
        /// </summary>
        private static bool TryDrawScaleShell(CommandBuffer cmd, DrawItem item)
        {
            if (cmd == null || item == null || item.Material == null)
                return false;
            if (!TryGetForceDrawMesh(item, out var mesh, out var matrix, out var sub))
                return false;

            var mat = item.Material;
            var mpb = GetShellPropertyBlock();
            var scale = Matrix4x4.Scale(new Vector3(OutlineScale, OutlineScale, OutlineScale));
            var shellMatrix = matrix * scale;
            var submesh = sub >= 0 && sub < mesh.subMeshCount ? sub : 0;
            cmd.DrawMesh(mesh, shellMatrix, mat, submesh, item.Pass, mpb);
            return true;
        }

        /// <summary>
        /// Magenta + white albedo via MPB only. Does not mutate shared material.
        /// </summary>
        private static MaterialPropertyBlock GetShellPropertyBlock()
        {
            if (_shellMpb == null)
                _shellMpb = new MaterialPropertyBlock();
            _shellMpb.Clear();
            _shellMpb.SetColor("_Color", OutlineShellColor);
            _shellMpb.SetColor("_BaseColor", OutlineShellColor);
            _shellMpb.SetTexture("_MainTex", Texture2D.whiteTexture);
            _shellMpb.SetTexture("_BaseTex", Texture2D.whiteTexture);
            _shellMpb.SetTexture("_BaseMap", Texture2D.whiteTexture);
            // Prefer shell not fighting body depth write when both draw.
            _shellMpb.SetFloat("_ZWrite", 0f);
            return _shellMpb;
        }

        private static bool ShouldDrawItem(DrawItem item, bool colorPassOnly)
        {
            if (item.Renderer == null || item.Material == null)
                return false;
            if (item.Renderer.gameObject == null || !item.Renderer.gameObject.activeInHierarchy)
                return false;
            // Control surfaces and the stencil-gated cavity have a dedicated
            // path, so neither can enter the ordinary body depth/color pass.
            if (IsMouthMaskOrCavitySurface(item.Renderer, item.Material))
                return false;
            if (colorPassOnly)
                return item.IsColorPass;
            return !item.IsColorPass;
        }

        /// <summary>
        /// Facial control surfaces / stencil readers with a separate pass.
        /// </summary>
        private static bool IsMouthMaskOrCavitySurface(Renderer renderer, Material material)
        {
            var shaderName = material != null && material.shader != null
                ? material.shader.name ?? ""
                : "";
            if (shaderName.IndexOf("MaskedRigid", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                shaderName.IndexOf("MaskTexture", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            var key = ((renderer != null ? renderer.name : "") + " " +
                       (material != null ? material.name : "")).ToLowerInvariant();
            return key.Contains("mouth_hole") ||
                   key.Contains("eye_hole") ||
                   key.Contains("holemouth") ||
                   key.Contains("holeeye") ||
                   key.Contains("mouth_inner") ||
                   key.Contains("m_mouth_inner");
        }

        private static int GetOrderedCompositePriority(DrawItem item)
        {
            if (item == null || item.Renderer == null)
                return 0;

            var loader = CharacterLoader.Instance;
            var t = item.Renderer.transform;
            var shaderName = item.Material != null && item.Material.shader != null
                ? item.Material.shader.name
                : "";
            var rendererName = item.Renderer.name ?? "";
            if (rendererName.IndexOf(
                    "frontHair",
                    System.StringComparison.OrdinalIgnoreCase) >= 0)
                return 3;
            if (shaderName.IndexOf(
                    "Anim2D3D/Hair",
                    System.StringComparison.OrdinalIgnoreCase) >= 0)
                return 0;
            if (loader != null && loader.CurrentHair != null &&
                (t == loader.CurrentHair.transform || t.IsChildOf(loader.CurrentHair.transform)))
                return 0;

            // In the raw prefab eyes precede face_close in sibling order. The
            // game resolves that with its stencil/depth chain; a stable
            // force-draw pass must explicitly draw the opaque facial surface
            // first and then the eye/line overlays, otherwise face_close erases
            // both irises even when EyeLClose is zero.
            // mouth_inner / holes are submitted separately from this inventory.
            var detailName = rendererName.ToLowerInvariant();
            if (detailName.Contains("eyesclera") ||
                detailName.Contains("eyebrow") ||
                detailName.Contains("eyelash") ||
                detailName.Contains("faceline") ||
                detailName.Contains("mouthline") ||
                detailName == "teeth" ||
                detailName == "tongue")
                return 2;

            return 1;
        }

        // v29: post-body ghost/scale abandoned (0px). Shell is interleaved shell-first in DrawForceItemList.

        private static Material GetFullscreenTintMaterial()
        {
            if (_fullscreenTintMaterial != null)
                return _fullscreenTintMaterial;

            var template = PrismShaderBootstrap.FullscreenTintTemplate;
            if (template != null)
            {
                _fullscreenTintMaterial = new Material(template)
                {
                    name = "PrismFullscreenTint_Runtime",
                    hideFlags = HideFlags.HideAndDontSave
                };
                return _fullscreenTintMaterial;
            }

            var shader = PrismShaderBootstrap.FullscreenTintShader;
            if (shader == null)
                shader = Shader.Find("Prism/FullscreenTint");
            if (shader == null)
                return null;

            _fullscreenTintMaterial = new Material(shader)
            {
                name = "PrismFullscreenTint_Runtime",
                hideFlags = HideFlags.HideAndDontSave
            };
            return _fullscreenTintMaterial;
        }

        private static Material GetFullscreenCompositeMaterial()
        {
            if (_fullscreenCompositeMaterial != null)
                return _fullscreenCompositeMaterial;

            var template = PrismShaderBootstrap.FullscreenTintTemplate;
            if (template == null || template.shader == null)
                return null;

            _fullscreenCompositeMaterial = new Material(template)
            {
                name = "PrismFullscreenComposite_Runtime",
                hideFlags = HideFlags.HideAndDontSave,
                enableInstancing = false
            };
            if (_fullscreenCompositeMaterial.HasProperty("_Color"))
                _fullscreenCompositeMaterial.SetColor("_Color", Color.white);
            if (_fullscreenCompositeMaterial.HasProperty("_UseMainTex"))
                _fullscreenCompositeMaterial.SetFloat("_UseMainTex", 1f);
            return _fullscreenCompositeMaterial;
        }

        private static Mesh GetFullscreenNdcQuad()
        {
            if (_fullscreenNdcQuad != null)
                return _fullscreenNdcQuad;

            _fullscreenNdcQuad = new Mesh
            {
                name = "PrismFullscreenNdcQuad",
                hideFlags = HideFlags.HideAndDontSave
            };
            _fullscreenNdcQuad.vertices = new[]
            {
                new Vector3(-1f, -1f, 0f),
                new Vector3(1f, -1f, 0f),
                new Vector3(1f, 1f, 0f),
                new Vector3(-1f, 1f, 0f),
            };
            _fullscreenNdcQuad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            _fullscreenNdcQuad.UploadMeshData(false);
            return _fullscreenNdcQuad;
        }

        private static Material GetOrCreateOutlineMaterial(Material source)
        {
            if (source == null)
                return null;

            var id = source.GetInstanceID();
            if (OutlineMaterialClones.TryGetValue(id, out var clone) && clone != null)
                return clone;

            clone = new Material(source)
            {
                name = source.name + " (PrismScaleShell)",
                hideFlags = HideFlags.HideAndDontSave
            };
            OutlineMaterialClones[id] = clone;
            return clone;
        }

        private static void ApplyExpandShellDrawState(Material material)
        {
            if (material == null)
                return;

            if (material.HasProperty("_ZTest"))
                material.SetFloat("_ZTest", (float)CompareFunction.Always);
            if (material.HasProperty("_ZWrite"))
                material.SetFloat("_ZWrite", 0f);
            if (material.HasProperty("_Cull"))
                material.SetFloat("_Cull", (float)CullMode.Off);
            if (material.HasProperty("_StencilComp"))
                material.SetFloat("_StencilComp", (float)CompareFunction.Always);
            if (material.HasProperty("_OutlineStencilComp"))
                material.SetFloat("_OutlineStencilComp", (float)CompareFunction.Always);

            if (material.HasProperty("_UseAlphaClip"))
                material.SetFloat("_UseAlphaClip", 0f);
            if (material.HasProperty("_AlphaCutoff"))
                material.SetFloat("_AlphaCutoff", 0f);
            if (material.HasProperty("_Cutoff"))
                material.SetFloat("_Cutoff", 0f);

            if (material.HasProperty("_Color"))
                material.SetColor("_Color", OutlineShellColor);
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", OutlineShellColor);
            if (material.HasProperty("_MainTex"))
                material.SetTexture("_MainTex", Texture2D.whiteTexture);
            if (material.HasProperty("_BaseTex"))
                material.SetTexture("_BaseTex", Texture2D.whiteTexture);
            if (material.HasProperty("_BaseMap"))
                material.SetTexture("_BaseMap", Texture2D.whiteTexture);
        }

        /// <summary>
        /// CPU radial expand from bounds center — ONLY when source.isReadable (BakeMesh).
        /// Never touch non-readable AB meshes. Radial avoids inverted bake normals (inward shell).
        /// </summary>
        private static Mesh GetOrBuildExpandedMesh(int key, Mesh source)
        {
            if (source == null || source.vertexCount == 0)
                return null;
            if (ExpandSkipKeys.Contains(key))
                return null;
            // Critical: MeshRenderer AB meshes log Error spam if we touch .vertices without this.
            if (!source.isReadable)
            {
                ExpandSkipKeys.Add(key);
                return null;
            }

            if (!ExpandedMeshes.TryGetValue(key, out var shell) || shell == null)
            {
                shell = new Mesh
                {
                    name = "PrismExpandShell_" + key,
                    hideFlags = HideFlags.HideAndDontSave
                };
                ExpandedMeshes[key] = shell;
            }

            ExpandSourceVerts.TryGetValue(key, out var lastVerts);
            if (shell.vertexCount == source.vertexCount && lastVerts == source.vertexCount)
                return shell;

            try
            {
                var verts = source.vertices;
                if (verts == null || verts.Length == 0)
                {
                    ExpandSkipKeys.Add(key);
                    return null;
                }

                var expand = Mathf.Clamp(
                    source.bounds.extents.magnitude * ExpandBoundsFactor,
                    ExpandMin,
                    ExpandMax);
                var center = source.bounds.center;

                // Radial inflate: always outward from bounds center (independent of normal winding).
                for (var i = 0; i < verts.Length; i++)
                {
                    var d = verts[i] - center;
                    var len = d.magnitude;
                    if (len > 1e-5f)
                        verts[i] = center + d * ((len + expand) / len);
                    else
                        verts[i] = center + Vector3.up * expand;
                }

                shell.Clear();
                shell.indexFormat = source.indexFormat;
                shell.vertices = verts;
                // Copy original normals if present (shell is unlit solid; optional).
                var norms = source.normals;
                if (norms != null && norms.Length == verts.Length)
                    shell.normals = norms;

                // Optional streams — only if present (each access needs readable, already gated).
                TryCopyMeshChannel(source, shell, verts.Length);

                shell.subMeshCount = source.subMeshCount;
                for (var s = 0; s < source.subMeshCount; s++)
                    shell.SetIndices(source.GetIndices(s), source.GetTopology(s), s, true);
                shell.RecalculateBounds();
                ExpandSourceVerts[key] = source.vertexCount;
            }
            catch (System.Exception ex)
            {
                ExpandSkipKeys.Add(key);
                if (!_loggedPassTags)
                    Debug.LogWarning("[RecoveredPrism] expand shell build failed: " + ex.Message);
                return null;
            }

            return shell;
        }

        private static void TryCopyMeshChannel(Mesh source, Mesh shell, int vertCount)
        {
            try
            {
                var tangents = source.tangents;
                if (tangents != null && tangents.Length == vertCount)
                    shell.tangents = tangents;
            }
            catch { /* ignore */ }

            try
            {
                var colors = source.colors;
                if (colors != null && colors.Length == vertCount)
                    shell.colors = colors;
            }
            catch { /* ignore */ }

            try
            {
                var uv = source.uv;
                if (uv != null && uv.Length == vertCount)
                    shell.uv = uv;
            }
            catch { /* ignore */ }

            try
            {
                var uv2 = source.uv2;
                if (uv2 != null && uv2.Length == vertCount)
                    shell.uv2 = uv2;
            }
            catch { /* ignore */ }
        }

        private static bool TryGetForceDrawMesh(DrawItem item, out Mesh mesh, out Matrix4x4 matrix, out int sub)
        {
            mesh = null;
            matrix = Matrix4x4.identity;
            sub = 0;
            var renderer = item.Renderer;
            var submesh = item.Submesh;

            if (renderer is SkinnedMeshRenderer smr)
            {
                mesh = GetOrBakeMesh(smr);
                if (mesh == null || mesh.vertexCount == 0)
                    return false;
                matrix = GetBakeDrawMatrix(smr);
                sub = submesh >= 0 && submesh < mesh.subMeshCount ? submesh : 0;
                return true;
            }

            if (renderer is MeshRenderer)
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null)
                    return false;
                mesh = filter.sharedMesh;
                matrix = renderer.localToWorldMatrix;
                sub = submesh >= 0 && submesh < mesh.subMeshCount ? submesh : 0;
                return true;
            }

            return false;
        }

        private static void ApplyBodyDrawState(Material material)
        {
            if (material == null || PrismSdPreview.UsesAuthoredMaterial(material))
                return;
            PrismCharSelfShadow.ConfigureReceiver(material);
            if (RecoveredPrismOriginalShaders.IsNativeMouthDetailMaterial(material))
                return;
            var shaderNameForDepth = material.shader != null ? material.shader.name ?? "" : "";
            var isEyeBall =
                shaderNameForDepth.IndexOf(
                    "EyeBall",
                    System.StringComparison.OrdinalIgnoreCase) >= 0;
            if (material.HasProperty("_ZTest"))
                material.SetFloat(
                    "_ZTest",
                    (float)(_forceDrawUsesDepthStencil
                        ? CompareFunction.LessEqual
                        : CompareFunction.Always));
            // Path-aware cull (set in ExecuteEndCameraOverlay). Soft prop only — hard Cull in shader may ignore.
            // Preserve one-sided facial cards; clothing remains two-sided.
            if (material.HasProperty("_Cull") && !IsAlphaFaceDetailMaterial(material))
                material.SetFloat("_Cull", (float)(isEyeBall ? CullMode.Back : _forceDrawBodyCull));
            if (material.HasProperty("_ZWrite"))
            {
                var shaderName = shaderNameForDepth;
                // The authored SOS view draws the alpha-blended eyelashes
                // before the eye masks and eyeballs, with lashes and eyes
                // writing depth. Without the lash depth the eye overwrites
                // the lower lash even when its stencil geometry is correct.
                var authoredEyeDepth = CharacterLoader.Instance?.UsesAuthoredSosView == true &&
                    (isEyeBall || IsNativeEyelashMaterial(material) && !PrismSceneVisibilityProbe.ProbeSuppressSosLashDepth);
                var transparent =
                    IsAlphaFaceDetailMaterial(material) ||
                    shaderName.IndexOf("MaskedRigid", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    isEyeBall;
                material.SetFloat("_ZWrite", _forceDrawUsesDepthStencil && (!transparent || authoredEyeDepth) ? 1f : 0f);
            }
            if (material.HasProperty("_StencilComp"))
                material.SetFloat("_StencilComp", (float)(isEyeBall && _eyeStencilReady
                    ? CompareFunction.Equal : CompareFunction.Always));
            if (isEyeBall && material.HasProperty("_StencilRef"))
                material.SetFloat("_StencilRef", 16f);
        }

        private static bool IsEyeBridge(Material material)
        {
            return material != null && material.shader != null &&
                string.Equals(material.shader.name, "Prism/EyeBall", System.StringComparison.OrdinalIgnoreCase);
        }

        private static IReadOnlyList<PrismHairProjections.Slot> GetHairProjections(List<DrawItem> items)
        {
            var loader = CharacterLoader.Instance;
            if (!_forceDrawUsesDepthStencil || PrismSceneVisibilityProbe.ProbeSuppressSosFringeShadow ||
                loader == null || !loader.HeadVisible || !CharacterLoader.UseOriginalHairShaders ||
                loader.CurrentHair == null || !loader.CurrentHair.TryGetComponent<PrismHairProjections>(out var projections))
                return null;
            if (!items.Exists(item => ShouldDrawItem(item, true) && IsNativeHairProjectionReceiver(item)))
                return null;

            foreach (var slot in projections.Slots)
                if (slot.IsVisible)
                    return projections.Slots;
            return null;
        }

        private static bool IsNativeHairProjectionReceiver(DrawItem item) =>
            item.Renderer.name == "face_close" && item.Material.shader.name == "Anim2D3D/CharacterOutline";

        private static void SetHairProjectionStencil(DrawItem item, bool enabled)
        {
            var material = item.Material;
            var isFace = IsNativeHairProjectionReceiver(item);
            if (!isFace && material.shader.name != "Anim2D3D/Hair") return;
            var operation = (int)(enabled ? StencilOp.Replace : StencilOp.Keep);
            var reference = isFace ? 1 : 0;
            if (material.GetInt("_StencilPass") == operation &&
                (!enabled || material.GetInt("_StencilRef") == reference && material.GetInt("_StencilWriteMask") == 1))
                return;
            if (enabled)
            {
                // Original face writes bit 1. Opaque hair clears it wherever
                // its depth wins. Eye and mouth bits stay independent.
                material.SetInt("_StencilRef", reference);
                material.SetInt("_StencilWriteMask", 1);
            }
            material.SetInt("_StencilPass", operation);
        }

        private static bool IsNativeEyelashMaterial(Material material) =>
            material.shader.name == "Anim2D3D/CharacterOutline" &&
            material.name.IndexOf("eyelash", System.StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool DrawEyeStencilMasks(CommandBuffer cmd)
        {
            var loader = CharacterLoader.Instance;
            if (PrismSdPreview.RenderRoot != null) return false; // SD head has no eye-hole stencil meshes.
            if (cmd == null || loader == null || !loader.HeadVisible || loader.CurrentHead == null)
                return false;
            if (_cachedEyeMaskHead != loader.CurrentHead)
            {
                _cachedEyeMaskHead = loader.CurrentHead;
                _cachedEyeMaskLeft = _cachedEyeMaskRight = null;
                foreach (var renderer in loader.CurrentHead.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (renderer == null || renderer.sharedMesh == null) continue;
                    if (string.Equals(renderer.name, "eye_hole_L", System.StringComparison.OrdinalIgnoreCase)) _cachedEyeMaskLeft = renderer;
                    else if (string.Equals(renderer.name, "eye_hole_R", System.StringComparison.OrdinalIgnoreCase)) _cachedEyeMaskRight = renderer;
                }
                _eyeClosureChannelLeft = _cachedEyeMaskLeft != null
                    ? _cachedEyeMaskLeft.sharedMesh.GetBlendShapeIndex("face_GP.eye_L_close") : -1;
                _eyeClosureChannelRight = _cachedEyeMaskRight != null
                    ? _cachedEyeMaskRight.sharedMesh.GetBlendShapeIndex("face_GP.eye_R_close") : -1;
                if (!_eyeStencilDiagnosticLogged)
                    Debug.Log("[EyeStencil] eye-hole meshes left=" + (_cachedEyeMaskLeft != null) + " right=" + (_cachedEyeMaskRight != null) +
                              " active=" + (_cachedEyeMaskLeft != null && _cachedEyeMaskLeft.gameObject.activeInHierarchy) + "/" +
                              (_cachedEyeMaskRight != null && _cachedEyeMaskRight.gameObject.activeInHierarchy));
            }
            var left = _cachedEyeMaskLeft;
            var right = _cachedEyeMaskRight;
            // Do not clip either eye unless both original mask meshes are available.
            if (left == null || right == null || !left.gameObject.activeInHierarchy || !right.gameObject.activeInHierarchy) return false;
            var template = GetDepthOnlyMaterial();
            if (template == null) return false;
            if (_eyeStencilMat == null)
                _eyeStencilMat = new Material(template) { name = "PrismEyeStencil", hideFlags = HideFlags.HideAndDontSave };
            var pass = _eyeStencilMat.FindPass("EyeStencil");
            if (pass < 0)
            {
                if (!_eyeStencilDiagnosticLogged) { _eyeStencilDiagnosticLogged = true; Debug.LogWarning("[EyeStencil] missing EyeStencil shader pass"); }
                return false;
            }
            // At the authored full-close endpoint these geometry masks still
            // cover some pixels. Do not authorize the eyeball there. Read the
            // evaluated eye-hole shape, not the UI slider, so animation and
            // winks use the same rule independently for each eye.
            var leftClosed = IsEyeMaskFullyClosed(left, _eyeClosureChannelLeft);
            var rightClosed = IsEyeMaskFullyClosed(right, _eyeClosureChannelRight);
            var leftMesh = leftClosed ? null : GetOrBakeMesh(left);
            var rightMesh = rightClosed ? null : GetOrBakeMesh(right);
            if (!_eyeStencilDiagnosticLogged)
            {
                _eyeStencilDiagnosticLogged = true;
                Debug.Log("[EyeStencil] pass=" + pass + " baked=" + (leftMesh != null ? leftMesh.vertexCount : -1) + "/" +
                          (rightMesh != null ? rightMesh.vertexCount : -1) + " enabled=" + left.enabled + "/" + right.enabled);
            }
            if ((!leftClosed && (leftMesh == null || leftMesh.vertexCount == 0)) ||
                (!rightClosed && (rightMesh == null || rightMesh.vertexCount == 0))) return false;
            if (_eyeStencilProperties == null) _eyeStencilProperties = new MaterialPropertyBlock();
            if (!leftClosed) DrawEyeStencilMask(cmd, left, leftMesh, pass);
            if (!rightClosed) DrawEyeStencilMask(cmd, right, rightMesh, pass);
            // Even if neither side writes, EyeBall must still test the stencil.
            return true;
        }

        private static bool IsEyeMaskFullyClosed(SkinnedMeshRenderer mask, int closureChannel)
        {
            // Both authored FaceEyeClose* clips end at blendshape weight 100.
            const float endpoint = 100f;
            if (closureChannel < 0) return false;
            var evaluated = mask.GetBlendShapeWeight(closureChannel);
            return evaluated >= endpoint || Mathf.Approximately(evaluated, endpoint);
        }

        private static void DrawEyeStencilMask(CommandBuffer cmd, SkinnedMeshRenderer renderer, Mesh mesh, int pass)
        {
            var source = renderer.sharedMaterial;
            var sourceProperty = source != null && source.HasProperty("_MaskTex") ? "_MaskTex" : "_MainTex";
            var texture = source != null && source.HasProperty(sourceProperty) ? source.GetTexture(sourceProperty) : null;
            _eyeStencilProperties.Clear();
            _eyeStencilProperties.SetTexture("_MainTex", texture != null ? texture : Texture2D.whiteTexture);
            var scale = source != null && source.HasProperty(sourceProperty) ? source.GetTextureScale(sourceProperty) : Vector2.one;
            var offset = source != null && source.HasProperty(sourceProperty) ? source.GetTextureOffset(sourceProperty) : Vector2.zero;
            _eyeStencilProperties.SetVector("_MainTex_ST", new Vector4(scale.x, scale.y, offset.x, offset.y));
            var useAuthoredBias = CharacterLoader.Instance?.UsesAuthoredSosView == true &&
                source != null && source.HasProperty("_ZBias");
            _eyeStencilProperties.SetFloat("_EyeMaskZBias", useAuthoredBias ? source.GetFloat("_ZBias") : 0f);
            cmd.DrawMesh(mesh, GetBakeDrawMatrix(renderer), _eyeStencilMat, 0, pass, _eyeStencilProperties);
        }

        private static void DrawNativeMouthInterior(CommandBuffer cmd)
        {
            var loader = CharacterLoader.Instance;
            if (PrismSdPreview.RenderRoot != null) return; // Different authored SD face topology.
            if (!_forceDrawUsesDepthStencil || loader == null || !loader.HeadVisible || loader.CurrentHead == null)
                return;

            // FixHeadMaskRenderers excludes these from ordinary Unity draws.
            // Read the actual rig meshes, including their animation, here.
            if (_mouthStencilHead != loader.CurrentHead)
            {
                _mouthStencilHead = loader.CurrentHead;
                _mouthMask = _mouthInterior = null;
                foreach (var renderer in _mouthStencilHead.GetComponentsInChildren<Renderer>(true))
                {
                    var mat = renderer.sharedMaterial;
                    if (mat == null || mat.shader == null) continue;
                    if (renderer.name == "mouth_hole" && mat.shader.name == "Anim2D3D/MaskTexture")
                        _mouthMask = new DrawItem { Renderer = renderer, Material = mat, Submesh = 0 };
                    else if (renderer.name == "mouth_inner" && mat.shader.name == "Anim2D3D/MaskedRigid" &&
                             mat.shader.isSupported && mat.passCount > 0 && mat.HasProperty("_StencilRef") &&
                             Mathf.Approximately(mat.GetFloat("_StencilRef"), 32f))
                        _mouthInterior = new DrawItem { Renderer = renderer, Material = mat, Submesh = 0, Pass = 0 };
                }
                _mouthStencilDiagnosticLogged = false;
            }
            if (_mouthMask == null || _mouthInterior == null ||
                !_mouthMask.Renderer.gameObject.activeInHierarchy || !_mouthInterior.Renderer.gameObject.activeInHierarchy)
                return;

            var writer = GetDepthOnlyMaterial();
            var writerPass = writer != null ? writer.FindPass("MouthStencil") : -1;
            var source = _mouthMask.Material;
            if (writerPass < 0 || !source.HasProperty("_MaskTex") || !source.HasProperty("_ZBias")) return;
            var mask = source.GetTexture("_MaskTex");
            if (mask == null ||
                !TryGetForceDrawMesh(_mouthMask, out var maskMesh, out var maskMatrix, out var maskSubmesh) ||
                !TryGetForceDrawMesh(_mouthInterior, out var innerMesh, out var innerMatrix, out var innerSubmesh))
                return;

            _mouthStencilProperties ??= new MaterialPropertyBlock();
            var scale = source.GetTextureScale("_MaskTex");
            var offset = source.GetTextureOffset("_MaskTex");
            _mouthStencilProperties.SetTexture("_MainTex", mask);
            _mouthStencilProperties.SetVector("_MainTex_ST", new Vector4(scale.x, scale.y, offset.x, offset.y));
            _mouthStencilProperties.SetFloat("_MouthMaskZBias", source.GetFloat("_ZBias"));
            cmd.DrawMesh(maskMesh, maskMatrix, writer, maskSubmesh, writerPass, _mouthStencilProperties);
            cmd.DrawMesh(innerMesh, innerMatrix, _mouthInterior.Material, innerSubmesh, _mouthInterior.Pass);
            if (!_mouthStencilDiagnosticLogged)
            {
                _mouthStencilDiagnosticLogged = true;
                Debug.Log($"[MouthStencil] mask={mask.name} bias={source.GetFloat("_ZBias")} " +
                          $"interior={_mouthInterior.Material.name} ref=32 zTest={_mouthInterior.Material.GetFloat("_ZTest")}");
            }
        }

        private static bool IsMouthDetail(DrawItem item) =>
            item.Renderer.name is "mouthline" or "teeth" or "tongue";

        private static void RestoreBodyStateAfterOutline(List<DrawItem> items)
        {
            if (items == null)
                return;

            for (var i = 0; i < items.Count; i++)
            {
                var mat = items[i].Material;
                if (mat == null)
                    continue;
                ApplyBodyDrawState(mat);
            }
        }

        private static void BindMainLight(CommandBuffer cmd)
        {
            if (cmd == null) return;
            GetMainLight(out var pos, out var color);
            cmd.SetGlobalVector("_MainLightPosition", pos);
            cmd.SetGlobalVector("_MainLightColor", color);
        }

        private static void BindMainLight(RasterCommandBuffer cmd)
        {
            if (cmd == null) return;
            GetMainLight(out var pos, out var color);
            cmd.SetGlobalVector("_MainLightPosition", pos);
            cmd.SetGlobalVector("_MainLightColor", color);
        }

        private static void GetMainLight(out Vector4 position, out Vector4 color)
        {
            // AddRenderPasses captured the current camera's URP-selected main light.
            // RenderSettings.sun is not necessarily the light selected by URP.
            position = RecoveredPrismShaderGlobals.MainLightPosition;
            color = RecoveredPrismShaderGlobals.MainLightColor;
        }

        private static void DrawForceItem(CommandBuffer cmd, DrawItem item, Material materialOverride = null)
        {
            if (_forceDrawUsesDepthStencil && TryPrepareFaceCardDepthBias(item, materialOverride, out var visibleMaterial))
            {
#if UNITY_EDITOR
                if (RejectFaceCardsForRegression) return;
#endif
                materialOverride = visibleMaterial;
            }
            DrawForceItemCore(
                item,
                (mesh, matrix, material, submesh, pass) => cmd.DrawMesh(mesh, matrix, material, submesh, pass),
                (renderer, material, submesh, pass) => cmd.DrawRenderer(renderer, material, submesh, pass),
                materialOverride);
        }

        private static bool TryPrepareFaceCardDepthBias(DrawItem item, Material materialOverride, out Material visibleMaterial)
        {
            visibleMaterial = null;
            if (PrismSdPreview.RenderRoot != null) return false;
#if UNITY_EDITOR
            if (BypassFaceCardVisibilityForRegression) return false;
#endif
            var source = materialOverride != null ? materialOverride : item.Material;
            if (source == null || source.shader == null ||
                source.shader.name != "Anim2D3D/CharacterOutline" ||
                (item.Renderer.name ?? "").IndexOf("eyelash", System.StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            var id = source.GetInstanceID();
            if (!FaceCardMaterials.TryGetValue(id,out visibleMaterial) || visibleMaterial == null)
            {
                visibleMaterial = new Material(source) { name=source.name+" (VisibleFaceCard)",hideFlags=HideFlags.HideAndDontSave };
                FaceCardMaterials[id] = visibleMaterial;
            }
            visibleMaterial.CopyPropertiesFromMaterial(source);
            // Viewer compatibility, not a claimed recovery of the game's
            // complete mask pipeline: project the authored frontal card bias
            // onto the view direction. A camera-Z pull must not lift hidden
            // eye cards through the nose when the face is edge-on or rear-facing.
            // Source materials remain untouched; color and outline use this
            // same projection, preserving the full bias at a frontal view.
            if (source.HasProperty("_ZBias"))
                visibleMaterial.SetFloat("_ZBias",source.GetFloat("_ZBias")*_faceCardDepthBiasScale);
            if (!_loggedFaceCardVisibility)
            {
                _loggedFaceCardVisibility = true;
                Debug.Log($"[FaceCardVisibility] renderer={item.Renderer.name} nativeBias={source.GetFloat("_ZBias")} viewProjection={_faceCardDepthBiasScale:F4} colorAndOutline=True sourceUnchanged=True");
            }
            return true;
        }

        private static void DrawForceItem(RasterCommandBuffer cmd, DrawItem item, Material materialOverride = null)
        {
            DrawForceItemCore(
                item,
                (mesh, matrix, material, submesh, pass) => cmd.DrawMesh(mesh, matrix, material, submesh, pass),
                (renderer, material, submesh, pass) =>
                {
                    // RasterCommandBuffer has no DrawRenderer — always bake/mesh path.
                    if (renderer is SkinnedMeshRenderer smr)
                    {
                        var mesh = GetOrBakeMesh(smr);
                        if (mesh != null && mesh.vertexCount > 0)
                            cmd.DrawMesh(mesh, GetBakeDrawMatrix(smr), material, Mathf.Clamp(submesh, 0, mesh.subMeshCount - 1), pass);
                    }
                },
                materialOverride);
        }

        private delegate void DrawMeshFn(Mesh mesh, Matrix4x4 matrix, Material material, int submesh, int pass);
        private delegate void DrawRendererFn(Renderer renderer, Material material, int submesh, int pass);

        private static void DrawForceItemCore(
            DrawItem item, DrawMeshFn drawMesh, DrawRendererFn drawRenderer, Material materialOverride = null)
        {
            var renderer = item.Renderer;
            var material = materialOverride != null ? materialOverride : item.Material;
            var submesh = item.Submesh;
            var pass = item.Pass;

            // SMR: BakeMesh + DrawMesh. DrawRenderer produces zero pixels for these game skins.
            if (renderer is SkinnedMeshRenderer smr)
            {
                var mesh = GetOrBakeMesh(smr);
                if (mesh == null || mesh.vertexCount == 0)
                    return;
                var matrix = GetBakeDrawMatrix(smr);
                if (submesh >= 0 && submesh < mesh.subMeshCount)
                    drawMesh(mesh, matrix, material, submesh, pass);
                else
                    drawMesh(mesh, matrix, material, 0, pass);
                return;
            }

            if (renderer is MeshRenderer)
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null)
                {
                    var mesh = filter.sharedMesh;
                    if (submesh >= 0 && submesh < mesh.subMeshCount)
                        drawMesh(mesh, renderer.localToWorldMatrix, material, submesh, pass);
                    else
                        drawMesh(mesh, renderer.localToWorldMatrix, material, 0, pass);
                    return;
                }
            }

            drawRenderer(renderer, material, submesh, pass);
        }

        /// <summary>
        /// BakeMesh(true) → vertices in SMR local space (scaled). Draw with localToWorld.
        /// Negative lossy scale flips winding → backfaces become front; correct with Cull Back.
        /// </summary>
        private static Matrix4x4 GetBakeDrawMatrix(SkinnedMeshRenderer smr)
        {
            return smr != null ? smr.localToWorldMatrix : Matrix4x4.identity;
        }

        private static Mesh GetOrBakeMesh(SkinnedMeshRenderer smr)
        {
            if (smr == null)
                return null;

            var id = smr.GetInstanceID();
            if (!BakedMeshes.TryGetValue(id, out var mesh) || mesh == null)
            {
                mesh = new Mesh
                {
                    name = "PrismForceBake_" + smr.name,
                    hideFlags = HideFlags.HideAndDontSave
                };
                BakedMeshes[id] = mesh;
                mesh.MarkDynamic();
            }

            var frame = Time.frameCount;
            if (!BakeFrameBySmr.TryGetValue(id, out var lastFrame) || frame != lastFrame || mesh.vertexCount == 0)
            {
                try
                {
                    // true: mesh in SMR local space including scale — pairs with localToWorldMatrix.
                    smr.BakeMesh(mesh, true);
                    EnsureBakeMeshUVs(mesh, smr);
                    // Force expand rebuild after rebake (key is mesh instance id in shell path).
                    ExpandSourceVerts.Remove(mesh.GetInstanceID() ^ (ExpandCacheVersion * 397));
                    ExpandSourceVerts.Remove(id ^ (ExpandCacheVersion * 397));
                    // Keep and update the existing shell. Removing its only
                    // reference leaked one native Mesh per rebake during playback.
                    BakeFrameBySmr[id] = frame;
                }
                catch (System.Exception ex)
                {
                    if (!_loggedPassTags)
                        Debug.LogWarning("[RecoveredPrism] BakeMesh failed on " + smr.name + ": " + ex.Message);
                }
            }

            return mesh;
        }

        /// <summary>
        /// BakeMesh sometimes omits or collapses UV0 on these skins.
        /// Always prefer sharedMesh UV when available and readable; detect degenerate UV.
        /// </summary>
        private static bool _loggedUvDiag;

        private static void EnsureBakeMeshUVs(Mesh baked, SkinnedMeshRenderer smr)
        {
            if (baked == null || smr == null || !baked.isReadable)
                return;
            try
            {
                var src = smr.sharedMesh;
                var id = smr.GetInstanceID();
                if (BakeUvRepairs.TryGetValue(id, out var repair) && repair.Source == src && repair.VertexCount == baked.vertexCount)
                {
                    // UVs are not animated. Cache recovery decisions/arrays once,
                    // instead of allocating/scanning every vertex stream each frame.
                    if (repair.Uv0 != null) baked.uv = repair.Uv0;
                    if (repair.Uv1 != null) baked.uv2 = repair.Uv1;
                    return;
                }
                repair = new BakeUvRepair { Source = src, VertexCount = baked.vertexCount };
                var bakedUv = baked.uv;
                var bakedOk = bakedUv != null && bakedUv.Length == baked.vertexCount;
                var bakedExtent = bakedOk ? UvExtent(bakedUv) : Vector2.zero;
                var bakedDegenerate = !bakedOk || (bakedExtent.x < 1e-4f && bakedExtent.y < 1e-4f);

                if (src != null && src.isReadable)
                {
                    var srcUv = src.uv;
                    if (srcUv != null && srcUv.Length == baked.vertexCount)
                    {
                        var srcExtent = UvExtent(srcUv);
                        var srcOk = srcExtent.x >= 1e-4f || srcExtent.y >= 1e-4f;
                        // Prefer source UV when bake missing/degenerate, or source has larger span.
                        if (bakedDegenerate || (srcOk && (srcExtent.x + srcExtent.y) > (bakedExtent.x + bakedExtent.y) * 1.05f))
                        {
                            baked.uv = srcUv;
                            repair.Uv0 = srcUv;
                            bakedUv = srcUv;
                            bakedExtent = srcExtent;
                            bakedDegenerate = !(srcExtent.x >= 1e-4f || srcExtent.y >= 1e-4f);
                        }
                    }

                    // UV1 sometimes carries col map on game skins
                    try
                    {
                        var srcUv2 = src.uv2;
                        if (srcUv2 != null && srcUv2.Length == baked.vertexCount)
                        {
                            baked.uv2 = srcUv2;
                            repair.Uv1 = srcUv2;
                        }
                    }
                    catch { /* ignore */ }
                }
                BakeUvRepairs[id] = repair;

                if (!_loggedUvDiag)
                {
                    _loggedUvDiag = true;
                    Debug.Log("[RecoveredPrism] " + Marker + " bake UV diag smr=" + smr.name +
                              " verts=" + baked.vertexCount +
                              " uvLen=" + (bakedUv != null ? bakedUv.Length : 0) +
                              " extent=" + bakedExtent +
                              " degenerate=" + bakedDegenerate +
                              " sharedReadable=" + (src != null && src.isReadable));
                }
            }
            catch
            {
                // non-readable source — leave bake as-is
            }
        }

        private static Vector2 UvExtent(Vector2[] uv)
        {
            if (uv == null || uv.Length == 0)
                return Vector2.zero;
            var min = uv[0];
            var max = uv[0];
            // Full scan for small meshes; stride sample for large.
            var step = uv.Length > 4096 ? uv.Length / 2048 : 1;
            for (var i = 0; i < uv.Length; i += step)
            {
                var p = uv[i];
                if (p.x < min.x) min.x = p.x;
                if (p.y < min.y) min.y = p.y;
                if (p.x > max.x) max.x = p.x;
                if (p.y > max.y) max.y = p.y;
            }
            return max - min;
        }

        /// <summary>
        /// Swap each triangle's winding only. Keep bake normals for lighting.
        /// </summary>
        private static void ReverseBakeWindingIndicesOnly(Mesh mesh)
        {
            if (mesh == null || mesh.vertexCount == 0 || !mesh.isReadable)
                return;

            try
            {
                var subCount = mesh.subMeshCount;
                for (var s = 0; s < subCount; s++)
                {
                    var topo = mesh.GetTopology(s);
                    if (topo != MeshTopology.Triangles)
                        continue;
                    var idx = mesh.GetIndices(s);
                    if (idx == null || idx.Length < 3)
                        continue;
                    for (var i = 0; i + 2 < idx.Length; i += 3)
                    {
                        var t = idx[i + 1];
                        idx[i + 1] = idx[i + 2];
                        idx[i + 2] = t;
                    }
                    mesh.SetIndices(idx, topo, s, false);
                }
            }
            catch (System.Exception ex)
            {
                if (!_loggedPassTags)
                    Debug.LogWarning("[RecoveredPrism] ReverseBakeWindingIndicesOnly failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Swap each triangle's winding and flip normals. Safe on readable bake meshes only.
        /// Prefer ReverseBakeWindingIndicesOnly for force-draw lighting.
        /// </summary>
        private static void ReverseBakeWinding(Mesh mesh)
        {
            ReverseBakeWindingIndicesOnly(mesh);
            if (mesh == null || mesh.vertexCount == 0 || !mesh.isReadable)
                return;

            try
            {
                var norms = mesh.normals;
                if (norms != null && norms.Length == mesh.vertexCount)
                {
                    for (var i = 0; i < norms.Length; i++)
                        norms[i] = -norms[i];
                    mesh.normals = norms;
                }
            }
            catch (System.Exception ex)
            {
                if (!_loggedPassTags)
                    Debug.LogWarning("[RecoveredPrism] ReverseBakeWinding normals failed: " + ex.Message);
            }
        }

        private static void ApplySourceMainTexST(Material source, Material dst, Texture main)
        {
            if (dst == null)
                return;

            var st = new Vector4(1f, 1f, 0f, 0f);
            var prop = "_MainTex";
            if (source != null)
            {
                if (source.HasProperty("_MainTex") && source.GetTexture("_MainTex") == main)
                    prop = "_MainTex";
                else if (source.HasProperty("_BaseTex") && source.GetTexture("_BaseTex") == main)
                    prop = "_BaseTex";
                else if (source.HasProperty("_BaseMap") && source.GetTexture("_BaseMap") == main)
                    prop = "_BaseMap";

                if (source.HasProperty(prop + "_ST"))
                    st = source.GetVector(prop + "_ST");
                else
                {
                    try
                    {
                        var scale = source.GetTextureScale(prop);
                        var offset = source.GetTextureOffset(prop);
                        st = new Vector4(scale.x, scale.y, offset.x, offset.y);
                    }
                    catch
                    {
                        st = new Vector4(1f, 1f, 0f, 0f);
                    }
                }
            }

            if (dst.HasProperty("_MainTex_ST"))
                dst.SetVector("_MainTex_ST", st);
            try
            {
                dst.SetTextureScale("_MainTex", new Vector2(st.x, st.y));
                dst.SetTextureOffset("_MainTex", new Vector2(st.z, st.w));
            }
            catch
            {
                // ignore
            }
        }

        private static void DrawMainTexProbeOrSolid(CommandBuffer cmd, DrawItem item)
        {
            DrawMainTexProbeCore(item, (mesh, matrix, material, submesh, pass) =>
                cmd.DrawMesh(mesh, matrix, material, submesh, pass));
        }

        private static void DrawMainTexProbeOrSolid(RasterCommandBuffer cmd, DrawItem item)
        {
            DrawMainTexProbeCore(item, (mesh, matrix, material, submesh, pass) =>
                cmd.DrawMesh(mesh, matrix, material, submesh, pass));
        }

        /// <summary>
        /// Body draw:
        /// Path A (PreferNativeAnim2D3DBody): recovered CharacterOutline/Hair FORWARD via BakeMesh.
        /// Fallback: Prism Toon/Hair/Face bridge (v64–v68). Unlit last. Never solid-color.
        /// Note: literal Anim2D3D/Character is not in player archives — CharacterOutline is body.
        /// </summary>
        private static void DrawMainTexProbeCore(DrawItem item, DrawMeshFn drawMesh)
        {
            var src = item.Material;
            if (src != null && src.shader != null &&
                src.shader.name.IndexOf(
                    "MaskTexture",
                    System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // Recovered MaskTexture bytecode writes visible white in this
                // player. The game object is a ColorMask 0 stencil writer:
                // eye_hole uses Ref 16, mouth_hole uses Ref 32.
                var stencilRef = src.HasProperty("_StencilRef")
                    ? Mathf.RoundToInt(src.GetFloat("_StencilRef"))
                    : 1;
                var writer = GetMaskWriterMaterial(stencilRef);
                if (writer != null)
                    DrawBodyMesh(item, writer, 0, drawMesh);
                return;
            }
            if (src != null && src.shader != null &&
                src.shader.name.IndexOf(
                    "Prism/EyeBall",
                    System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // CharacterLoader already rebuilt this material with sclera,
                // iris and highlight textures. Sending it through ViewerUnlit
                // discarded _IrisTex and was the reason eyes stayed blank.
                DrawBodyMesh(item, src, item.Pass, drawMesh);
                return;
            }
            if (PreferNativeAnim2D3DBody && TryDrawNativeAnim2D3DBody(item, drawMesh))
                return;

            var bodyMat = GetOrCreatePrismBridgeMaterial(src);
            if (bodyMat == null)
                bodyMat = GetOrCreateUnlitBodyMaterial(src);
            if (bodyMat == null)
                return;

            DrawBodyMesh(item, bodyMat, 0, drawMesh);
        }

        private static Material GetMaskWriterMaterial(int stencilRef)
        {
            stencilRef = Mathf.Clamp(stencilRef, 0, 255);
            if (MaskWriterMaterials.TryGetValue(stencilRef, out var material) &&
                material != null)
                return material;

            var template = GetDepthOnlyMaterial();
            if (template == null)
                return null;
            material = new Material(template)
            {
                name = "PrismMaskWriter_Ref" + stencilRef,
                hideFlags = HideFlags.HideAndDontSave,
                enableInstancing = false
            };
            if (material.HasProperty("_StencilRef"))
                material.SetFloat("_StencilRef", stencilRef);
            MaskWriterMaterials[stencilRef] = material;
            return material;
        }

        private static int _nativeBodyDiagCount;

        /// <summary>
        /// Draw recovered Anim2D3D mat when GPU supports it. EyeBall stays on Prism bridge.
        /// </summary>
        private static bool TryDrawNativeAnim2D3DBody(DrawItem item, DrawMeshFn drawMesh)
        {
            var src = item.Material;
            if (src == null || src.shader == null)
                return false;

            var sn = src.shader.name ?? "";
            if (sn.IndexOf("Anim2D3D", System.StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            // Recovered EyeBall is stripped → white/wrong; Prism/EyeBall path owns eyes.
            if (sn.IndexOf("EyeBall", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                sn.IndexOf("Eye Ball", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            if (!src.shader.isSupported)
                return false;

            var pass = item.Pass;
            if (pass < 0 || pass >= src.shader.passCount)
            {
                pass = src.FindPass("FORWARD");
                if (pass < 0)
                    pass = src.FindPass("pass_0");
                if (pass < 0)
                    pass = 0;
            }

            LiftNativeAnim2D3DBodyMaterial(src);

            if (_nativeBodyDiagCount < 6)
            {
                _nativeBodyDiagCount++;
                var bright = src.HasProperty("_BrightColor") ? src.GetColor("_BrightColor").ToString("F2") : "-";
                var dark = src.HasProperty("_DarkColor") ? src.GetColor("_DarkColor").ToString("F2") : "-";
                var li = src.HasProperty("_LightInfluence") ? src.GetFloat("_LightInfluence").ToString("F2") : "-";
                var shadeOn = src.HasProperty("_ShadeOn") ? src.GetFloat("_ShadeOn").ToString("F0") : "-";
                Debug.Log("[RecoveredPrism] " + Marker + " nativeBody src=" + src.name +
                          " shader=" + sn + " pass=" + pass +
                          " bright=" + bright + " dark=" + dark +
                          " lightInf=" + li + " shadeOn=" + shadeOn +
                          " passCount=" + src.shader.passCount);
            }

            DrawBodyMesh(item, src, pass, drawMesh);
            return true;
        }

        private static int _nativeOutlineDiagCount;

        private static bool OutlineBeforeSurface(DrawItem item) =>
            RecoveredPrismMaterialLighting.IsImportedToon(item.Material);

        /// <summary>
        /// Draw the outline in the character's current mesh pose using its material width and color.
        /// </summary>
        private static bool TryDrawCharacterOutline(CommandBuffer cmd, DrawItem item, bool writeDepth = false)
        {
            var src = item.Material;
            if (src == null || src.shader == null || cmd == null ||
                src.renderQueue >= (int)RenderQueue.Transparent || UsesBlending(src))
                return false;
            if (RecoveredPrismMaterialLighting.IsImportedToon(src))
            {
                DrawForceItem(cmd, item);
                return true;
            }

            var sn = src.shader.name ?? "";
            if (sn.IndexOf("Anim2D3D", System.StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            if (sn.IndexOf("EyeBall", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                sn.IndexOf("Eye Ball", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            if (!src.shader.isSupported)
                return false;

            var pass = item.Pass;
            if (pass < 0 || pass >= src.shader.passCount)
            {
                pass = src.FindPass("FORWARD_OUTLINE");
                if (pass < 0)
                    pass = src.FindPass("OUTLINE");
                if (pass < 0)
                    return false;
            }

            var sd = PrismSdPreview.UsesAuthoredMaterial(src);
            if (!sd) SanitizeMaterialOnce(src);
            // DrawMesh keeps a material reference until execution: never mutate
            // the body's material to configure an outline command.
            var outline = GetOrCreateOutlineMaterial(src);
            outline.CopyPropertiesFromMaterial(src);
            if (outline.HasProperty("_OutlineWidth") && outline.GetFloat("_OutlineWidth") <= 0f)
                return false;
            if (outline.HasProperty("_ZWrite")) outline.SetFloat("_ZWrite", writeDepth ? 1f : 0f);
            if (!sd && outline.HasProperty("_OutlineStencilComp"))
                outline.SetFloat("_OutlineStencilComp", (float)CompareFunction.Always);

            if (_nativeOutlineDiagCount < 4)
            {
                _nativeOutlineDiagCount++;
                var ow = outline.HasProperty("_OutlineWidth") ? outline.GetFloat("_OutlineWidth").ToString("F4") : "-";
                Debug.Log("[RecoveredPrism] " + Marker + " nativeOutline src=" + src.name +
                          " shader=" + sn + " pass=" + pass + " outlineWidth=" + ow);
            }

            DrawForceItem(cmd, item, outline);
            return true;
        }

        private static void ApplyNativeOutlineDrawState(Material material)
        {
            if (material == null)
                return;

            if (material.HasProperty("_CharacterIndex"))
                material.SetFloat("_CharacterIndex", IsFuyukoCharacterSlotMaterial(material) ? 3f : 0f);
            if (material.HasProperty("_OutlineSettingGroups"))
                material.SetFloat("_OutlineSettingGroups", 1f);
            if (material.HasProperty("_ZWrite"))
                material.SetFloat("_ZWrite", 0f);
            if (material.HasProperty("_ZTest"))
                material.SetFloat("_ZTest", (float)CompareFunction.Always);
            if (material.HasProperty("_Cull"))
                material.SetFloat("_Cull", (float)CullMode.Front);
            if (material.HasProperty("_OutlineStencilComp"))
                material.SetFloat("_OutlineStencilComp", (float)CompareFunction.Always);
            if (material.HasProperty("_OutlineWidth"))
            {
                var w = material.GetFloat("_OutlineWidth");
                // Game default 0.0005 is often invisible offline; OutlineAdjust SB=1,1 has no capture bin.
                // Floor for readable Path A silhouette (still uses real FORWARD_OUTLINE pass).
                if (w < 0.0025f)
                    material.SetFloat("_OutlineWidth", 0.004f);
            }
            if (material.HasProperty("_OutlineColor"))
            {
                var oc = material.GetColor("_OutlineColor");
                if (oc.a <= 0.01f || oc.maxColorComponent < 0.02f)
                    material.SetColor("_OutlineColor", new Color(0.05f, 0.04f, 0.06f, 1f));
            }
        }

        /// <summary>
        /// Offline force-draw lift for CharacterOutline/Hair (Path A).
        /// Evidence-only: no invented textures; auto_cb material packs unrecoverable.
        /// </summary>
        private static void LiftNativeAnim2D3DBodyMaterial(Material material)
        {
            if (material == null)
                return;

            // Frame1158 reconciliation: matched native families retain their
            // authored colors and shade controls, including Hair ShadeOn=0.
            // Keep legacy compensation only for the other, unreconciled paths.
            var preserveLighting = RecoveredPrismMaterialLighting.Preserve(material);

            if (material.HasProperty("_CharacterIndex"))
                material.SetFloat("_CharacterIndex", IsFuyukoCharacterSlotMaterial(material) ? 3f : 0f);

            // Body: shade off (no full toon light ramp offline).
            // Face: mild shade when real face_sd is already on _ShadeTex (F8).
            var faceShade = IsFaceMatName(material.name) &&
                            material.HasProperty("_ShadeTex") &&
                            IsRealBoundTexture(material.GetTexture("_ShadeTex")) &&
                            LooksLikeFaceShadeName(material.GetTexture("_ShadeTex"));
            if (!preserveLighting && material.HasProperty("_ShadeOn"))
                material.SetFloat("_ShadeOn", faceShade ? 0.42f : 0f);
            if (!preserveLighting && material.HasProperty("_ShadeEffect"))
                material.SetFloat("_ShadeEffect", faceShade ? 0.28f : 0f);

            // Prefer albedo over broken main-light product in endCamera.
            if (!preserveLighting && material.HasProperty("_LightInfluence"))
                material.SetFloat("_LightInfluence", 0.12f);

            // Captured buffer defaults do not authorize rewriting authored material colors.
            if (!preserveLighting && material.HasProperty("_PersonalLight"))
                material.SetColor("_PersonalLight", RecoveredPrismShaderGlobals.PersonalLightNeutral);

            if (!preserveLighting && material.HasProperty("_BrightColor"))
            {
                var b = material.GetColor("_BrightColor");
                var mn = Mathf.Min(b.r, Mathf.Min(b.g, b.b));
                var sat = b.maxColorComponent > 1e-4f ? (b.maxColorComponent - mn) / b.maxColorComponent : 0f;
                if (b.maxColorComponent <= 0.58f && sat < 0.12f)
                    material.SetColor("_BrightColor", Color.white);
            }

            if (!preserveLighting && material.HasProperty("_DarkColor"))
            {
                var d = material.GetColor("_DarkColor");
                var dMn = Mathf.Min(d.r, Mathf.Min(d.g, d.b));
                var dSat = d.maxColorComponent > 1e-4f
                    ? (d.maxColorComponent - dMn) / d.maxColorComponent
                    : 0f;
                if (dSat < 0.12f &&
                    (d.maxColorComponent < 0.25f || d.maxColorComponent <= 0.58f))
                    material.SetColor("_DarkColor", new Color(0.82f, 0.80f, 0.84f, 1f));
            }

            var isAuthoredMaskBlend = material.shader != null &&
                material.shader.name.IndexOf("NormalTextureMaskBlend", System.StringComparison.OrdinalIgnoreCase) >= 0;
            if (!preserveLighting && !isAuthoredMaskBlend && material.HasProperty("_Color"))
            {
                var c = material.GetColor("_Color");
                if (c.a <= 0.01f) c.a = 1f;
                if (c.maxColorComponent < 0.02f) c = Color.white;
                material.SetColor("_Color", c);
            }

            // PATH3 / F8: open rim/spec only when slots already hold real maps.
            if (!preserveLighting) OpenNativeRimSpecIfMapped(material);

            // Native CharacterOutline local keyword exists; cast map bound as game PrismShadowMapPass globals.
            // Enable only when this frame's cast succeeded (else sample_c can crush body).
            if (PrismCharSelfShadow.Enabled && PrismCharSelfShadow.MapValidThisFrame)
                material.EnableKeyword("_PRISM_RECEIVE_SELF_SHADOW");
            else
                material.DisableKeyword("_PRISM_RECEIVE_SELF_SHADOW");
        }

        private static bool IsFaceMatName(string materialName)
        {
            if (string.IsNullOrEmpty(materialName))
                return false;
            var n = materialName;
            if (n.IndexOf("hole", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return n.IndexOf("face", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("cheek", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("mouth", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("teeth", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("tongue", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool LooksLikeFaceShadeName(Texture tex)
        {
            if (tex == null)
                return false;
            var n = tex.name ?? "";
            return n.IndexOf("face", System.StringComparison.OrdinalIgnoreCase) >= 0 &&
                   (n.IndexOf("_sd", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("shade", System.StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static void OpenNativeRimSpecIfMapped(Material material)
        {
            if (material == null)
                return;

            var sp = material.HasProperty("_SpecularMap") ? material.GetTexture("_SpecularMap") : null;
            if (IsRealBoundTexture(sp))
            {
                if (material.HasProperty("_SPECULAR"))
                    material.SetFloat("_SPECULAR", 1f);
                if (material.HasProperty("_SpecularSettingGroup"))
                    material.SetFloat("_SpecularSettingGroup", 1f);
                if (material.HasProperty("_SpecularColor"))
                {
                    var sc = material.GetColor("_SpecularColor");
                    if (sc.maxColorComponent < 0.05f)
                        material.SetColor("_SpecularColor", Color.white);
                }
                material.EnableKeyword("_SPECULAR_ON");
            }

            var rim = material.HasProperty("_RimTex") ? material.GetTexture("_RimTex") : null;
            var rmask = material.HasProperty("_RimEffectTex") ? material.GetTexture("_RimEffectTex") : null;
            // Game often packs Rmask into _RimTex slot (F8 dress). Treat either as rim evidence.
            if (IsRealBoundTexture(rim) || IsRealBoundTexture(rmask) ||
                LooksLikeRimMaskName(rim) || LooksLikeRimMaskName(rmask))
            {
                material.EnableKeyword("ENABLE_TOON_RIM_LIGHT");
                material.EnableKeyword("ENABLE_DEPTH_OFFSET_RIM_LIGHT");
            }
        }

        private static bool IsRealBoundTexture(Texture tex)
        {
            if (tex == null)
                return false;
            var n = tex.name ?? "";
            if (n.Length == 0)
                return false;
            if (n.IndexOf("placeholder", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            if (string.Equals(n, "UnityWhite", System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "UnityBlack", System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "white", System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "black", System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "Gray", System.StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        private static bool LooksLikeRimMaskName(Texture tex)
        {
            if (tex == null)
                return false;
            var n = tex.name ?? "";
            return n.IndexOf("Rmask", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("FO_RIM", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("rim", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void DrawBodyMesh(DrawItem item, Material bodyMat, int pass, DrawMeshFn drawMesh)
        {
            if (bodyMat == null || drawMesh == null)
                return;

            var renderer = item.Renderer;
            if (renderer is SkinnedMeshRenderer smr)
            {
                var mesh = GetOrBakeMesh(smr);
                if (mesh == null || mesh.vertexCount == 0)
                    return;
                var matrix = GetBakeDrawMatrix(smr);
                var sub = item.Submesh >= 0 && item.Submesh < mesh.subMeshCount ? item.Submesh : 0;
                var p = pass;
                if (p < 0 || p >= bodyMat.shader.passCount)
                    p = 0;
                drawMesh(mesh, matrix, bodyMat, sub, p);
                return;
            }

            if (renderer is MeshRenderer)
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null)
                {
                    var mesh = filter.sharedMesh;
                    var sub = item.Submesh >= 0 && item.Submesh < mesh.subMeshCount ? item.Submesh : 0;
                    var p = pass;
                    if (p < 0 || (bodyMat.shader != null && p >= bodyMat.shader.passCount))
                        p = 0;
                    drawMesh(mesh, renderer.localToWorldMatrix, bodyMat, sub, p);
                }
            }
        }

        /// <summary>
        /// One ViewerUnlit instance per source mat. Shared mat is wrong under CommandBuffer:
        /// properties are sampled at Execute, so all draws would share the last SetTexture.
        /// </summary>
        private static Material GetOrCreateUnlitBodyMaterial(Material src)
        {
            if (src == null)
                return null;

            var id = src.GetInstanceID();
            if (!UnlitBodyMaterials.TryGetValue(id, out var dst) || dst == null)
            {
                var shader = PrismShaderBootstrap.ViewerUnlitShader;
                if (shader == null)
                    shader = Shader.Find("Prism/ViewerUnlit");
                if (shader == null || !shader.isSupported)
                {
                    // Last resort: shared template (still wrong multi-mat, but better than nothing).
                    return GetSolidFallbackMaterial();
                }

                dst = new Material(shader)
                {
                    name = "PrismUnlitBody_" + src.name,
                    hideFlags = HideFlags.HideAndDontSave,
                    enableInstancing = false
                };
                if (dst.HasProperty("_ZTest"))
                    dst.SetFloat("_ZTest", (float)CompareFunction.Always);
                if (dst.HasProperty("_Cull"))
                    dst.SetFloat("_Cull", (float)CullMode.Off);
                UnlitBodyMaterials[id] = dst;
            }

            ApplyToonLiteBodyFromSource(src, dst);
            return dst;
        }

        /// <summary>
        /// Offline body bridge: game textures → Prism NPR shaders (proven when Original OFF).
        /// Only copies texture slots already on the mat (PATH3: no invented binds).
        /// </summary>
        private static Material GetOrCreatePrismBridgeMaterial(Material src)
        {
            if (src == null || src.shader == null)
                return null;

            var shaderName = src.shader.name ?? "";
            if (shaderName.IndexOf("EyeBall", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return null;

            var id = src.GetInstanceID();
            if (!PrismBridgeMaterials.TryGetValue(id, out var dst) || dst == null)
            {
                var shader = PickPrismBridgeShader(src);
                if (shader == null || !shader.isSupported)
                    return null;
                dst = new Material(shader)
                {
                    name = "PrismBridge_" + src.name,
                    hideFlags = HideFlags.HideAndDontSave,
                    enableInstancing = false
                };
                PrismBridgeMaterials[id] = dst;
            }

            CopyGameTexturesToBridge(src, dst);
            ApplyPrismBridgeDefaults(src, dst);
            return dst;
        }

        private static Shader PickPrismBridgeShader(Material src)
        {
            // Prefer material/renderer name. Game reuses Anim2D3D/Hair on dress zbias layers
            // (e.g. M_2164_*_dress_*_zbias) — must NOT route those to Prism/Hair.
            var mn = (src != null ? src.name ?? "" : "").ToLowerInvariant();
            var sn = (src != null && src.shader != null ? src.shader.name ?? "" : "").ToLowerInvariant();

            var isHairName = mn.Contains("hair") || mn.Contains("kami") || mn.Contains("wig");
            // Only trust shader tag when mat name is not clearly cloth/body/face.
            var looksLikeCloth = mn.Contains("dress") || mn.Contains("body") || mn.Contains("skin") ||
                                 mn.Contains("cloth") || mn.Contains("skirt") || mn.Contains("coat") ||
                                 mn.Contains("opacity") || mn.Contains("zbias");
            if (isHairName || (sn.Contains("hair") && !looksLikeCloth && !mn.Contains("face")))
            {
                var hair = PrismShaderBootstrap.HairShader;
                if (hair != null) return hair;
                hair = Shader.Find("Prism/Hair");
                if (hair != null) return hair;
            }

            if (mn.Contains("face") || mn.Contains("cheek") || mn.Contains("mouth") ||
                mn.Contains("teeth") || mn.Contains("tongue") || mn.Contains("faceline"))
            {
                // Real head face parts only. bodyskin / skin mats go to Toon so rim/SPmap slots work.
                var face = PrismShaderBootstrap.FaceShader;
                if (face != null) return face;
                face = Shader.Find("Prism/Face");
                if (face != null) return face;
            }

            var toon = PrismShaderBootstrap.ToonShader;
            if (toon != null) return toon;
            return Shader.Find("Prism/Toon");
        }

        private static void CopyGameTexturesToBridge(Material src, Material dst)
        {
            if (src == null || dst == null)
                return;

            // Prefer real *_col maps (same resolver as Unlit path) — not Rmask/placeholder.
            var main = ResolveMainColorTexture(src);
            if (main == null)
                main = Texture2D.whiteTexture;

            if (dst.HasProperty("_MainTex"))
                dst.SetTexture("_MainTex", main);
            dst.mainTexture = main;
            if (dst.HasProperty("_BaseMap"))
                dst.SetTexture("_BaseMap", main);

            ApplySourceMainTexST(src, dst, main);

            // Defaults: keep secondary slots neutral until a proven source map is found.
            if (dst.HasProperty("_ShadeTex"))
                dst.SetTexture("_ShadeTex", Texture2D.whiteTexture);
            if (dst.HasProperty("_MaskTex"))
                dst.SetTexture("_MaskTex", Texture2D.whiteTexture);
            if (dst.HasProperty("_BlendTex"))
                dst.SetTexture("_BlendTex", Texture2D.whiteTexture);
            if (dst.HasProperty("_RimEffectTex"))
                dst.SetTexture("_RimEffectTex", Texture2D.whiteTexture);
            if (dst.HasProperty("_SpecularMap"))
                dst.SetTexture("_SpecularMap", Texture2D.blackTexture);
            if (dst.HasProperty("_RimTex"))
                dst.SetTexture("_RimTex", Texture2D.blackTexture);

            // PATH3: only slots already on src. Role by texture name (F8 viewer dump evidence).
            //  dress: _RimTex=FO_RIM*, _SpecularMap=*_SPmap_*, _ShadeTex=*_Rmask (→ rim mask, not shade mul)
            //  face:  _ShadeTex=*_sd (face shade), _RimTex=FO_RIM*
            //  hair:  _RimTex=FO_RIM*
            // Never invent property names or invent textures from outside the material.
            var rim = FindTexOnMat(src, LooksLikeRimLut);
            var sp = FindTexOnMat(src, LooksLikeSpecularMap);
            var rmask = FindTexOnMat(src, LooksLikeRimMask);
            var faceSd = FindTexOnMat(src, LooksLikeFaceShade);

            // Some costumes put Rmask in the _RimTex slot (F8/selftest: 2164 dress) — not a FO_RIM LUT.
            if (rim == null && src.HasProperty("_RimTex"))
            {
                var slotRim = src.GetTexture("_RimTex");
                if (LooksLikeRimLut(slotRim))
                    rim = slotRim;
                else if (LooksLikeRimMask(slotRim) && rmask == null)
                    rmask = slotRim;
            }

            if (rim != null && dst.HasProperty("_RimTex"))
                dst.SetTexture("_RimTex", rim);
            else if (rmask != null && dst.HasProperty("_RimTex"))
            {
                // No FO_RIM LUT on this mat: white 1D sample × Rmask mask still gives edge rim.
                dst.SetTexture("_RimTex", Texture2D.whiteTexture);
            }
            if (sp != null && dst.HasProperty("_SpecularMap"))
                dst.SetTexture("_SpecularMap", sp);
            // Rmask drives rim/spec mask channels — not _ShadeTex multiply (that crushed body).
            if (rmask != null)
            {
                if (dst.HasProperty("_RimEffectTex"))
                    dst.SetTexture("_RimEffectTex", rmask);
                if (dst.HasProperty("_MaskTex"))
                    dst.SetTexture("_MaskTex", rmask);
            }
            // face_sd is a real face shade map (F8: 07_face_sd / 28_face_sd).
            if (faceSd != null && dst.HasProperty("_ShadeTex"))
                dst.SetTexture("_ShadeTex", faceSd);
        }

        private static Texture FindTexOnMat(Material src, System.Func<Texture, bool> pred)
        {
            if (src == null || pred == null)
                return null;

            Texture best = null;
            var bestScore = -1;

            void Consider(Texture t)
            {
                if (t == null || !pred(t))
                    return;
                var n = t.name ?? "";
                var score = t.width + t.height;
                if (n.IndexOf("FO_RIM", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    score += 10000;
                if (n.IndexOf("SPmap", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    score += 5000;
                if (n.IndexOf("Rmask", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    score += 4000;
                if (n.IndexOf("_sd", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    score += 3000;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = t;
                }
            }

            if (src.HasProperty("_MainTex")) Consider(src.GetTexture("_MainTex"));
            if (src.HasProperty("_BaseTex")) Consider(src.GetTexture("_BaseTex"));
            if (src.HasProperty("_BaseMap")) Consider(src.GetTexture("_BaseMap"));
            if (src.HasProperty("_ShadeTex")) Consider(src.GetTexture("_ShadeTex"));
            if (src.HasProperty("_BumpMap")) Consider(src.GetTexture("_BumpMap"));
            if (src.HasProperty("_NormalTex")) Consider(src.GetTexture("_NormalTex"));
            if (src.HasProperty("_RimTex")) Consider(src.GetTexture("_RimTex"));
            if (src.HasProperty("_SpecularMap")) Consider(src.GetTexture("_SpecularMap"));
            if (src.HasProperty("_MaskTex")) Consider(src.GetTexture("_MaskTex"));
            if (src.HasProperty("_RimEffectTex")) Consider(src.GetTexture("_RimEffectTex"));
            Consider(src.mainTexture);

            try
            {
                var names = src.GetTexturePropertyNames();
                for (var i = 0; i < names.Length; i++)
                    Consider(src.GetTexture(names[i]));
            }
            catch
            {
                // ignore
            }

            return best;
        }

        private static bool IsPlaceholderTex(Texture t)
        {
            if (t == null)
                return true;
            var n = t.name ?? "";
            if (ReferenceEquals(t, Texture2D.whiteTexture) || ReferenceEquals(t, Texture2D.blackTexture))
                return true;
            if (n.IndexOf("UnityWhite", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("UnityBlack", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Default-Particle", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            // bare "black" / "white" placeholders from recovered mats
            if (string.Equals(n, "black", System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "white", System.StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static bool LooksLikeRimLut(Texture t)
        {
            if (IsPlaceholderTex(t))
                return false;
            var n = t.name ?? "";
            return n.IndexOf("FO_RIM", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("rim", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool LooksLikeSpecularMap(Texture t)
        {
            if (IsPlaceholderTex(t))
                return false;
            var n = t.name ?? "";
            // SPmap only — bodyskin often mis-slots bs_b into _SpecularMap (F8 evidence).
            if (n.IndexOf("SPmap", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (n.IndexOf("_bs", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            if (n.IndexOf("Rmask", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return false;
        }

        private static bool LooksLikeRimMask(Texture t)
        {
            if (IsPlaceholderTex(t))
                return false;
            var n = t.name ?? "";
            return n.IndexOf("Rmask", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool LooksLikeFaceShade(Texture t)
        {
            if (IsPlaceholderTex(t))
                return false;
            var n = t.name ?? "";
            // face_sd maps only; never Rmask/bs_b as shade multiply on body.
            if (n.IndexOf("Rmask", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            if (n.IndexOf("_bs", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return n.IndexOf("_sd", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("face_sd", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void TryCopyTex(Material src, Material dst, string prop)
        {
            if (src == null || dst == null || string.IsNullOrEmpty(prop))
                return;
            if (!src.HasProperty(prop) || !dst.HasProperty(prop))
                return;
            var t = src.GetTexture(prop);
            if (t != null)
                dst.SetTexture(prop, t);
        }

        private static void ApplyPrismBridgeDefaults(Material src, Material dst)
        {
            if (dst == null)
                return;
            using var authoredWardrobeAlpha = new RecoveredPrismClothingRenderState.Scope(dst, src);

            if (dst.HasProperty("_ZTest"))
                dst.SetFloat("_ZTest", (float)CompareFunction.Always);
            if (dst.HasProperty("_ZWrite"))
                dst.SetFloat("_ZWrite", 0f);
            if (dst.HasProperty("_Cull"))
                dst.SetFloat("_Cull", (float)CullMode.Off);
            if (dst.HasProperty("_UseAlphaClip"))
                dst.SetFloat("_UseAlphaClip", 0f);
            if (dst.HasProperty("_AlphaCutoff"))
                dst.SetFloat("_AlphaCutoff", 0f);
            if (dst.HasProperty("_BlendSrcFactor"))
                dst.SetFloat("_BlendSrcFactor", (float)BlendMode.One);
            if (dst.HasProperty("_BlendDstFactor"))
                dst.SetFloat("_BlendDstFactor", (float)BlendMode.Zero);

            if (dst.HasProperty("_Color"))
                dst.SetColor("_Color", Color.white);
            if (dst.HasProperty("_BaseColor"))
                dst.SetColor("_BaseColor", Color.white);
            dst.color = Color.white;

            if (dst.HasProperty("_PersonalLight"))
                dst.SetColor("_PersonalLight", RecoveredPrismShaderGlobals.PersonalLightNeutral);
            if (dst.HasProperty("_AmbientColor"))
                dst.SetColor("_AmbientColor", new Color(0.85f, 0.88f, 1f, 1f));
            // Soft NPR: show _col albedo clearly; light fallback lives in shader for endCamera.
            if (dst.HasProperty("_ShadeOn"))
                dst.SetFloat("_ShadeOn", 0.35f);
            if (dst.HasProperty("_LightInfluence"))
                dst.SetFloat("_LightInfluence", 0.35f);
            if (dst.HasProperty("_NprStrength"))
                dst.SetFloat("_NprStrength", 0.55f);
            if (dst.HasProperty("_AmbientFloor"))
                dst.SetFloat("_AmbientFloor", 0.55f);
            if (dst.HasProperty("_ShadowStrength"))
                dst.SetFloat("_ShadowStrength", 0.28f);
            if (dst.HasProperty("_GameColorStrength"))
                dst.SetFloat("_GameColorStrength", 1.0f);
            if (dst.HasProperty("_GameShadowLift"))
                dst.SetFloat("_GameShadowLift", 0.75f);
            if (dst.HasProperty("_GameSaturation"))
                dst.SetFloat("_GameSaturation", 1.15f);
            if (dst.HasProperty("_GameUseMaterialColorBase"))
                dst.SetFloat("_GameUseMaterialColorBase", 0f);
            if (dst.HasProperty("_ShadeEffect"))
                dst.SetFloat("_ShadeEffect", 0.28f);

            // Rim / spec only when PATH3-proven maps are bound (see CopyGameTexturesToBridge).
            var hasRimLut = false;
            var hasRimMask = false;
            var hasSp = false;
            var hasFaceSd = false;
            if (dst.HasProperty("_RimTex"))
            {
                var rt = dst.GetTexture("_RimTex");
                hasRimLut = rt != null && (LooksLikeRimLut(rt) || ReferenceEquals(rt, Texture2D.whiteTexture));
            }
            if (dst.HasProperty("_RimEffectTex"))
            {
                var rm = dst.GetTexture("_RimEffectTex");
                hasRimMask = rm != null && LooksLikeRimMask(rm);
            }
            if (dst.HasProperty("_SpecularMap"))
            {
                var st = dst.GetTexture("_SpecularMap");
                hasSp = st != null && LooksLikeSpecularMap(st);
            }
            if (dst.HasProperty("_ShadeTex"))
            {
                var sd = dst.GetTexture("_ShadeTex");
                hasFaceSd = sd != null && LooksLikeFaceShade(sd);
            }

            var hasRim = hasRimLut || hasRimMask;

            if (dst.HasProperty("_SpecularIntensity"))
                dst.SetFloat("_SpecularIntensity", hasSp ? 0.55f : 0f);
            if (dst.HasProperty("_RimIntensity"))
                dst.SetFloat("_RimIntensity", hasRim ? (hasRimLut && !hasRimMask ? 0.55f : 0.45f) : 0.08f);
            if (dst.HasProperty("_RimPower"))
                dst.SetFloat("_RimPower", hasRim ? 2.4f : 3.0f);
            if (dst.HasProperty("_RimColor") && hasRim && !hasRimLut)
                dst.SetColor("_RimColor", new Color(0.92f, 0.94f, 1f, 1f));
            // face_sd: allow mild shade multiply so face has light/dark separation
            if (hasFaceSd && dst.HasProperty("_ShadeOn"))
                dst.SetFloat("_ShadeOn", 0.55f);

            // PATH3: material _PersonalLight uses same (0.5)*2 encoding as game SB / PrismToon default.
            // Do not warm-boost — that fought capture PL=0.5 and crushed albedo.
            if (dst.HasProperty("_PersonalLight"))
                dst.SetColor("_PersonalLight", RecoveredPrismShaderGlobals.PersonalLightNeutral);
            if (dst.HasProperty("_AmbientColor"))
                dst.SetColor("_AmbientColor", new Color(0.72f, 0.74f, 0.78f, 1f));

            // Neutral shade ramps — never import game NPR dark as shadow (crushes body).
            if (dst.HasProperty("_BrightColor"))
                dst.SetColor("_BrightColor", Color.white);
            if (dst.HasProperty("_DarkColor"))
                dst.SetColor("_DarkColor", new Color(0.68f, 0.66f, 0.7f, 1f));
            if (dst.HasProperty("_ShadowColor"))
                dst.SetColor("_ShadowColor", new Color(0.72f, 0.72f, 0.76f, 1f));

            // Costume chroma: mild only when _col is gray; chromatic maps keep texture.
            ApplyCostumeTintFromGameDark(src, dst);

            var sn = dst.shader != null ? dst.shader.name ?? "" : "";
            if (sn.IndexOf("Hair", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (dst.HasProperty("_ShadowStrength"))
                    dst.SetFloat("_ShadowStrength", 0.35f);
                if (dst.HasProperty("_ShadeEffect"))
                    dst.SetFloat("_ShadeEffect", 0.3f);
                if (dst.HasProperty("_LightInfluence"))
                    dst.SetFloat("_LightInfluence", 0.4f);
                if (dst.HasProperty("_GameSaturation"))
                    dst.SetFloat("_GameSaturation", 1.05f);
                if (dst.HasProperty("_AmbientFloor"))
                    dst.SetFloat("_AmbientFloor", 0.5f);
                // Reset costume tint for real hair (ApplyCostumeTint skips by name; keep white).
                if (dst.HasProperty("_BaseColor"))
                    dst.SetColor("_BaseColor", Color.white);
                dst.color = Color.white;
                if (hasRim && dst.HasProperty("_RimIntensity"))
                    dst.SetFloat("_RimIntensity", 0.65f);
            }
            else if (sn.IndexOf("Face", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (dst.HasProperty("_LightInfluence"))
                    dst.SetFloat("_LightInfluence", 0.28f);
                if (dst.HasProperty("_AmbientFloor"))
                    dst.SetFloat("_AmbientFloor", 0.62f);
                if (hasRim && dst.HasProperty("_RimIntensity"))
                    dst.SetFloat("_RimIntensity", 0.35f);
            }

            if (_bodyTexDiagCount < 4)
                LogBodyTextureDiag(src, dst, ResolveMainColorTexture(src));
        }

        /// <summary>
        /// Anim2D3D _DarkColor "Dark Color (Diffuse)": costume accent, not full albedo replace.
        /// v63: chromatic _col maps keep texture (mode0 mild hue). mode2 only for gray value maps.
        /// Hair never. Zbias: mild only.
        /// </summary>
        private static void ApplyCostumeTintFromGameDark(Material src, Material dst)
        {
            if (src == null || dst == null || !src.HasProperty("_DarkColor"))
                return;

            var matName = (src.name ?? "").ToLowerInvariant();
            var isRealHair = (matName.Contains("hair") || matName.Contains("kami") || matName.Contains("wig")) &&
                             !matName.Contains("dress") && !matName.Contains("cloth") && !matName.Contains("zbias");
            if (isRealHair)
                return;

            var d = src.GetColor("_DarkColor");
            var mx = d.maxColorComponent;
            if (mx < 0.04f)
                return;
            var mn = Mathf.Min(d.r, Mathf.Min(d.g, d.b));
            var sat = (mx - mn) / Mathf.Max(mx, 1e-4f);
            if (sat < 0.10f)
                return;

            var isZbias = matName.Contains("zbias") || matName.Contains("opacity");
            var isDress = matName.Contains("dress") || matName.Contains("cloth") || matName.Contains("skirt") ||
                          matName.Contains("coat") || matName.Contains("sleeve") || matName.Contains("ribbon");
            var main = ResolveMainColorTexture(src);
            var trustCol = LooksLikeColorMap(main);

            var hue = new Color(d.r / mx, d.g / mx, d.b / mx, 1f);
            Color diffuse;
            float combineMode = 0f;

            if (trustCol)
            {
                // Keep Dress_*_col / skin_*_col detail; DarkColor is only a mild costume nudge.
                var strength = isZbias ? 0.12f : (isDress ? 0.2f : 0.16f);
                if (mx < 0.34f && sat >= 0.25f)
                    strength = Mathf.Min(0.32f, strength + 0.08f); // dark red dress accent
                diffuse = Color.Lerp(Color.white, hue, strength);
                combineMode = 0f;
            }
            else if (mx < 0.34f && sat >= 0.18f && (isDress || !isZbias))
            {
                // Gray / missing col — dye from DarkColor so costume still readable
                var peak = Mathf.Lerp(0.88f, 0.98f, Mathf.Clamp01(sat));
                var scale = peak / mx;
                diffuse = new Color(
                    Mathf.Min(1f, d.r * scale),
                    Mathf.Min(1f, d.g * scale),
                    Mathf.Min(1f, d.b * scale),
                    1f);
                combineMode = 2f;
            }
            else if (isZbias || mx >= 0.34f)
            {
                diffuse = Color.Lerp(Color.white, hue, 0.18f);
                combineMode = 0f;
            }
            else
            {
                var peak = Mathf.Lerp(0.8f, 0.92f, Mathf.Clamp01(sat));
                var scale = peak / Mathf.Max(mx, 0.05f);
                diffuse = new Color(
                    Mathf.Min(1f, d.r * scale),
                    Mathf.Min(1f, d.g * scale),
                    Mathf.Min(1f, d.b * scale),
                    1f);
                combineMode = 0f;
            }

            if (dst.HasProperty("_CombineMode"))
                dst.SetFloat("_CombineMode", combineMode);
            if (dst.HasProperty("_Color"))
                dst.SetColor("_Color", diffuse);
            if (dst.HasProperty("_BaseColor"))
                dst.SetColor("_BaseColor", diffuse);
            dst.color = diffuse;
        }

        /// <summary>
        /// PATH3 heuristic: name looks like a real color map (not Rmask / SPmap / shade residual).
        /// </summary>
        private static bool LooksLikeColorMap(Texture t)
        {
            if (t == null)
                return false;
            var n = t.name ?? "";
            if (n.IndexOf("UnityWhite", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Default-Particle", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                ReferenceEquals(t, Texture2D.whiteTexture) ||
                ReferenceEquals(t, Texture2D.blackTexture))
                return false;
            if (n.IndexOf("Rmask", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("SPmap", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("_sd", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("_bs", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            if (n.IndexOf("_col", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (n.IndexOf("col", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            // Named albedo-ish maps from game dumps
            if (n.IndexOf("dress", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("skin", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("face", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("hair", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return t.width >= 64 && t.height >= 64;
        }

        private static void ApplyToonLiteBodyFromSource(Material src, Material solid)
        {
            var main = ResolveMainColorTexture(src);
            if (main == null)
                main = Texture2D.whiteTexture;

            solid.mainTexture = main;
            if (solid.HasProperty("_MainTex"))
                solid.SetTexture("_MainTex", main);
            if (solid.HasProperty("_BaseMap"))
                solid.SetTexture("_BaseMap", main);
            if (solid.HasProperty("_BaseColor"))
                solid.SetColor("_BaseColor", Color.white);

            solid.color = Color.white;
            if (solid.HasProperty("_Color"))
                solid.SetColor("_Color", Color.white);
            if (solid.HasProperty("_CombineMode"))
                solid.SetFloat("_CombineMode", 0f);

            ApplySourceMainTexST(src, solid, main);
            ApplyToonLiteBodyProps(src, solid);

            if (_bodyTexDiagCount < 4)
                LogBodyTextureDiag(src, solid, main);

            if (solid.HasProperty("_ZTest"))
                solid.SetFloat("_ZTest", (float)CompareFunction.Always);
            if (solid.HasProperty("_Cull"))
                solid.SetFloat("_Cull", (float)CullMode.Off);
        }


        /// <summary>
        /// Prefer real _col maps over UnityWhite / missing slots.
        /// </summary>
        private static Texture ResolveMainColorTexture(Material src)
        {
            if (src == null)
                return null;

            Texture best = null;
            var bestScore = -1;

            void Consider(Texture t)
            {
                if (t == null)
                    return;
                var n = t.name ?? "";
                if (n.IndexOf("UnityWhite", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Default-Particle", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return;
                if (ReferenceEquals(t, Texture2D.whiteTexture) || ReferenceEquals(t, Texture2D.blackTexture))
                    return;

                var score = 1;
                if (n.IndexOf("_col", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 5;
                if (n.IndexOf("col", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 2;
                if (n.IndexOf("dress", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 1;
                if (n.IndexOf("hair", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 1;
                if (n.IndexOf("skin", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 1;
                if (n.IndexOf("face", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 1;
                if (n.IndexOf("Rmask", System.StringComparison.OrdinalIgnoreCase) >= 0) score -= 4;
                if (n.IndexOf("SPmap", System.StringComparison.OrdinalIgnoreCase) >= 0) score -= 3;
                if (n.IndexOf("_sd", System.StringComparison.OrdinalIgnoreCase) >= 0) score -= 2;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = t;
                }
            }

            if (src.HasProperty("_MainTex"))
                Consider(src.GetTexture("_MainTex"));
            if (src.HasProperty("_BaseTex"))
                Consider(src.GetTexture("_BaseTex"));
            if (src.HasProperty("_BaseMap"))
                Consider(src.GetTexture("_BaseMap"));
            Consider(src.mainTexture);

            // Scan all texture slots — PATH3: only what is already on the mat.
            try
            {
                var names = src.GetTexturePropertyNames();
                for (var i = 0; i < names.Length; i++)
                    Consider(src.GetTexture(names[i]));
            }
            catch
            {
                // older API — ignore
            }

            return best;
        }

        private static int _bodyTexDiagCount;

        private static void LogBodyTextureDiag(Material src, Material dst, Texture main)
        {
            // Log a few mats so dress SPmap/Rmask shows up (first mat is often skin).
            if (_bodyTexDiagCount >= 4)
                return;
            _bodyTexDiagCount++;

            var sn = src != null ? src.name : "null";
            var sh = src != null && src.shader != null ? src.shader.name : "null";
            var dsh = dst != null && dst.shader != null ? dst.shader.name : "null";
            var tn = main != null ? main.name : "null";
            var tw = main != null ? main.width : 0;
            var th = main != null ? main.height : 0;
            var dark = src != null && src.HasProperty("_DarkColor") ? src.GetColor("_DarkColor").ToString("F3") : "n/a";
            var mode = dst != null && dst.HasProperty("_CombineMode") ? dst.GetFloat("_CombineMode").ToString("F0") : "?";
            var col = dst != null && dst.HasProperty("_Color") ? dst.GetColor("_Color").ToString("F3") : "?";
            var rimName = "-";
            var spName = "-";
            var maskName = "-";
            if (dst != null)
            {
                if (dst.HasProperty("_RimTex"))
                    rimName = dst.GetTexture("_RimTex") != null ? dst.GetTexture("_RimTex").name : "null";
                if (dst.HasProperty("_SpecularMap"))
                    spName = dst.GetTexture("_SpecularMap") != null ? dst.GetTexture("_SpecularMap").name : "null";
                if (dst.HasProperty("_RimEffectTex"))
                    maskName = dst.GetTexture("_RimEffectTex") != null ? dst.GetTexture("_RimEffectTex").name : "null";
            }
            Debug.Log("[RecoveredPrism] " + Marker + " bodyTex src=" + sn + " shader=" + sh +
                      " bridge=" + dsh +
                      " main=" + tn + " " + tw + "x" + th +
                      " dark=" + dark + " combine=" + mode + " color=" + col +
                      " rim=" + rimName + " sp=" + spName + " rmask=" + maskName);
        }

        /// <summary>
        /// Soft toon props for ViewerUnlit body (force-draw sole body path).
        /// Class-aware combine / lift / shade — keep chroma, lift dark game _col maps.
        /// </summary>
        private static void ApplyToonLiteBodyProps(Material source, Material dst)
        {
            if (dst == null)
                return;

            var kind = ClassifyForceBody(source);

            // Neutral shade sides (shader multiplies value; slight cool only)
            if (dst.HasProperty("_DarkColor"))
                dst.SetColor("_DarkColor", new Color(0.74f, 0.72f, 0.76f, 1f));
            if (dst.HasProperty("_BrightColor"))
                dst.SetColor("_BrightColor", new Color(1.06f, 1.05f, 1.04f, 1f));

            var shade = kind switch
            {
                ForceBodyKind.Hair => 0.32f,
                ForceBodyKind.Skin => 0.26f,
                ForceBodyKind.Face => 0.22f,
                _ => 0.28f
            };
            if (dst.HasProperty("_ShadeAmount"))
                dst.SetFloat("_ShadeAmount", shade);

            GetMainLight(out var lightPos, out _);
            if (dst.HasProperty("_LightDir"))
                dst.SetVector("_LightDir", lightPos);

            // ViewerUnlit floors PL.rgb to 0.85 — map capture 0.5 → unit via *2 encoding.
            // Prism/Toon|Hair: lerp(ambient, PL*2, a) with PL=0.5 is correct neutral.
            var sn = dst.shader != null ? dst.shader.name ?? "" : "";
            var isViewerUnlit = sn.IndexOf("ViewerUnlit", System.StringComparison.OrdinalIgnoreCase) >= 0;
            var personal = isViewerUnlit
                ? new Color(1f, 1f, 1f, 1f)
                : RecoveredPrismShaderGlobals.PersonalLightNeutral;
            if (source != null && source.HasProperty("_PersonalLight"))
            {
                var pl = source.GetColor("_PersonalLight");
                if (pl.maxColorComponent >= 0.15f && pl.a > 0.01f)
                {
                    if (isViewerUnlit)
                    {
                        // 0.5 → 1.0 for Unlit floor path
                        var boost = pl.maxColorComponent < 0.7f ? 2f : 1f;
                        personal = new Color(
                            Mathf.Clamp(pl.r * boost, 0.85f, 1.35f),
                            Mathf.Clamp(pl.g * boost, 0.85f, 1.35f),
                            Mathf.Clamp(pl.b * boost, 0.85f, 1.35f),
                            1f);
                    }
                    else
                    {
                        // Keep capture-style 0.5 encoding for Prism/Toon
                        personal = new Color(pl.r, pl.g, pl.b, pl.a > 0.01f ? pl.a : 0.5f);
                        if (personal.maxColorComponent < 0.15f)
                            personal = RecoveredPrismShaderGlobals.PersonalLightNeutral;
                    }
                }
            }
            if (dst.HasProperty("_PersonalLight"))
                dst.SetColor("_PersonalLight", personal);

            if (dst.HasProperty("_AlbedoLift"))
                dst.SetFloat("_AlbedoLift", EstimateAlbedoLift(kind));

            if (dst.HasProperty("_ChromaBoost"))
            {
                var boost = kind switch
                {
                    ForceBodyKind.Hair => 1.25f,
                    ForceBodyKind.Cloth => 1.35f,
                    ForceBodyKind.Skin => 1.1f,
                    ForceBodyKind.Face => 1.08f,
                    _ => 1.15f
                };
                dst.SetFloat("_ChromaBoost", boost);
            }

            // Defaults before class overrides — warm off-white so gray _col maps stay visible on gray stage
            if (dst.HasProperty("_CombineMode"))
                dst.SetFloat("_CombineMode", 0f);
            if (dst.HasProperty("_Color"))
                dst.SetColor("_Color", new Color(1f, 0.93f, 0.9f, 1f));
            dst.color = new Color(1f, 0.93f, 0.9f, 1f);

            switch (kind)
            {
                case ForceBodyKind.Hair:
                    if (dst.HasProperty("_CombineMode"))
                        dst.SetFloat("_CombineMode", 3f);
                    if (dst.HasProperty("_Color"))
                        dst.SetColor("_Color", Color.white);
                    dst.color = Color.white;
                    break;
                case ForceBodyKind.Skin:
                case ForceBodyKind.Face:
                    ApplySkinWarmIfNeeded(source, dst);
                    break;
                default:
                    ApplyCostumeTintFromGameDark(source, dst);
                    // Cloth: never mode2 when a real _col is bound — preserve texture.
                    if (dst.HasProperty("_Color"))
                    {
                        var c = dst.GetColor("_Color");
                        var mx = c.maxColorComponent;
                        var mn = Mathf.Min(c.r, Mathf.Min(c.g, c.b));
                        var sat = mx > 1e-4f ? (mx - mn) / mx : 0f;
                        var trustCol = LooksLikeColorMap(ResolveMainColorTexture(source));
                        if (sat < 0.08f && !trustCol)
                        {
                            var warm = new Color(0.95f, 0.86f, 0.82f, 1f);
                            dst.SetColor("_Color", warm);
                            dst.color = warm;
                            if (dst.HasProperty("_CombineMode"))
                                dst.SetFloat("_CombineMode", 2f);
                        }
                        else if (trustCol && dst.HasProperty("_CombineMode"))
                        {
                            // Ensure costume path didn't leave mode2 on a col map
                            if (dst.GetFloat("_CombineMode") > 1.5f)
                                dst.SetFloat("_CombineMode", 0f);
                        }
                    }
                    break;
            }
        }

        private enum ForceBodyKind { Cloth, Skin, Face, Hair, Other }

        private static ForceBodyKind ClassifyForceBody(Material source)
        {
            var mn = (source != null ? source.name ?? "" : "").ToLowerInvariant();
            var sn = (source != null && source.shader != null ? source.shader.name ?? "" : "").ToLowerInvariant();

            if ((mn.Contains("hair") || mn.Contains("kami") || mn.Contains("wig")) &&
                !mn.Contains("dress") && !mn.Contains("zbias") && !mn.Contains("cloth"))
                return ForceBodyKind.Hair;
            if (mn.Contains("face") || mn.Contains("cheek") || mn.Contains("mouth") ||
                mn.Contains("teeth") || mn.Contains("tongue") || mn.Contains("faceline"))
                return ForceBodyKind.Face;
            if ((mn.Contains("skin") || mn.Contains("bodyskin") || mn.Contains("body_skin")) &&
                !mn.Contains("dress"))
                return ForceBodyKind.Skin;
            // "body" alone can be dress body mesh — prefer skin only with skin token.
            if (mn.Contains("skin") && !mn.Contains("dress"))
                return ForceBodyKind.Skin;
            if (mn.Contains("dress") || mn.Contains("cloth") || mn.Contains("skirt") ||
                mn.Contains("coat") || mn.Contains("opacity") || mn.Contains("zbias") ||
                mn.Contains("sleeve") || mn.Contains("ribbon"))
                return ForceBodyKind.Cloth;
            if (sn.Contains("hair") && !mn.Contains("dress") && !mn.Contains("zbias"))
                return ForceBodyKind.Hair;
            return ForceBodyKind.Cloth;
        }

        private static float EstimateAlbedoLift(ForceBodyKind kind)
        {
            return kind switch
            {
                ForceBodyKind.Hair => 1.85f,
                ForceBodyKind.Face => 1.55f,
                ForceBodyKind.Skin => 1.75f,
                ForceBodyKind.Cloth => 2.1f,
                _ => 1.7f
            };
        }

        /// <summary>
        /// Skin: DarkColor often ~0.58 warm or gray 0.5. Force warm readable base;
        /// mode0 auto uses Color when MainTex is gray value map.
        /// </summary>
        private static void ApplySkinWarmIfNeeded(Material source, Material dst)
        {
            if (dst == null)
                return;

            var warm = new Color(1.0f, 0.78f, 0.7f, 1f);
            if (source != null && source.HasProperty("_DarkColor"))
            {
                var d = source.GetColor("_DarkColor");
                var mx = d.maxColorComponent;
                var mn = Mathf.Min(d.r, Mathf.Min(d.g, d.b));
                var sat = mx > 1e-4f ? (mx - mn) / mx : 0f;
                // Mild skin DarkColor (0.58,0.52,0.5) → lift to readable flesh
                if (mx > 0.35f && mx < 0.85f && sat >= 0.04f && d.r >= d.b)
                {
                    var scale = 0.95f / Mathf.Max(mx, 0.2f);
                    warm = new Color(
                        Mathf.Clamp01(d.r * scale * 1.05f),
                        Mathf.Clamp01(d.g * scale * 0.95f),
                        Mathf.Clamp01(d.b * scale * 0.88f),
                        1f);
                }
            }

            if (dst.HasProperty("_Color"))
            {
                dst.SetColor("_Color", warm);
                dst.color = warm;
            }
            if (dst.HasProperty("_PersonalLight"))
                dst.SetColor("_PersonalLight", RecoveredPrismShaderGlobals.PersonalLightNeutral);
            // v63: real face/skin _col → mild multiply; mode2 only for gray value maps
            if (dst.HasProperty("_CombineMode"))
            {
                var trustCol = LooksLikeColorMap(ResolveMainColorTexture(source));
                dst.SetFloat("_CombineMode", trustCol ? 0f : 2f);
            }
        }

        private static Material GetSolidFallbackMaterial()
        {
            if (_solidFallbackMaterial != null)
                return _solidFallbackMaterial;

            // Prefer local always-included unlit (CGPROGRAM / ObjectToClipPos) — reliable outside URP tags.
            var shader = PrismShaderBootstrap.ViewerUnlitShader;
            if (shader == null)
                shader = Shader.Find("Prism/ViewerUnlit");
            if (shader == null)
                shader = Shader.Find("Unlit/Texture");
            if (shader == null)
                shader = Shader.Find("Unlit/Color");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null)
                shader = Shader.Find("Sprites/Default");
            if (shader == null)
                return null;

            _solidFallbackMaterial = new Material(shader)
            {
                name = "PrismOriginalToonLiteBody",
                hideFlags = HideFlags.HideAndDontSave,
                enableInstancing = false
            };
            if (_solidFallbackMaterial.HasProperty("_ZTest"))
                _solidFallbackMaterial.SetFloat("_ZTest", (float)CompareFunction.Always);
            if (_solidFallbackMaterial.HasProperty("_Cull"))
                _solidFallbackMaterial.SetFloat("_Cull", (float)CullMode.Off);
            if (_solidFallbackMaterial.HasProperty("_ShadeAmount"))
                _solidFallbackMaterial.SetFloat("_ShadeAmount", 0.58f);
            return _solidFallbackMaterial;
        }

        private static void SanitizeMaterialOnce(Material material)
        {
            if (material == null)
                return;
            var id = material.GetInstanceID();
            if (!SanitizedMaterialIds.Add(id))
                return;
            SanitizeMaterialForViewer(material);
        }

        private static void SanitizeMaterialForViewer(Material material)
        {
            if (material == null || RecoveredPrismOriginalShaders.IsNativeMouthDetailMaterial(material) ||
                RecoveredPrismMaterialLighting.IsImportedToon(material) ||
                RecoveredPrismMaterialLighting.IsUmaFace(material))
                return;
            using var authoredWardrobeAlpha = new RecoveredPrismClothingRenderState.Scope(material);

            var preserveLighting = RecoveredPrismMaterialLighting.Preserve(material);

            var alphaFaceDetail = IsAlphaFaceDetailMaterial(material);
            if (alphaFaceDetail)
                material.EnableKeyword("_ALPHATEST_ON");
            else if (material.IsKeywordEnabled("_ALPHATEST_ON"))
                material.DisableKeyword("_ALPHATEST_ON");
            if (material.IsKeywordEnabled("_PRISM_RECEIVE_SELF_SHADOW"))
                material.DisableKeyword("_PRISM_RECEIVE_SELF_SHADOW");

            if (material.HasProperty("_UseAlphaClip"))
                material.SetFloat("_UseAlphaClip", alphaFaceDetail ? 1f : 0f);
            if (material.HasProperty("_AlphaClip"))
                material.SetFloat("_AlphaClip", alphaFaceDetail ? 1f : 0f);
            if (alphaFaceDetail && material.HasProperty("_Cutoff"))
                material.SetFloat("_Cutoff", 0.01f);
            // Body preview state (overlay). ApplyBodyDrawState re-applies per frame with path-aware cull.
            if (material.HasProperty("_ZWrite"))
                material.SetFloat("_ZWrite", 0f);
            // Always: force-draw is an overlay; reverse-Z / missing body depth often kills LessEqual.
            if (material.HasProperty("_ZTest"))
                material.SetFloat("_ZTest", (float)CompareFunction.Always);
            if (material.HasProperty("_Cull") && !alphaFaceDetail)
                material.SetFloat("_Cull", (float)_forceDrawBodyCull);
            // Stencil: Always so body draws without game mask writers. Outline uses _OutlineStencilComp.
            if (material.HasProperty("_StencilComp"))
                material.SetFloat("_StencilComp", (float)CompareFunction.Always);
            if (material.HasProperty("_OutlineStencilComp"))
                material.SetFloat("_OutlineStencilComp", (float)CompareFunction.Always);
            if (material.HasProperty("_CharacterIndex"))
                material.SetFloat("_CharacterIndex", IsFuyukoCharacterSlotMaterial(material)
                    ? RecoveredPrismShaderGlobals.FuyukoCharacterIndex : 0);
            // Missing game light chain: turn shade off and pin personal/light influence so albedo can show.
            if (!preserveLighting && material.HasProperty("_ShadeOn"))
                material.SetFloat("_ShadeOn", 0f);
            if (!preserveLighting && material.HasProperty("_ShadeEffect"))
                material.SetFloat("_ShadeEffect", 0f);
            // Path A lift uses low LightInfluence; don't leave Sanitize at 1 (crushes albedo).
            if (!preserveLighting && material.HasProperty("_LightInfluence"))
                material.SetFloat("_LightInfluence", PreferNativeAnim2D3DBody ? 0.12f : 1f);
            // Keep authored PL in recovered native materials; legacy bridge compensation only.
            if (!preserveLighting && material.HasProperty("_PersonalLight"))
                material.SetColor("_PersonalLight", RecoveredPrismShaderGlobals.PersonalLightNeutral);
            var isAuthoredMaskBlend = material.shader != null &&
                material.shader.name.IndexOf("NormalTextureMaskBlend", System.StringComparison.OrdinalIgnoreCase) >= 0;
            if (!preserveLighting && !isAuthoredMaskBlend && material.HasProperty("_Color"))
            {
                var c = material.GetColor("_Color");
                if (c.a <= 0.01f) c.a = 1f;
                if (c.maxColorComponent < 0.02f) c = Color.white;
                material.SetColor("_Color", c);
            }

            // Opaque blend for normal surfaces. MaskedRigid mouth interiors carry
            // meaningful transparent padding; forcing One/Zero turns it into the
            // large black band seen in the face probe.
            var shaderName = material.shader != null ? material.shader.name : "";
            var preserveAlpha =
                shaderName.IndexOf("MaskedRigid", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                shaderName.IndexOf("MaskTexture", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                alphaFaceDetail;
            if (!isAuthoredMaskBlend && material.HasProperty("_BlendSrcFactor"))
                material.SetFloat(
                    "_BlendSrcFactor",
                    (float)(preserveAlpha ? BlendMode.SrcAlpha : BlendMode.One));
            if (!isAuthoredMaskBlend && material.HasProperty("_BlendDstFactor"))
                material.SetFloat(
                    "_BlendDstFactor",
                    (float)(preserveAlpha ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));

            // Body skin is assigned during DressMeta assembly from the
            // current character. Do not override it from the albedo name.
            PrismCharacterSkinColors.ApplyFaceSurface(material);
            ApplyFrame1158FuyukoSkinCapture(material);

            material.enableInstancing = false;
        }

        private static void ApplyFrame1158FuyukoSkinCapture(Material material)
        {
            if (CharacterLoader.Instance?.CurrentCharacterId != "18" || material == null || material.shader == null ||
                !string.Equals(material.shader.name, "Anim2D3D/CharacterOutline", System.StringComparison.OrdinalIgnoreCase))
                return;

            // AssembleCharacter.SetSkinColor takes Character (not Costume) and
            // supplies character-level body/face colors. The captured EID3554
            // values therefore apply to Fuyuko's body skin on every outfit,
            // including 2220, whose serialized material keeps neutral 0.5 colors.
            var isBodySkin = IsFrame1158FuyukoSkinTexture(material, "18_bodyskin_");
            var isFace = IsFrame1158FuyukoFaceMaterial(material);
            if (!isBodySkin && !isFace)
                return;

            // RenderDoc frame1158 EID3554 is the body-skin draw; EID3571 is the
            // face draw. Restore their distinct captured UnityPerMaterial values.
            var beforeDark = material.HasProperty("_DarkColor") ? material.GetVector("_DarkColor") : Vector4.zero;
            var beforeBright = material.HasProperty("_BrightColor") ? material.GetVector("_BrightColor") : Vector4.zero;
            var beforeShadeOn = material.HasProperty("_ShadeOn") ? material.GetFloat("_ShadeOn") : -1f;
            var beforeShadeEffect = material.HasProperty("_ShadeEffect") ? material.GetFloat("_ShadeEffect") : -1f;
            var beforeLightInfluence = material.HasProperty("_LightInfluence") ? material.GetFloat("_LightInfluence") : -1f;
            var beforeCharacterIndex = material.HasProperty("_CharacterIndex") ? material.GetFloat("_CharacterIndex") : -1f;

            if (material.HasProperty("_Color"))
                material.SetVector("_Color", Vector4.one);
            if (material.HasProperty("_DarkColor"))
                RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_DarkColor", isBodySkin
                    ? new Vector4(104f / 255f, 70f / 255f, 67f / 255f, 1f)
                    : new Vector4(104f / 255f, 71f / 255f, 69f / 255f, 1f));
            if (material.HasProperty("_BrightColor"))
                RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_BrightColor", isBodySkin
                    ? new Vector4(128f / 255f, 126f / 255f, 124f / 255f, 1f)
                    : new Vector4(128f / 255f, 128f / 255f, 128f / 255f, 1f));
            if (material.HasProperty("_OutlineColor"))
                RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_OutlineColor", new Vector4(111f / 255f, 88f / 255f, 77f / 255f, 1f));
            if (material.HasProperty("_ShadeOn"))
                material.SetFloat("_ShadeOn", isBodySkin ? 1f : 0f);
            if (material.HasProperty("_ShadeEffect"))
                material.SetFloat("_ShadeEffect", 1f);
            if (material.HasProperty("_LightInfluence"))
                material.SetFloat("_LightInfluence", 1f);
            // EID3554/EID3571 were both drawn from game character slot 3.
            // LiftNativeAnim2D3DBodyMaterial also sets this index for the force-draw path.
            if (material.HasProperty("_CharacterIndex"))
                material.SetFloat("_CharacterIndex", 3f);

            // The game's CharacterLighting globals are also exposed as bridge
            // material properties. Restore the same frame-1158 values locally so
            // the viewer's material override cannot mask the recovered globals.
            if (material.HasProperty("_RimPower"))
                material.SetFloat("_RimPower", 3.7f);
            if (material.HasProperty("_RimIntensity"))
                material.SetFloat("_RimIntensity", 3.9f);
            if (material.HasProperty("_RimWidth"))
                material.SetFloat("_RimWidth", 0f);
            if (material.HasProperty("_RimSpread"))
                material.SetFloat("_RimSpread", 0f);
            if (material.HasProperty("_RimColor"))
                material.SetVector("_RimColor", Vector4.one);
            if (material.HasProperty("_RimLightDirection"))
                material.SetVector("_RimLightDirection", new Vector4(0.9611874f, 0.2758964f, 0f, 0f));
            if (material.HasProperty("_RimFeather"))
                material.SetFloat("_RimFeather", 0.6f);
            if (material.HasProperty("_RimDiffuseRate"))
                material.SetFloat("_RimDiffuseRate", 1f);
            if (material.HasProperty("_RimBorder"))
                material.SetFloat("_RimBorder", 0f);
            if (material.HasProperty("_RimBlur"))
                material.SetFloat("_RimBlur", 0.65f);
            if (material.HasProperty("_RimAntiAlias"))
                material.SetFloat("_RimAntiAlias", 0f);

            Debug.Log("[RecoveredPrism] applied frame1158 EID" + (isBodySkin ? "3554" : "3571") + " skin colors to " + material.name +
                      " dark=" + beforeDark.ToString("F3") + "->" + material.GetVector("_DarkColor").ToString("F3") +
                      " bright=" + beforeBright.ToString("F3") + "->" + material.GetVector("_BrightColor").ToString("F3") +
                      " shadeOn=" + beforeShadeOn.ToString("F2") + "->" + material.GetFloat("_ShadeOn").ToString("F2") +
                      " shadeEffect=" + beforeShadeEffect.ToString("F2") + "->" + material.GetFloat("_ShadeEffect").ToString("F2") +
                      " lightInfluence=" + beforeLightInfluence.ToString("F2") + "->" + material.GetFloat("_LightInfluence").ToString("F2") +
                      " characterIndex=" + beforeCharacterIndex.ToString("F2") + "->" + material.GetFloat("_CharacterIndex").ToString("F2"));
        }

        private static bool IsFrame1158FuyukoSkinTexture(Material material, string prefix)
        {
            // M_face is shared by every character. Use the character-specific
            // albedo actually bound to the draw, never the generic material name.
            var albedo = material != null && material.HasProperty("_MainTex")
                ? material.GetTexture("_MainTex") : null;
            return albedo != null && albedo.name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsFrame1158FuyukoFaceMaterial(Material material)
        {
            return material != null &&
                   (string.Equals(material.name, "M_face", System.StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(material.name, "M_face (Instance)", System.StringComparison.OrdinalIgnoreCase)) &&
                   IsFrame1158FuyukoSkinTexture(material, "18_face_");
        }

        private static bool IsFuyukoCharacterSlotMaterial(Material material)
        {
            if (material == null || material.shader == null ||
                !string.Equals(material.shader.name, "Anim2D3D/CharacterOutline", System.StringComparison.OrdinalIgnoreCase))
                return false;

            return IsFrame1158FuyukoSkinTexture(material, "18_bodyskin_") ||
                   IsFrame1158FuyukoFaceMaterial(material);
        }

        private static bool IsAlphaFaceDetailMaterial(Material material)
        {
            if (material == null || RecoveredPrismOriginalShaders.IsNativeMouthDetailMaterial(material))
                return false;
            var key = (material.name ?? "").ToLowerInvariant();
            return key.Contains("faceline") ||
                   key.Contains("mouthline") ||
                   key.Contains("eyebrow") ||
                   key.Contains("eyelash") ||
                   key.Contains("faceop") ||
                   key.Contains("cheek") ||
                   key.Contains("teeth") ||
                   key.Contains("tongue");
        }

        private static List<DrawItem> GetCachedDrawItems()
        {
            var frame = Time.frameCount;
            var needRebuild =
                DrawListVersion != _cachedListVersion ||
                frame - _cachedFrame >= CollectIntervalFrames ||
                CachedItems.Count == 0;

            if (!needRebuild)
                return CachedItems;

            // Periodic rebuilds need the same hand-off as explicit invalidation:
            // release the old set before collecting and suppressing the new set.
            ClearUrpSuppressionForForceDrawRenderers();
            CachedItems.Clear();
            CollectAnim2D3DDrawItems(CachedItems);
            if (RespectMaterialRenderQueue)
            {
                for (var i=0; i<CachedItems.Count; i++) CachedItems[i].Sequence=i;
                CachedItems.Sort((a,b)=>
                {
                    var order=a.Material.renderQueue.CompareTo(b.Material.renderQueue);
                    if (PrismSdPreview.RenderRoot != null)
                    {
                        if (order == 0)
                            order = UsesBlending(a.Material).CompareTo(UsesBlending(b.Material));
                        return order != 0 ? order : a.Sequence.CompareTo(b.Sequence);
                    }
                    // ApplyBodyDrawState makes facial alpha details non-depth-writing.
                    // Resolve opaque depth first within the same material queue.
                    if(order==0) order=IsAlphaFaceDetailMaterial(a.Material).CompareTo(IsAlphaFaceDetailMaterial(b.Material));
                    return order!=0 ? order : a.Sequence.CompareTo(b.Sequence);
                });
            }
            _cachedListVersion = DrawListVersion;
            _cachedFrame = frame;
            return CachedItems;
        }

        private static bool UsesBlending(Material material) =>
            material.HasProperty("_BlendDstFactor") && material.GetFloat("_BlendDstFactor") != (float)BlendMode.Zero;

        private static void CollectAnim2D3DDrawItems(List<DrawItem> result)
        {
            // Only character roots — never whole-scene FindObjects (scene props freeze collect).
            var loader = CharacterLoader.Instance;
            if (loader?.HomeMvActors is { } actors)
            {
                foreach (var actor in actors) AppendCharacterDrawItems(result, actor.CurrentModel, actor);
                return;
            }

            var roots = new List<GameObject>(8);
            if (loader != null)
            {
                CollectCharacterRoots(loader, roots);
            }

            if (roots.Count == 0)
            {
                // Fallback: limited global scan if loader not ready.
                var renderers = Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                for (var r = 0; r < renderers.Length; r++)
                    TryAppendRenderer(result, renderers[r], loader);
                return;
            }

            for (var i = 0; i < roots.Count; i++)
                AppendCharacterDrawItems(result, roots[i], loader);
        }

        private static void AppendCharacterDrawItems(List<DrawItem> result, GameObject root, CharacterLoader owner)
        {
            if (root == null) return;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(false))
                TryAppendRenderer(result, renderer, owner);
        }

        private static void CollectCharacterRoots(CharacterLoader loader, List<GameObject> roots)
        {
            if (PrismSdPreview.RenderRoot != null)
            {
                roots.Add(PrismSdPreview.RenderRoot);
                return;
            }
            // Prefer the live character hierarchy only (Body/Head/Hair under model root).
            var model = loader.CurrentModel;
            if (model != null)
            {
                roots.Add(model);
                return;
            }

            if (loader.CurrentHead != null)
                roots.Add(loader.CurrentHead);
            if (loader.CurrentScene != null)
            {
                // never force-draw whole scene props for original character path
            }
        }

        private static void TryAppendRenderer(List<DrawItem> result, Renderer renderer, CharacterLoader characterLoader)
        {
            if (renderer == null || renderer.gameObject == null || !renderer.gameObject.activeInHierarchy)
                return;
            if (PrismSdPreview.RenderRoot == null && characterLoader != null &&
                (characterLoader.IsHeadBlushSuppressed(renderer) ||
                characterLoader.IsCostumeFacePaintSuppressed(renderer)))
                return;
            // enabled may be false if URP path was disabled; still force-draw Anim2D3D mats.
            if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer))
                return;

            renderer.GetSharedMaterials(MaterialScratch);
            if (MaterialScratch.Count == 0)
                return;

            var subMeshCount = GetSubMeshCount(renderer);
            var materialCount = MaterialScratch.Count;
            var drawCount = Mathf.Max(subMeshCount, materialCount);

            for (var submesh = 0; submesh < drawCount; submesh++)
            {
                var matIndex = submesh < materialCount ? submesh : materialCount - 1;
                var material = MaterialScratch[matIndex];
                if (material == null || material.shader == null)
                    continue;

                if (PrismSdPreview.TryGetAuthoredPass(material, out var sdPass))
                {
                    // Unity applies excess material slots to the final submesh.
                    var meshSlot = Mathf.Min(submesh, subMeshCount - 1);
                    result.Add(new DrawItem { Renderer = renderer, Material = material, Submesh = meshSlot,
                        Pass = sdPass, IsColorPass = true });
                    if (material.HasProperty("_OutlineWidth") && material.GetFloat("_OutlineWidth") > 0f)
                        TryAppendOutlinePass(result, renderer, material, meshSlot, material.passCount);
                    continue;
                }

                var shaderName = material.shader.name;
                var isAnim2D3D =
                    !string.IsNullOrEmpty(shaderName) &&
                    shaderName.IndexOf(
                        "Anim2D3D",
                        System.StringComparison.OrdinalIgnoreCase) >= 0;
                var isEyeBridge =
                    !string.IsNullOrEmpty(shaderName) &&
                    shaderName.IndexOf(
                        "Prism/EyeBall",
                        System.StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isAnim2D3D && !isEyeBridge)
                    continue;

                if (shaderName.IndexOf("FakeShadow", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                // Skip mask/cavity meshes entirely so they never enter force-draw
                // inventory (and never get forceRenderingOff / color-composited).
                if (IsMouthMaskOrCavitySurface(renderer, material))
                    continue;

                AppendPassDraws(result, renderer, material, submesh);
            }
        }

        private static int GetSubMeshCount(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null)
                return Mathf.Max(1, smr.sharedMesh.subMeshCount);
            if (renderer is MeshRenderer)
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null)
                    return Mathf.Max(1, filter.sharedMesh.subMeshCount);
            }

            return 1;
        }

        private static void AppendPassDraws(List<DrawItem> result, Renderer renderer, Material material, int submesh)
        {
            if (IsEyeBridge(material))
            {
                // ExportAlbedo only writes textures for FBX. It deliberately
                // ignores depth and stencil and must never draw into the camera.
                var forward = material.FindPass("ForwardUnlit");
                if (forward >= 0)
                    result.Add(new DrawItem { Renderer = renderer, Material = material, Submesh = submesh,
                        Pass = forward, IsColorPass = true });
                else if (!_missingEyeForwardPassLogged)
                {
                    _missingEyeForwardPassLogged = true;
                    Debug.LogError("[EyeStencil] Prism/EyeBall is missing its ForwardUnlit pass");
                }
                return;
            }

            var shader = material.shader;
            var passCount = shader != null ? shader.passCount : 0;
            if (passCount <= 0)
                return;

            var addedBody = false;
            for (var i = 0; i < PreferredPassNames.Length; i++)
            {
                var passName = PreferredPassNames[i];
                var passIndex = material.FindPass(passName);
                if (passIndex < 0 || passIndex >= passCount)
                    continue;

                result.Add(new DrawItem
                {
                    Renderer = renderer,
                    Material = material,
                    Submesh = submesh,
                    Pass = passIndex,
                    IsColorPass = true
                });
                addedBody = true;
                // Only one body pass (FORWARD preferred). Do not also add pass_0.
                break;
            }

            if (addedBody)
            {
                TryAppendOutlinePass(result, renderer, material, submesh, passCount);
                return;
            }

            // CharacterUnlit-Bloom etc: FindPass(FORWARD)=-1. Draw color-like passes by index.
            // Skip depth/shadow/bloom/reflection utility passes (OUTLINE still skipped here).
            for (var pass = 0; pass < passCount; pass++)
            {
                var passName = SafeGetPassName(material, pass);
                if (ShouldSkipForceDrawPass(passName, pass, passCount))
                    continue;

                result.Add(new DrawItem
                {
                    Renderer = renderer,
                    Material = material,
                    Submesh = submesh,
                    Pass = pass,
                    IsColorPass = !IsOutlinePassName(passName)
                });
                addedBody = true;
            }

            if (addedBody)
            {
                TryAppendOutlinePass(result, renderer, material, submesh, passCount);
                return;
            }

            // Absolute last resort: pass 0 only.
            result.Add(new DrawItem
            {
                Renderer = renderer,
                Material = material,
                Submesh = submesh,
                Pass = 0,
                IsColorPass = true
            });
            TryAppendOutlinePass(result, renderer, material, submesh, passCount);
        }

        private static void TryAppendOutlinePass(
            List<DrawItem> result, Renderer renderer, Material material, int submesh, int passCount)
        {
            if (!ForceDrawOutline || material == null || passCount <= 0)
                return;

            for (var i = 0; i < OutlinePassNames.Length; i++)
            {
                var passName = OutlinePassNames[i];
                var passIndex = material.FindPass(passName);
                if (passIndex < 0 || passIndex >= passCount)
                    continue;

                DrawItem surface = null;
                for (var j = result.Count - 1; j >= 0; j--)
                {
                    var existing = result[j];
                    if (existing.Renderer != renderer || !ReferenceEquals(existing.Material, material) ||
                        existing.Submesh != submesh)
                        continue;
                    if (!existing.IsColorPass && existing.Pass == passIndex)
                        return;
                    if (existing.IsColorPass)
                        surface = existing;
                }

                var outline = new DrawItem
                {
                    Renderer = renderer,
                    Material = material,
                    Submesh = submesh,
                    Pass = passIndex
                };
                if (surface != null) surface.Outline = outline;
                result.Add(outline);
                return;
            }
        }

        private static bool IsOutlinePassName(string passName)
        {
            return !string.IsNullOrEmpty(passName) &&
                   passName.IndexOf("OUTLINE", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool ShouldSkipForceDrawPass(string passName, int passIndex, int passCount)
        {
            if (string.IsNullOrEmpty(passName))
            {
                // Unnamed: keep pass 0, skip later unnamed utility slots if many passes.
                return passIndex > 0 && passCount > 2;
            }

            for (var i = 0; i < SkipPassNameTokens.Length; i++)
            {
                if (passName.IndexOf(SkipPassNameTokens[i], System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            return false;
        }

        private static string SafeGetPassName(Material material, int passIndex)
        {
            if (material == null)
                return null;
            try
            {
                // Unity 6 Material.GetPassName exists on Material in some builds.
                return material.GetPassName(passIndex);
            }
            catch
            {
                return "pass_" + passIndex;
            }
        }

        private static void MaybeLogPassDiagnostics(List<DrawItem> items, Camera cam)
        {
            if (_loggedPassTags)
                return;

            _loggedPassTags = true;

            var seenShaders = new HashSet<string>();
            var sb = new StringBuilder(2048);
            var smrCount = 0;
            var bodyCount = 0;
            var outlineCount = 0;
            var bakeVerts = 0;
            var bakeSample = "";
            var worldCenter = Vector3.zero;
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i].IsColorPass)
                    bodyCount++;
                else
                    outlineCount++;
                if (items[i].Renderer is SkinnedMeshRenderer smr0)
                {
                    smrCount++;
                    var baked = GetOrBakeMesh(smr0);
                    if (baked != null && baked.vertexCount > bakeVerts)
                    {
                        bakeVerts = baked.vertexCount;
                        var m = GetBakeDrawMatrix(smr0);
                        worldCenter = m.MultiplyPoint3x4(baked.bounds.center);
                        bakeSample = smr0.name + " v=" + baked.vertexCount +
                                     " sm=" + baked.subMeshCount +
                                     " bounds=" + baked.bounds.size +
                                     " worldC=" + worldCenter.ToString("F2") +
                                     " smrEn=" + smr0.enabled +
                                     " forceOff=" + smr0.forceRenderingOff;
                    }
                }
            }

            sb.Append("[RecoveredPrism] ").Append(Marker)
                .Append(" force-draw items=").Append(items.Count)
                .Append(" body=").Append(bodyCount)
                .Append(" outline=").Append(outlineCount)
                .Append(" forceOutline=").Append(ForceDrawOutline)
                .Append(" preferUrp=").Append(PreferUrpAnim2D3DDraw)
                .Append(" path=").Append(UseEndCameraOverlay && !PreferUrpAnim2D3DDraw ? "endCamera-src" : (PreferUrpAnim2D3DDraw ? "urp-tag" : "renderGraph"))
                .Append(" mainTexProbe=").Append(DrawMainTexProbe)
                .Append(" solidFallback=").Append(DrawSolidFallbackFirst)
                .Append(" smr=").Append(smrCount)
                .Append(" bakeSample=").Append(string.IsNullOrEmpty(bakeSample) ? "none" : bakeSample);
            if (cam != null)
                sb.Append(" cam=").Append(cam.transform.position.ToString("F2"))
                  .Append(" look=").Append(cam.transform.forward.ToString("F2"));
            sb.Append(" unique shaders:\n");

            var shaderBudget = 0;
            var matBudget = 0;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Material == null || item.Material.shader == null)
                    continue;

                // Log a few color-pass mats with DarkColor for costume debug.
                if (item.IsColorPass && matBudget < 8)
                {
                    var m = item.Material;
                    Texture mt = null;
                    if (m.HasProperty("_MainTex")) mt = m.GetTexture("_MainTex");
                    var dc = m.HasProperty("_DarkColor") ? m.GetColor("_DarkColor").ToString("F3") : "-";
                    sb.Append("  mat='").Append(m.name)
                        .Append("' sh='").Append(m.shader.name)
                        .Append("' main=").Append(mt != null ? mt.name : "NULL")
                        .Append(" dark=").Append(dc)
                        .Append('\n');
                    matBudget++;
                }

                var shader = item.Material.shader;
                if (!seenShaders.Add(shader.name))
                    continue;

                Texture main = null;
                if (item.Material.HasProperty("_MainTex"))
                    main = item.Material.GetTexture("_MainTex");

                sb.Append("  shader='").Append(shader.name)
                    .Append("' supported=").Append(shader.isSupported)
                    .Append(" passCount=").Append(shader.passCount)
                    .Append(" queue=").Append(item.Material.renderQueue)
                    .Append(" mainTex=").Append(main != null ? main.name : "NULL")
                    .Append(" color=").Append(item.Material.HasProperty("_Color") ? item.Material.GetColor("_Color").ToString() : "-")
                    .Append('\n');

                sb.Append("    FindPass: FORWARD=")
                    .Append(item.Material.FindPass("FORWARD"))
                    .Append(" FORWARD_OUTLINE=")
                    .Append(item.Material.FindPass("FORWARD_OUTLINE"))
                    .Append(" pass0Name=")
                    .Append(SafeGetPassName(item.Material, 0) ?? "?")
                    .Append(" drawPass=")
                    .Append(item.Pass)
                    .Append(" isBody=")
                    .Append(item.IsColorPass)
                    .Append('\n');

                if (++shaderBudget >= 12)
                    break;
            }

            Debug.Log(sb.ToString());
        }
    }
}
