using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Reconstructed PRISM.Rendering.CharacterShaderManager global buffers.
///
/// The original Anim2D3D character shaders index these buffers with the hidden
/// material property _CharacterIndex. Shader.isSupported can still return true
/// when the buffers are absent, but every lookup then returns zero and the
/// character is rendered as a black silhouette.
/// </summary>
public static class RecoveredPrismShaderGlobals
{
    public const int CharacterCountMax = 28;
    internal const int FuyukoCharacterIndex = 3;

    private static readonly int AmbientLightColorId = Shader.PropertyToID("_SaturateLightColorAmbientSky");
    private static readonly int CameraClipBiasId = Shader.PropertyToID("_CameraClipBias");
    private static readonly int DiffuseBorderId = Shader.PropertyToID("_DiffuseBorder");
    private static readonly int DiffuseBlurId = Shader.PropertyToID("_DiffuseBlur");
    private static readonly int RimPowerId = Shader.PropertyToID("_RimPower");
    private static readonly int RimIntensityId = Shader.PropertyToID("_RimIntensity");
    private static readonly int RimWidthId = Shader.PropertyToID("_RimWidth");
    private static readonly int RimSpreadId = Shader.PropertyToID("_RimSpread");
    private static readonly int RimColorId = Shader.PropertyToID("_RimColor");
    private static readonly int RimLightDirectionId = Shader.PropertyToID("_RimLightDirection");
    private static readonly int RimFeatherId = Shader.PropertyToID("_RimFeather");
    private static readonly int RimDiffuseRateId = Shader.PropertyToID("_RimDiffuseRate");
    private static readonly int RimBorderId = Shader.PropertyToID("_RimBorder");
    private static readonly int RimBlurId = Shader.PropertyToID("_RimBlur");
    private static readonly int RimAntiAliasId = Shader.PropertyToID("_RimAntiAlias");
    private static readonly int GlobalMonochromeId = Shader.PropertyToID("_GlobalMonochrome");

    // CharacterLighting frame-1158 capture. Native CharacterLighting writes these
    // globals in _updateShaderProperties (GameAssembly RVA 0x4EB75D0); frame 1158
    // EID3554/3571 supplies the runtime values used here, including timeline overrides.
    public static float RimPower = 3.7f;
    public static float RimIntensity = 3.9f;
    public static float RimWidth = 0f;
    public static float RimSpread = 0f;
    public static Color RimColor = Color.white;
    public static Vector3 RimLightDirection = new Vector3(0.9611874f, 0.2758964f, 0f);
    public static float RimFeather = 0.6f;
    public static float RimDiffuseRate = 1f;
    public static float RimBorder = 0f;
    public static float RimBlur = 0.65f;
    public static float RimAntiAlias = 0f;
    public static float GlobalMonochrome = 0f;

    private const string DepthOffsetRimKeyword = "ENABLE_DEPTH_OFFSET_RIM_LIGHT";
    private const string ToonRimKeyword = "ENABLE_TOON_RIM_LIGHT";

    // Frame1158 EID3502/3509/3664/3676 capture profile, not universal game values.
    // Game cb0[312].yz corresponds to the older bundle's cb0[312].xy.
    // Bind by name, never by the capture's byte offsets. A scene/timeline driver
    // can replace these inputs without touching any authored material colors.
    public static float DiffuseBorder = 0.45f;
    public static float DiffuseBlur = 0.05f;
    private static Vector4 _ambientLightColor;
    public static Vector4 MainLightPosition { get; private set; } = new Vector4(0f, 0f, 1f, 0f);
    public static Vector4 MainLightColor { get; private set; } = new Vector4(0f, 0f, 0f, 1f);

    public static void UpdateMainLight(Vector4 position, Vector4 finalColor)
    {
        // Values already converted by URP.InitializeLightConstants_Common.
        // No second .linear conversion, channel floor, or invented white light.
        MainLightPosition = position;
        MainLightColor = finalColor;
        UpdateCameraLight((Color)finalColor);
    }

