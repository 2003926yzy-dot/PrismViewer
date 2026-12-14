using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Viewer reconstruction of PRISM.Rendering.PrismShadowMapPass (globals + depth cast).
/// Use the URP main light for the shadow projection so cast shadows follow the
/// visible stage key. The game's camera-relative direction remains available
/// through UseMainLightAsCastShadowDirection=false.
/// </summary>
public static class PrismCharSelfShadow
{
    public const string Marker = "prism-self-shadow-v4-feature-settings";

    // Game PrismShadowControlVolume / PrismShadowMapPass.Settings
    public static bool Enabled = true;
    // Align with the scene key rather than the game's default camera-relative axis.
    public static bool UseMainLightAsCastShadowDirection = true;
    public static float VerticalShadowAngle = 30f;
    public static float HorizontalShadowAngle = 0f;
    public static float ShadowRange = 10f;
    public static int ShadowMapSize = 4096;
    public static float DepthBias = 1f;
    public static float NormalBias = 1f;
    public static float ReceiverDepthBias = 1f;
    // PrismRenderFeature::.cctor @ 0x4EC2892 overrides Settings::.ctor:
    // 0x3FECCCCD = 1.85. frame1158 receiver bias / world texel confirms it.
    public static float ReceiverNormalBias = 1.85f;
    public static bool UseNdotLFix = true;
    public static int SoftShadowQuality = 2;
    public static bool SoftShadowResharpen = false;
    public static float ResharpenStrength = .5f;
    // PRISM.Character::.ctor @ 0x48E9599 sets 0x3FA66666 (1.3).
    // GetCharacterBoundRadius @ 0x48E6080 returns this field, NOT renderer extents.
    public static float CharacterBoundRadius = 1.3f;

    // Game _getShadowMapSize @ 0x4EC8060 intentionally subtracts one from
    // power-of-two requests (4096 -> 4095), also seen in frame1158 cb0[139].
    public static int ResolveMapSize(int requested, int maximum)
    {
        if (requested > 0 && (requested & (requested - 1)) == 0) requested--;
        return Mathf.Clamp(requested, 1, Mathf.Max(1, maximum));
    }

    public static Vector4 MapParameters(int size) => new Vector4(1f / size, 1f / size, size, size);
    public static Vector4 SoftParameters() => new Vector4(SoftShadowQuality, SoftShadowResharpen ? 1f : 0f,
        .5f - .45f * Mathf.Clamp01(ResharpenStrength), 0f);

    public static Matrix4x4 LightView(Camera camera)
    {
        // CreatePrismShadowVolumeConstantBuffer @ 0x4EC56BC..0x4EC57D4:
        // Rotate(Euler(vertical,horizontal,0)) * camera.worldToCameraMatrix.
        // This is NOT a rotation around the camera's world-space right axis.
        if (!UseMainLightAsCastShadowDirection)
            return Matrix4x4.Rotate(Quaternion.Euler(VerticalShadowAngle, HorizontalShadowAngle, 0)) * camera.worldToCameraMatrix;
        var towardLight = RecoveredPrismShaderGlobals.MainLightPosition;
        var forward = -(Vector3)towardLight;
        if (forward.sqrMagnitude < 1e-8f) forward = camera.transform.forward;
        return Matrix4x4.Scale(new Vector3(1,1,-1)) * Matrix4x4.TRS(Vector3.zero,
            Quaternion.LookRotation(forward),Vector3.one).inverse;
    }

    private static readonly int WorldToClipId = Shader.PropertyToID("_PrismSelfShadowWorldToClip");
    private static readonly int ParamId = Shader.PropertyToID("_PrismSelfShadowParam");
    private static readonly int CasterDepthBiasId = Shader.PropertyToID("_PrismGlobalSelfShadowCasterDepthBias");
    private static readonly int CasterNormalBiasId = Shader.PropertyToID("_PrismGlobalSelfShadowCasterNormalBias");
    private static readonly int ReceiverDepthBiasId = Shader.PropertyToID("_PrismGlobalSelfShadowReceiverDepthBias");
    private static readonly int ReceiverNormalBiasId = Shader.PropertyToID("_PrismGlobalSelfShadowReceiverNormalBias");
    private static readonly int LightDirectionId = Shader.PropertyToID("_PrismSelfShadowLightDirection");
    private static readonly int UseNdotLFixId = Shader.PropertyToID("_PrismSelfShadowUseNdotLFix");
    private static readonly int RangeId = Shader.PropertyToID("_PrismSelfShadowRange");
    private static readonly int SoftParamId = Shader.PropertyToID("_PrismSelfShadowSoftShadowParam");
    private static readonly int MapId = Shader.PropertyToID("_PrismCharSelfShadowMapRT");
    // 1 when cast map is valid this frame; bridge shaders skip sample when 0 (white fallback unsafe for sample_c).
    private static readonly int ReceiveOnId = Shader.PropertyToID("_PrismSelfShadowReceiveOn");

    private static RenderTexture _map;
    private static Material _casterMat;
    private static bool _logged;
    private static bool _mapValidThisFrame;
    private static int _validFrame = -1;

    public static bool MapValidThisFrame => _mapValidThisFrame && _validFrame == Time.frameCount;

    public static void ConfigureReceiver(Material material)
    {
        if (material == null || material.shader == null) return;
        var family = material.shader.name;
        if (family != "Anim2D3D/CharacterOutline" && family != "Anim2D3D/Hair") return;
        if (Enabled && MapValidThisFrame) material.EnableKeyword("_PRISM_RECEIVE_SELF_SHADOW");
        else material.DisableKeyword("_PRISM_RECEIVE_SELF_SHADOW");
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Release();
        _logged = false;
        _mapValidThisFrame = false;
        _validFrame = -1;
    }

    public static void Release()
    {
        if (_map != null)
        {
            _map.Release();
            UnityEngine.Object.DestroyImmediate(_map);
            _map = null;
        }
        if (_casterMat != null)
        {
            UnityEngine.Object.DestroyImmediate(_casterMat);
            _casterMat = null;
        }
        _mapValidThisFrame = false;
    }

    /// <summary>
    /// Cast depth from light ortho into self-shadow RT, bind receiver globals.
    /// drawCasters(cmd, casterMat): draw all character meshes in current light VP.
    /// Caller must restore color RT + camera VP after this returns.
    /// </summary>
    public static bool RenderAndBind(
        CommandBuffer cmd,
        Camera cam,
        Bounds worldBounds,
        Action<CommandBuffer, Material> drawCasters)
    {
        _mapValidThisFrame = false;
        if (cmd == null || cam == null || drawCasters == null || !Enabled)
        {
            BindUnshadowed(cmd);
            return false;
        }

        if (!EnsureResources())
        {
            BindUnshadowed(cmd);
            return false;
        }

        var worldToCam = LightView(cam);
        var lightDir = worldToCam.inverse.MultiplyVector(Vector3.forward).normalized;
        // Single-character form of GetCharacterBoundCenter (renderer-bounds union)
        // and GetCharacterBoundRadius. Custom-center overrides/multi-character
        // range filtering require their game controllers; they are not inferred.
        var center = worldToCam.MultiplyPoint3x4(worldBounds.center);
        var half = Mathf.Max(CharacterBoundRadius, .01f);
        var range = Mathf.Max(0, -cam.worldToCameraMatrix.MultiplyPoint3x4(worldBounds.center).z + half)
            + Mathf.Clamp(ShadowRange, 5f, 100f);
        var proj = Matrix4x4.Ortho(center.x-half, center.x+half, center.y-half, center.y+half,
            -center.z-half, -center.z+half);
        var gpuProj = GL.GetGPUProjectionMatrix(proj, true);
        var worldToClip = gpuProj * worldToCam;
        var size = _map.width;
        // Native @ 0x4EC63CB..0x4EC659C: bias is in WORLD TEXELS, not raw settings.
        var worldTexel = 2f / proj.m00 / size;
        var mapParam = MapParameters(size);
        var softParam = SoftParameters();

        // Receiver globals (game ConstantBuffer layout as discrete SetGlobal*).
        cmd.SetGlobalMatrix(WorldToClipId, worldToClip);
        cmd.SetGlobalVector(ParamId, mapParam);
        cmd.SetGlobalFloat(CasterDepthBiasId, -DepthBias * worldTexel);
        cmd.SetGlobalFloat(CasterNormalBiasId, -NormalBias * worldTexel);
        cmd.SetGlobalFloat(ReceiverDepthBiasId, ReceiverDepthBias * worldTexel);
        cmd.SetGlobalFloat(ReceiverNormalBiasId, ReceiverNormalBias * worldTexel);
        cmd.SetGlobalVector(LightDirectionId, new Vector4(lightDir.x, lightDir.y, lightDir.z, 0f));
        cmd.SetGlobalFloat(UseNdotLFixId, UseNdotLFix ? 1f : 0f);
        cmd.SetGlobalFloat(RangeId, range);
        cmd.SetGlobalVector(SoftParamId, softParam);
        // Caster vertex programs use WorldToClip and bias globals themselves;
        // bind these BEFORE drawing, not after the map has been rendered.
        cmd.SetRenderTarget(_map);
        cmd.ClearRenderTarget(true, false, Color.clear);
        cmd.SetViewProjectionMatrices(worldToCam, proj);
        drawCasters(cmd, _casterMat);
        cmd.SetGlobalTexture(MapId, _map);
        cmd.SetGlobalFloat(ReceiveOnId, 1f);

        // Also bind via Shader global for paths that do not re-bind from cmd state
        // (BakeMesh DrawMesh in same CommandBuffer still needs SetGlobal on Shader for some compiled variants).
        Shader.SetGlobalMatrix(WorldToClipId, worldToClip);
        Shader.SetGlobalVector(ParamId, mapParam);
        Shader.SetGlobalFloat(CasterDepthBiasId, -DepthBias * worldTexel);
        Shader.SetGlobalFloat(CasterNormalBiasId, -NormalBias * worldTexel);
        Shader.SetGlobalFloat(ReceiverDepthBiasId, ReceiverDepthBias * worldTexel);
        Shader.SetGlobalFloat(ReceiverNormalBiasId, ReceiverNormalBias * worldTexel);
        Shader.SetGlobalVector(LightDirectionId, new Vector4(lightDir.x, lightDir.y, lightDir.z, 0f));
        Shader.SetGlobalFloat(UseNdotLFixId, UseNdotLFix ? 1f : 0f);
        Shader.SetGlobalFloat(RangeId, range);
        Shader.SetGlobalVector(SoftParamId, softParam);
        Shader.SetGlobalTexture(MapId, _map);
        Shader.SetGlobalFloat(ReceiveOnId, 1f);

        _mapValidThisFrame = true;
        _validFrame = Time.frameCount;

        if (!_logged)
        {
            _logged = true;
            Debug.Log("[PrismCharSelfShadow] " + Marker +
                      " cast ok size=" + size +
                      " receiverNormalBias=" + ReceiverNormalBias.ToString("F2") +
                      " range=" + range.ToString("F2") +
                      " half=" + half.ToString("F2") +
                      " lightDir=" + lightDir.ToString("F3") +
                      " center=" + center.ToString("F3"));
        }
        return true;
    }