    // RenderManager._onUpdateLdrOrHdr, verified against the running game:
    // near * far / (far - near), negated on reversed-Z graphics APIs.
    // This is per camera, not a value copied from one captured scene.
    public static void UpdateCameraClipBias(Camera camera)
    {
        if (camera == null) return;
        var near = camera.nearClipPlane;
        var far = camera.farClipPlane;
        if (far <= near) return;
        var bias = near * far / (far - near);
        if (SystemInfo.usesReversedZBuffer) bias = -bias;
        Shader.SetGlobalFloat(CameraClipBiasId, bias);
    }

    // Game SetupLight @ RVA 0x4EBA240: VisibleLight.finalColor plus
    // CoreUtils.ConvertSRGBToActiveColorSpace(RenderSettings.ambientSkyColor), clamp01.
    // The no-main-light color is (0,0,0,1), from its cctor @ 0x4EBA9D0.
    public static void UpdateCameraLight(Color mainLightFinalColor)
    {
        var ambient = CoreUtils.ConvertSRGBToActiveColorSpace(RenderSettings.ambientSkyColor);
        var sum = mainLightFinalColor + ambient;
        _ambientLightColor = new Vector4(Mathf.Clamp01(sum.r), Mathf.Clamp01(sum.g),
            Mathf.Clamp01(sum.b), Mathf.Clamp01(sum.a));
    }

    private static readonly int ScaleZBufferId = Shader.PropertyToID("_ScaleZBuffer");
    private static readonly int AngelRingBufferId = Shader.PropertyToID("_AngelRingBuffer");
    private static readonly int OutlineAdjustBufferId = Shader.PropertyToID("_OutlineAdjustBuffer");
    private static readonly int OutlineColorAddBufferId = Shader.PropertyToID("_OutlineColorAddBuffer");
    private static readonly int HairZBiasPlaneBufferId = Shader.PropertyToID("_HairZBiasPlaneBuffer");
    private static readonly int PersonalLightBufferId = Shader.PropertyToID("_PersonalLightBuffer");
    private static readonly int HighlightShakingBufferId = Shader.PropertyToID("_HighlightShakingBuffer");
    private static readonly int EyeParameterBufferId = Shader.PropertyToID("_EyeParameterBuffer");
    private static readonly int DitherStrengthBufferId = Shader.PropertyToID("_DitherStrengthBuffer");

    // PrismShadowMapPass globals.  The recovered game materials can have the
    // local _PRISM_RECEIVE_SELF_SHADOW variant selected even before a shadow
    // caster pass has run.  Binding an unshadowed fallback keeps that variant
    // deterministic instead of sampling an unbound black texture.
    private static readonly int SelfShadowWorldToClipId = Shader.PropertyToID("_PrismSelfShadowWorldToClip");
    private static readonly int SelfShadowParamId = Shader.PropertyToID("_PrismSelfShadowParam");
    private static readonly int SelfShadowCasterDepthBiasId = Shader.PropertyToID("_PrismGlobalSelfShadowCasterDepthBias");
    private static readonly int SelfShadowCasterNormalBiasId = Shader.PropertyToID("_PrismGlobalSelfShadowCasterNormalBias");
    private static readonly int SelfShadowReceiverDepthBiasId = Shader.PropertyToID("_PrismGlobalSelfShadowReceiverDepthBias");
    private static readonly int SelfShadowReceiverNormalBiasId = Shader.PropertyToID("_PrismGlobalSelfShadowReceiverNormalBias");
    private static readonly int SelfShadowLightDirectionId = Shader.PropertyToID("_PrismSelfShadowLightDirection");
    private static readonly int SelfShadowUseNdotLFixId = Shader.PropertyToID("_PrismSelfShadowUseNdotLFix");
    private static readonly int SelfShadowRangeId = Shader.PropertyToID("_PrismSelfShadowRange");
    private static readonly int SelfShadowSoftShadowParamId = Shader.PropertyToID("_PrismSelfShadowSoftShadowParam");
    private static readonly int SelfShadowMapId = Shader.PropertyToID("_PrismCharSelfShadowMapRT");
    private static readonly int SelfShadowReceiveOnId = Shader.PropertyToID("_PrismSelfShadowReceiveOn");