    public static void BindUnshadowed(CommandBuffer cmd)
    {
        if (cmd == null) return;
        cmd.SetGlobalMatrix(WorldToClipId, Matrix4x4.identity);
        cmd.SetGlobalVector(ParamId, new Vector4(1f, 1f, 0f, 0f));
        cmd.SetGlobalFloat(CasterDepthBiasId, DepthBias);
        cmd.SetGlobalFloat(CasterNormalBiasId, NormalBias);
        cmd.SetGlobalFloat(ReceiverDepthBiasId, ReceiverDepthBias);
        cmd.SetGlobalFloat(ReceiverNormalBiasId, ReceiverNormalBias);
        cmd.SetGlobalVector(LightDirectionId, new Vector4(0f, -1f, 0f, 0f));
        cmd.SetGlobalFloat(UseNdotLFixId, 0f);
        cmd.SetGlobalFloat(RangeId, ShadowRange);
        cmd.SetGlobalVector(SoftParamId, Vector4.zero);
        cmd.SetGlobalTexture(MapId, Texture2D.whiteTexture);
        cmd.SetGlobalFloat(ReceiveOnId, 0f);
        Shader.SetGlobalFloat(ReceiveOnId, 0f);
    }

    private static bool EnsureResources()
    {
        var size = ResolveMapSize(ShadowMapSize, SystemInfo.maxTextureSize);
        if (_map != null && (_map.width != size || _map.height != size))
        {
            _map.Release();
            UnityEngine.Object.DestroyImmediate(_map);
            _map = null;
        }

        if (_map == null)
        {
            // Depth texture readable as shadow map for sample_c / depth compare.
            _map = new RenderTexture(size, size, 16, RenderTextureFormat.Shadowmap)
            {
                name = "PrismCharSelfShadowMapRT",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                autoGenerateMips = false,
                useMipMap = false
            };
            if (!_map.Create())
            {
                // Fallback: plain depth
                _map.Release();
                UnityEngine.Object.DestroyImmediate(_map);
                _map = new RenderTexture(size, size, 24, RenderTextureFormat.Depth)
                {
                    name = "PrismCharSelfShadowMapRT_Depth",
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                if (!_map.Create())
                {
                    Debug.LogWarning("[PrismCharSelfShadow] failed to create shadow RT");
                    return false;
                }
            }
        }

        if (_casterMat == null)
        {
            // Resources mat keeps the caster shader in player builds.
            var resMat = Resources.Load<Material>("PrismSelfShadowCaster");
            if (resMat != null && resMat.shader != null)
            {
                _casterMat = new Material(resMat)
                {
                    name = "PrismSelfShadowCaster_RT",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
            else
            {
                var sh = Shader.Find("Hidden/Prism/SelfShadowCaster");
                if (sh == null)
                {
                    Debug.LogWarning("[PrismCharSelfShadow] missing Hidden/Prism/SelfShadowCaster");
                    return false;
                }
                _casterMat = new Material(sh)
                {
                    name = "PrismSelfShadowCaster",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
        }
        return true;
    }

    /// <summary>Expand bounds to cover a renderer (world AABB).</summary>
    public static void Encapsulate(ref Bounds b, bool has, Renderer r, out bool hasOut)
    {
        hasOut = has;
        if (r == null || !r.enabled) return;
        if (!has)
        {
            b = r.bounds;
            hasOut = true;
        }
        else
            b.Encapsulate(r.bounds);
    }
}