    private static readonly float[] ScaleZ = new float[CharacterCountMax];
    private static readonly AngelRingData[] AngelRing = new AngelRingData[CharacterCountMax];
    // The native Outline vertex passes read a float4 array in $Globals.
    private static readonly Vector4[] OutlineAdjust = new Vector4[CharacterCountMax];
    private static readonly Vector4[] OutlineColorAdd = new Vector4[CharacterCountMax];
    private static readonly Matrix4x4[] HairZBiasPlane = new Matrix4x4[CharacterCountMax];
    private static readonly Vector4[] PersonalLight = new Vector4[CharacterCountMax];
    private static readonly float[] HighlightShaking = new float[CharacterCountMax];
    private static readonly EyeParameterData[] EyeParameter = new EyeParameterData[CharacterCountMax];
    private static readonly float[] DitherStrength = new float[CharacterCountMax];

    private static GraphicsBuffer _scaleZBuffer;
    private static GraphicsBuffer _angelRingBuffer;
    private static GraphicsBuffer _outlineColorAddBuffer;
    private static GraphicsBuffer _hairZBiasPlaneBuffer;
    private static GraphicsBuffer _personalLightBuffer;
    private static GraphicsBuffer _highlightShakingBuffer;
    private static GraphicsBuffer _eyeParameterBuffer;
    private static GraphicsBuffer _ditherStrengthBuffer;
    private static bool _defaultsCreated;
    private static bool _captureApplied;
    private static string _captureSource = "defaults";

    /// <summary>Neutral personal light encoding: (PL-0.5)*2 in game PS; mat default matches PrismToon.</summary>
    public static readonly Color PersonalLightNeutral = new Color(0.5f, 0.5f, 0.5f, 0.5f);

    public static string CaptureSource => _captureSource;

    [StructLayout(LayoutKind.Sequential)]
    internal struct AngelRingData
    {
        public Matrix4x4 Rotation;
        public float Radius;
        public Vector3 Center;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EyeParameterData
    {
        public float RaiseBaseLightInfluence;
        public float HighlightLightInfluence;
        public float HighlightMaxColor;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlayMode()
    {
        MainLightPosition = new Vector4(0f, 0f, 1f, 0f);
        MainLightColor = new Vector4(0f, 0f, 0f, 1f);
        _ambientLightColor = Vector4.zero;
        Release();
        _defaultsCreated = false;
        _captureApplied = false;
        _captureSource = "defaults";
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    public static void Initialize()
    {
        EnsureBuffers();
        // Prefer full 28-slot dump from frame_stand.rdc when PrismCaptureSbDefaults is present.
        ApplyFrameStandCaptureDefaults();
        // No capture bins for ScaleZ / OutlineAdjust / Eye / OutlineAdd / Highlight —
        // push safe single-char viewer defaults to ALL 28 slots (not only index 0).
        PushAllSlotNonCaptureDefaults();
        BindGlobal();
        Debug.Log("[RecoveredPrismShaderGlobals] buffers ready source=" + _captureSource);
    }

    /// <summary>
    /// Inject proven capture SBs: AngelRing (2240), PersonalLight (448), DitherStrength (112).
    /// ScaleZ / OutlineAdjust / EyeParameter: no capture bins → PushAllSlotNonCaptureDefaults.
    /// Material CBs: D3D12 auto_cb empty — not inventable offline.
    /// </summary>
    public static void ApplyFrameStandCaptureDefaults()
    {
        EnsureBuffers();
        if (_captureApplied)
            return;

        try
        {
            var ar = PrismCaptureSbDefaults.AngelRingBytes;
            var pl = PrismCaptureSbDefaults.PersonalLightBytes;
            var ds = PrismCaptureSbDefaults.DitherStrengthBytes;
            if (ar == null || ar.Length != CharacterCountMax * 80 ||
                pl == null || pl.Length != CharacterCountMax * 16 ||
                ds == null || ds.Length != CharacterCountMax * 4)
            {
                // Fallback: neutral PL / zero dither for all slots.
                for (var i = 0; i < CharacterCountMax; i++)
                {
                    PersonalLight[i] = PersonalLightNeutral;
                    DitherStrength[i] = 0f;
                }
                _personalLightBuffer.SetData(PersonalLight);
                _ditherStrengthBuffer.SetData(DitherStrength);
                _captureSource = "fallback-neutral";
                _captureApplied = true;
                return;
            }

            for (var i = 0; i < CharacterCountMax; i++)
            {
                var po = i * 16;
                PersonalLight[i] = new Vector4(
                    BitConverter.ToSingle(pl, po),
                    BitConverter.ToSingle(pl, po + 4),
                    BitConverter.ToSingle(pl, po + 8),
                    BitConverter.ToSingle(pl, po + 12));

                DitherStrength[i] = BitConverter.ToSingle(ds, i * 4);

                var ao = i * 80;
                var m = new Matrix4x4();
                for (var c = 0; c < 16; c++)
                    m[c] = BitConverter.ToSingle(ar, ao + c * 4);
                AngelRing[i] = new AngelRingData
                {
                    Rotation = m,
                    Radius = BitConverter.ToSingle(ar, ao + 64),
                    Center = new Vector3(
                        BitConverter.ToSingle(ar, ao + 68),
                        BitConverter.ToSingle(ar, ao + 72),
                        BitConverter.ToSingle(ar, ao + 76))
                };
            }

            _personalLightBuffer.SetData(PersonalLight);
            _ditherStrengthBuffer.SetData(DitherStrength);
            _angelRingBuffer.SetData(AngelRing);
            _captureSource = PrismCaptureSbDefaults.CaptureId;
            _captureApplied = true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[RecoveredPrismShaderGlobals] capture SB inject failed: " + ex.Message);
            SetPersonalLight(0, PersonalLightNeutral);
            SetDitherStrength(0, 0f);
            _captureSource = "error-fallback";
            _captureApplied = true;
        }
    }

    /// <summary>
    /// Viewer offline defaults for buffers never present in frame_stand auto_sb dumps.
    /// Matches CharacterShaderManager-style single-char stand pose: ScaleZ=1, OutlineAdjust=(1,1),
    /// Eye defaults match the 28 slots captured in game frame1158 EID3727;
    /// the game's runtime may update them for individual scenes or characters.
    /// </summary>
    public static void PushAllSlotNonCaptureDefaults()
    {
        EnsureBuffers();
        for (var i = 0; i < CharacterCountMax; i++)
        {
            ScaleZ[i] = 1f;
            // Adjust/Inclusive: zero Adjust can null outline expansion in FORWARD_OUTLINE.
            OutlineAdjust[i] = new Vector4(1f, 1f, 0f, 0f);
            OutlineColorAdd[i] = Vector4.zero;
            HighlightShaking[i] = 0.01f;
            EyeParameter[i] = new EyeParameterData
            {
                RaiseBaseLightInfluence = 0.08f,
                HighlightLightInfluence = 0.4f,
                HighlightMaxColor = 1f
            };
        }
        _scaleZBuffer.SetData(ScaleZ);
        Shader.SetGlobalVectorArray(OutlineAdjustBufferId, OutlineAdjust);
        _outlineColorAddBuffer.SetData(OutlineColorAdd);
        _highlightShakingBuffer.SetData(HighlightShaking);
        _eyeParameterBuffer.SetData(EyeParameter);
    }

    public static void SetScaleZ(int index, float scaleZ)
    {
        if (!TryIndex(index)) return;
        EnsureBuffers();
        ScaleZ[index] = scaleZ;
        _scaleZBuffer.SetData(ScaleZ);
    }

    public static void SetAngelRing(int index, Matrix4x4 ringRotation, float radius, Vector3 center)
    {
        if (!TryIndex(index)) return;
        EnsureBuffers();
        AngelRing[index] = new AngelRingData
        {
            Rotation = ringRotation,
            Radius = radius,
            Center = center
        };
        _angelRingBuffer.SetData(AngelRing);
    }

    public static void BindGlobal()
    {
        EnsureBuffers();
        Shader.SetGlobalVector(AmbientLightColorId, _ambientLightColor);
        BindCharacterLightingGlobals();
        // Native SetupRimLight and this frame's capture both leave these off.
        Shader.DisableKeyword(DepthOffsetRimKeyword);
        Shader.DisableKeyword(ToonRimKeyword);
        if (!_captureApplied)
            ApplyFrameStandCaptureDefaults();
        Shader.SetGlobalBuffer(ScaleZBufferId, _scaleZBuffer);
        Shader.SetGlobalBuffer(AngelRingBufferId, _angelRingBuffer);
        Shader.SetGlobalVectorArray(OutlineAdjustBufferId, OutlineAdjust);
        Shader.SetGlobalBuffer(OutlineColorAddBufferId, _outlineColorAddBuffer);
        Shader.SetGlobalBuffer(HairZBiasPlaneBufferId, _hairZBiasPlaneBuffer);
        Shader.SetGlobalBuffer(PersonalLightBufferId, _personalLightBuffer);
        Shader.SetGlobalBuffer(HighlightShakingBufferId, _highlightShakingBuffer);
        Shader.SetGlobalBuffer(EyeParameterBufferId, _eyeParameterBuffer);
        Shader.SetGlobalBuffer(DitherStrengthBufferId, _ditherStrengthBuffer);
        // Self-shadow: live map wins when PrismCharSelfShadow cast this frame; else white fallback.
        if (!PrismCharSelfShadow.MapValidThisFrame)
            BindUnshadowedFallbackGlobal();
    }

    public static void Bind(CommandBuffer commandBuffer)
    {
        if (commandBuffer == null) return;
        EnsureBuffers();
        commandBuffer.SetGlobalVector(AmbientLightColorId, _ambientLightColor);
        BindCharacterLightingGlobals(commandBuffer);
        if (!_captureApplied)
            ApplyFrameStandCaptureDefaults();
        commandBuffer.SetGlobalBuffer(ScaleZBufferId, _scaleZBuffer);
        commandBuffer.SetGlobalBuffer(AngelRingBufferId, _angelRingBuffer);
        commandBuffer.SetGlobalVectorArray(OutlineAdjustBufferId, OutlineAdjust);
        commandBuffer.SetGlobalBuffer(OutlineColorAddBufferId, _outlineColorAddBuffer);
        commandBuffer.SetGlobalBuffer(HairZBiasPlaneBufferId, _hairZBiasPlaneBuffer);
        commandBuffer.SetGlobalBuffer(PersonalLightBufferId, _personalLightBuffer);
        commandBuffer.SetGlobalBuffer(HighlightShakingBufferId, _highlightShakingBuffer);
        commandBuffer.SetGlobalBuffer(EyeParameterBufferId, _eyeParameterBuffer);
        commandBuffer.SetGlobalBuffer(DitherStrengthBufferId, _ditherStrengthBuffer);
        // Caller may replace with PrismCharSelfShadow.RenderAndBind after this.
        if (!PrismCharSelfShadow.MapValidThisFrame)
            BindUnshadowedFallback(commandBuffer);
    }

    public static void Bind(RasterCommandBuffer commandBuffer)
    {
        if (commandBuffer == null) return;
        EnsureBuffers();
        // Shader globals are used here because RasterCommandBuffer's compatibility
        // layer intentionally does not expose Unity's legacy global-keyword API.
        BindCharacterLightingGlobals();
        Shader.DisableKeyword(DepthOffsetRimKeyword);
        Shader.DisableKeyword(ToonRimKeyword);
        if (!_captureApplied)
            ApplyFrameStandCaptureDefaults();
        commandBuffer.SetGlobalBuffer(ScaleZBufferId, _scaleZBuffer);
        commandBuffer.SetGlobalBuffer(AngelRingBufferId, _angelRingBuffer);
        commandBuffer.SetGlobalVectorArray(OutlineAdjustBufferId, OutlineAdjust);
        commandBuffer.SetGlobalBuffer(OutlineColorAddBufferId, _outlineColorAddBuffer);
        commandBuffer.SetGlobalBuffer(HairZBiasPlaneBufferId, _hairZBiasPlaneBuffer);
        commandBuffer.SetGlobalBuffer(PersonalLightBufferId, _personalLightBuffer);
        commandBuffer.SetGlobalBuffer(HighlightShakingBufferId, _highlightShakingBuffer);
        commandBuffer.SetGlobalBuffer(EyeParameterBufferId, _eyeParameterBuffer);
        commandBuffer.SetGlobalBuffer(DitherStrengthBufferId, _ditherStrengthBuffer);
        if (!PrismCharSelfShadow.MapValidThisFrame)
            BindUnshadowedFallback(commandBuffer);
    }

    private static void BindCharacterLightingGlobals()
    {
        Shader.SetGlobalFloat(DiffuseBorderId, DiffuseBorder);
        Shader.SetGlobalFloat(DiffuseBlurId, DiffuseBlur);
        Shader.SetGlobalFloat(RimPowerId, RimPower);
        Shader.SetGlobalFloat(RimIntensityId, RimIntensity);
        Shader.SetGlobalFloat(RimWidthId, RimWidth);
        Shader.SetGlobalFloat(RimSpreadId, RimSpread);
        Shader.SetGlobalColor(RimColorId, RimColor);
        Shader.SetGlobalVector(RimLightDirectionId, RimLightDirection);
        Shader.SetGlobalFloat(RimFeatherId, RimFeather);
        Shader.SetGlobalFloat(RimDiffuseRateId, RimDiffuseRate);
        Shader.SetGlobalFloat(RimBorderId, RimBorder);
        Shader.SetGlobalFloat(RimBlurId, RimBlur);
        Shader.SetGlobalFloat(RimAntiAliasId, RimAntiAlias);
        Shader.SetGlobalFloat(GlobalMonochromeId, GlobalMonochrome);
    }

    private static void BindCharacterLightingGlobals(CommandBuffer commandBuffer)
    {
        commandBuffer.SetGlobalFloat(DiffuseBorderId, DiffuseBorder);
        commandBuffer.SetGlobalFloat(DiffuseBlurId, DiffuseBlur);
        commandBuffer.SetGlobalFloat(RimPowerId, RimPower);
        commandBuffer.SetGlobalFloat(RimIntensityId, RimIntensity);
        commandBuffer.SetGlobalFloat(RimWidthId, RimWidth);
        commandBuffer.SetGlobalFloat(RimSpreadId, RimSpread);
        commandBuffer.SetGlobalColor(RimColorId, RimColor);
        commandBuffer.SetGlobalVector(RimLightDirectionId, RimLightDirection);
        commandBuffer.SetGlobalFloat(RimFeatherId, RimFeather);
        commandBuffer.SetGlobalFloat(RimDiffuseRateId, RimDiffuseRate);
        commandBuffer.SetGlobalFloat(RimBorderId, RimBorder);
        commandBuffer.SetGlobalFloat(RimBlurId, RimBlur);
        commandBuffer.SetGlobalFloat(RimAntiAliasId, RimAntiAlias);
        commandBuffer.SetGlobalFloat(GlobalMonochromeId, GlobalMonochrome);
        commandBuffer.DisableShaderKeyword(DepthOffsetRimKeyword);
        commandBuffer.DisableShaderKeyword(ToonRimKeyword);
    }

    private static void BindUnshadowedFallbackGlobal()
    {
        Shader.SetGlobalMatrix(SelfShadowWorldToClipId, Matrix4x4.identity);
        Shader.SetGlobalVector(SelfShadowParamId, new Vector4(1f, 1f, 0f, 0f));
        Shader.SetGlobalFloat(SelfShadowCasterDepthBiasId, 1f);
        Shader.SetGlobalFloat(SelfShadowCasterNormalBiasId, 1f);
        Shader.SetGlobalFloat(SelfShadowReceiverDepthBiasId, 0f);
        Shader.SetGlobalFloat(SelfShadowReceiverNormalBiasId, 0f);
        Shader.SetGlobalVector(SelfShadowLightDirectionId, new Vector4(0f, -1f, 0f, 0f));
        Shader.SetGlobalFloat(SelfShadowUseNdotLFixId, 0f);
        Shader.SetGlobalFloat(SelfShadowRangeId, 10f);
        Shader.SetGlobalVector(SelfShadowSoftShadowParamId, Vector4.zero);
        Shader.SetGlobalTexture(SelfShadowMapId, Texture2D.whiteTexture);
        Shader.SetGlobalFloat(SelfShadowReceiveOnId, 0f);
    }

    private static void BindUnshadowedFallback(CommandBuffer commandBuffer)
    {
        commandBuffer.SetGlobalMatrix(SelfShadowWorldToClipId, Matrix4x4.identity);
        commandBuffer.SetGlobalVector(SelfShadowParamId, new Vector4(1f, 1f, 0f, 0f));
        commandBuffer.SetGlobalFloat(SelfShadowCasterDepthBiasId, 1f);
        commandBuffer.SetGlobalFloat(SelfShadowCasterNormalBiasId, 1f);
        commandBuffer.SetGlobalFloat(SelfShadowReceiverDepthBiasId, 0f);
        commandBuffer.SetGlobalFloat(SelfShadowReceiverNormalBiasId, 0f);
        commandBuffer.SetGlobalVector(SelfShadowLightDirectionId, new Vector4(0f, -1f, 0f, 0f));
        commandBuffer.SetGlobalFloat(SelfShadowUseNdotLFixId, 0f);
        commandBuffer.SetGlobalFloat(SelfShadowRangeId, 10f);
        commandBuffer.SetGlobalVector(SelfShadowSoftShadowParamId, Vector4.zero);
        commandBuffer.SetGlobalTexture(SelfShadowMapId, Texture2D.whiteTexture);
        commandBuffer.SetGlobalFloat(SelfShadowReceiveOnId, 0f);
    }

    private static void BindUnshadowedFallback(RasterCommandBuffer commandBuffer)
    {
        commandBuffer.SetGlobalMatrix(SelfShadowWorldToClipId, Matrix4x4.identity);
        commandBuffer.SetGlobalVector(SelfShadowParamId, new Vector4(1f, 1f, 0f, 0f));
        commandBuffer.SetGlobalFloat(SelfShadowCasterDepthBiasId, 1f);
        commandBuffer.SetGlobalFloat(SelfShadowCasterNormalBiasId, 1f);
        commandBuffer.SetGlobalFloat(SelfShadowReceiverDepthBiasId, 0f);
        commandBuffer.SetGlobalFloat(SelfShadowReceiverNormalBiasId, 0f);
        commandBuffer.SetGlobalVector(SelfShadowLightDirectionId, new Vector4(0f, -1f, 0f, 0f));
        commandBuffer.SetGlobalFloat(SelfShadowUseNdotLFixId, 0f);
        commandBuffer.SetGlobalFloat(SelfShadowRangeId, 10f);
        commandBuffer.SetGlobalVector(SelfShadowSoftShadowParamId, Vector4.zero);
        Shader.SetGlobalTexture(SelfShadowMapId, Texture2D.whiteTexture);
        Shader.SetGlobalFloat(SelfShadowReceiveOnId, 0f);
    }

    public static void SetCharacterIndex(Material material, int index)
    {
        if (material != null && material.HasProperty("_CharacterIndex"))
            material.SetFloat("_CharacterIndex", Mathf.Clamp(index, 0, CharacterCountMax - 1));
    }

    internal static Color GetPersonalLight(int index)
    {
        EnsureBuffers();
        return (Color)PersonalLight[index];
    }

    public static void SetPersonalLight(int index, Color color)
    {
        if (!TryIndex(index)) return;
        EnsureBuffers();
        PersonalLight[index] = color;
        _personalLightBuffer.SetData(PersonalLight);
    }

    public static void SetOutlineAddColor(int index, Color color)
    {
        if (!TryIndex(index)) return;
        EnsureBuffers();
        OutlineColorAdd[index] = color;
        _outlineColorAddBuffer.SetData(OutlineColorAdd);
    }

    /// <summary>
    /// Game: CharacterShaderManager.SetOutlineAdjust(index, adjust).
    /// Struct is (Adjust, Inclusive); stored as Vector4 xy.
    /// </summary>
    public static void SetOutlineAdjust(int index, float adjust, float inclusive = 1f)
    {
        if (!TryIndex(index)) return;
        EnsureBuffers();
        OutlineAdjust[index] = new Vector4(adjust, inclusive, 0f, 0f);
        Shader.SetGlobalVectorArray(OutlineAdjustBufferId, OutlineAdjust);
    }

    public static void SetHighlightShake(int index, float value)
    {
        if (!TryIndex(index)) return;
        EnsureBuffers();
        HighlightShaking[index] = value;
        _highlightShakingBuffer.SetData(HighlightShaking);
    }

    public static void SetEyeParameter(int index, float raiseBase, float highlightInfluence, float highlightMaxColor)
    {
        if (!TryIndex(index)) return;
        EnsureBuffers();
        EyeParameter[index] = new EyeParameterData
        {
            RaiseBaseLightInfluence = raiseBase,
            HighlightLightInfluence = highlightInfluence,
            HighlightMaxColor = highlightMaxColor
        };
        _eyeParameterBuffer.SetData(EyeParameter);
    }

    public static void SetDitherStrength(int index, float value)
    {
        if (!TryIndex(index)) return;
        EnsureBuffers();
        DitherStrength[index] = value;
        _ditherStrengthBuffer.SetData(DitherStrength);
    }

    public static void Release()
    {
        ReleaseBuffer(ref _scaleZBuffer);
        ReleaseBuffer(ref _angelRingBuffer);
        ReleaseBuffer(ref _outlineColorAddBuffer);
        ReleaseBuffer(ref _hairZBiasPlaneBuffer);
        ReleaseBuffer(ref _personalLightBuffer);
        ReleaseBuffer(ref _highlightShakingBuffer);
        ReleaseBuffer(ref _eyeParameterBuffer);
        ReleaseBuffer(ref _ditherStrengthBuffer);
    }

    private static bool TryIndex(int index)
    {
        return index >= 0 && index < CharacterCountMax;
    }

    private static void EnsureBuffers()
    {
        if (_scaleZBuffer != null && _scaleZBuffer.IsValid()) return;
        CreateDefaults();

        _scaleZBuffer = CreateBuffer(ScaleZ, sizeof(float));
        _angelRingBuffer = CreateBuffer(AngelRing, Marshal.SizeOf<AngelRingData>());
        _outlineColorAddBuffer = CreateBuffer(OutlineColorAdd, Marshal.SizeOf<Vector4>());
        _hairZBiasPlaneBuffer = CreateBuffer(HairZBiasPlane, Marshal.SizeOf<Matrix4x4>());
        _personalLightBuffer = CreateBuffer(PersonalLight, Marshal.SizeOf<Vector4>());
        _highlightShakingBuffer = CreateBuffer(HighlightShaking, sizeof(float));
        _eyeParameterBuffer = CreateBuffer(EyeParameter, Marshal.SizeOf<EyeParameterData>());
        _ditherStrengthBuffer = CreateBuffer(DitherStrength, sizeof(float));
    }

    private static GraphicsBuffer CreateBuffer<T>(T[] data, int stride) where T : struct
    {
        var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, CharacterCountMax, stride);
        buffer.SetData(data);
        return buffer;
    }

    private static void CreateDefaults()
    {
        if (_defaultsCreated) return;
        _defaultsCreated = true;
        for (var i = 0; i < CharacterCountMax; i++)
        {
            ScaleZ[i] = 1f;
            AngelRing[i] = new AngelRingData { Rotation = Matrix4x4.identity, Radius = 0f, Center = Vector3.zero };
            // Adjust/Inclusive: game CharacterShaderManager.OutlineAdjust. Zero Adjust
            // can null out outline expansion in Anim2D3D FORWARD_OUTLINE.
            OutlineAdjust[i] = new Vector4(1f, 1f, 0f, 0f);
            OutlineColorAdd[i] = Vector4.zero;
            HairZBiasPlane[i] = Matrix4x4.zero;
            // Game CharacterShaderManager default (capture: all 28 slots = 0.5).
            PersonalLight[i] = PersonalLightNeutral;
            HighlightShaking[i] = 0f;
            EyeParameter[i] = new EyeParameterData
            {
                RaiseBaseLightInfluence = 0.15f,
                HighlightLightInfluence = 0.5f,
                HighlightMaxColor = 1f
            };
            // 0 = keep all pixels. See Initialize() / game PS discard vs strength.
            DitherStrength[i] = 0f;
        }
    }

    private static void ReleaseBuffer(ref GraphicsBuffer buffer)
    {
        if (buffer == null) return;
        buffer.Release();
        buffer = null;
    }
}
