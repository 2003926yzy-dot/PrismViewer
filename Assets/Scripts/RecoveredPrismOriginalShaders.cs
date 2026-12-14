using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// Runtime access to the recovered compiled PRISM shader objects.
///
/// The game bundles no longer expose ShaderLab source in this Unity version, but
/// the compiled Shader assets can still be loaded from the archived bundles.  A
/// few variants are unsupported on the editor D3D11 path, so this registry maps
/// them to the closest supported original shader instead of letting the preview
/// disappear.
/// </summary>
public static class RecoveredPrismOriginalShaders
{
    private sealed class Entry
    {
        public readonly string SourceHash;
        public readonly string BundleName;
        public readonly string AssetPath;
        public readonly string ShaderName;

        public Entry(string sourceHash, string bundleName, string assetPath, string shaderName)
        {
            SourceHash = sourceHash;
            BundleName = bundleName;
            AssetPath = assetPath;
            ShaderName = shaderName;
        }
    }

    private static readonly Entry[] Entries =
    {
        new Entry("IRA6TCNCUAJ6GAMCOGUMYUDYDI", "CharacterUnlit.bundle", "yi6ytna/characterunlit.shader", "Anim2D3D/Character Unlit"),
        new Entry("MY5QKDTQY2BNB37JGWXXDL55MM", "CharacterUnlitBloom.bundle", "yi6ytna/characterunlitbloom.shader", "Anim2D3D/CharacterUnlit-Bloom"),
        new Entry("YHLWNEXLE6JFFFJEBUMB37JTZU", "CharacterOutline.bundle", "klxfacy/characteroutline.shader", "Anim2D3D/CharacterOutline"),
        new Entry("Z5HBBCOX4V6WPPPLFMKW6HPJ4Q", "Hair.bundle", "apgcqbq/hair.shader", "Anim2D3D/Hair"),
        new Entry("EV4K2JBAKY2TKT54GRF4EIFU7A", "HairBloom.bundle", "apgcqbq/hairbloom.shader", "Anim2D3D/Hair Bloom"),
        new Entry("DXLHM7MQ7Z4FVLNLLEL4RQIW24", "Eyeball.bundle", "vqfs3ua/eyeball.shader", "Anim2D3D/EyeBall"),
        new Entry("BUYCL5TCUXLZONQH6D3YDQCQCI", "MaskTexture.bundle", "bccy5zi/masktexture.shader", "Anim2D3D/MaskTexture"),
        new Entry("RXNDSXTH72ETDQ7MB2N6SOOZIE", "MaskedRigid.bundle", "x3gfpsa/maskedrigid.shader", "Anim2D3D/MaskedRigid"),
        new Entry("ABDEJTIR5DYG7U34H4SNWZN334", "NormalTextureMaskBlend.bundle", "q2qdrny/normaltexturemaskblend.shader", "Anim2D3D/NormalTextureMaskBlend"),
        new Entry("DB2K6E6UFDYHWRYSMDPKAN3IKA", "NormalTexture.bundle", "l6ymxvq/normaltexture.shader", "Anim2D3D/NormalTexture"),
        new Entry("77RTL7OYMM2NHKH3ZG5DYRFNWY", "FakeShadow.bundle", "apgcqbq/fakeshadow.shader", "Anim2D3D/FakeShadow"),
    };

    private static readonly Dictionary<string, Shader> ShadersByName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, AssetBundle> LoadedBundles = new(StringComparer.OrdinalIgnoreCase);
    private static bool _loaded;
    private static bool _loggedSummary;

    public static bool TryGetShaderNameForSourceHash(string sourceHash, out string shaderName)
    {
        shaderName = null;
        if (string.IsNullOrEmpty(sourceHash))
            return false;

        foreach (var entry in Entries)
        {
            if (entry.SourceHash.Equals(sourceHash, StringComparison.OrdinalIgnoreCase))
            {
                shaderName = entry.ShaderName;
                return true;
            }
        }

        return false;
    }

    // Recovered copies keep the source bundle's internal file ID but their
    // runtime name need not be the catalog hash. Match the known shader asset
    // path to reuse that exact package instead of repeatedly opening a duplicate.
    public static bool TryGetLoadedSourceBundle(string sourceHash, out AssetBundle bundle)
    {
        if (LoadedBundles.TryGetValue(sourceHash, out bundle) && bundle != null)
            return true;
        foreach (var entry in Entries)
        {
            if (!string.Equals(entry.SourceHash, sourceHash, StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var candidate in AssetBundle.GetAllLoadedAssetBundles())
            {
                if (candidate == null || candidate.isStreamedSceneAssetBundle || !candidate.Contains(entry.AssetPath))
                    continue;
                bundle = candidate;
                LoadedBundles[sourceHash] = bundle;
                return true;
            }
            break;
        }
        bundle = null;
        return false;
    }

    public static bool TryGetCompatibleShader(string currentShaderName, bool isHeadPart, bool isHairPart, out Shader shader, out string reason)
    {
        EnsureLoaded();

        shader = null;
        reason = "";

        if (string.IsNullOrEmpty(currentShaderName))
            return false;

        // Recovered Anim2D3D/EyeBall is isSupported in Unity but player bytecode is
        // stripped → white eyes. Refuse it so CharacterLoader bridges to Prism/EyeBall.
        if (Contains(currentShaderName, "EyeBall") || Contains(currentShaderName, "Eye Ball"))
        {
            reason = "recovered EyeBall stripped; use Prism/EyeBall bridge";
            return false;
        }

        var wanted = NormalizeShaderName(currentShaderName, isHeadPart, isHairPart);
        if (Contains(wanted, "EyeBall"))
        {
            reason = "recovered EyeBall stripped; use Prism/EyeBall bridge";
            return false;
        }

        RegisterShaderFind(wanted);
        // Character Unlit reports isSupported=false on some D3D11 editor paths even though
        // the compiled programs load; still accept it when registered, then fall back if needed.
        if (!string.IsNullOrEmpty(wanted) &&
            ShadersByName.TryGetValue(wanted, out shader) &&
            shader != null &&
            (shader.isSupported || AcceptUnsupportedRecoveredShader(wanted)))
        {
            reason = wanted == currentShaderName
                ? (shader.isSupported ? "original" : "original (isSupported=false, forced keep)")
                : "compatible original " + wanted;
            return true;
        }

        var fallback = GetSupportedOriginalFallback(currentShaderName, isHeadPart, isHairPart);
        if (Contains(fallback, "EyeBall"))
        {
            reason = "recovered EyeBall stripped; use Prism/EyeBall bridge";
            return false;
        }

        RegisterShaderFind(fallback);
        if (!string.IsNullOrEmpty(fallback) &&
            ShadersByName.TryGetValue(fallback, out shader) &&
            shader != null &&
            (shader.isSupported || AcceptUnsupportedRecoveredShader(fallback)))
        {
            reason = "unsupported original mapped to " + fallback;
            return true;
        }

        shader = null;
        reason = "no supported recovered original shader";
        return false;
    }

    /// <summary>
    /// Some recovered bundles (notably Character Unlit) report isSupported=false in the
    /// editor/player while still having usable programs once CharacterShaderManager buffers
    /// are bound. Prefer them over Prism when the user asked for original path.
    /// Never force EyeBall (stripped white).
    /// </summary>
    private static bool AcceptUnsupportedRecoveredShader(string shaderName)
    {
        if (string.IsNullOrEmpty(shaderName))
            return false;
        if (Contains(shaderName, "EyeBall") || Contains(shaderName, "Eye Ball"))
            return false;
        return Contains(shaderName, "Character Unlit") ||
               Contains(shaderName, "CharacterUnlit") ||
               Contains(shaderName, "CharacterUnlit-Bloom") ||
               Contains(shaderName, "CharacterOutline") ||
               Contains(shaderName, "Hair") ||
               Contains(shaderName, "MaskTexture") ||
               Contains(shaderName, "MaskedRigid") ||
               Contains(shaderName, "NormalTexture") ||
               Contains(shaderName, "FakeShadow");
    }

    public static void PrepareMaterial(Material material)
    {
        if (material == null) return;

        // Keep per-material lighting through the legacy preparation helpers,
        // including the hair ShadeOn=1 and face/color-neutralization overrides.
        using var authoredLighting = new RecoveredPrismMaterialLighting.Scope(material);
        using var authoredWardrobeAlpha = new RecoveredPrismClothingRenderState.Scope(material);

        var shaderName = material.shader != null ? material.shader.name ?? "" : "";
        RecoveredPrismShaderGlobals.SetCharacterIndex(material, 0);
        // The cavity, oral meshes and lip line each use authored depth and blend states.
        if (Contains(shaderName, "MaskedRigid") || IsNativeMouthDetailMaterial(material))
            return;

        if (material.HasProperty("_Color"))
        {
            var color = material.GetColor("_Color");
            // Face-option textures such as blush use alpha as an animated
            // intensity. Zero is a valid authored state, not a missing color.
            if (!Contains(shaderName, "NormalTextureMaskBlend") && color.a <= 0.01f) color.a = 1f;
            if (color.r + color.g + color.b < 0.05f)
                color = Color.white;
            material.SetColor("_Color", color);
        }

        if (material.HasProperty("_DarkColor") && material.GetColor("_DarkColor").maxColorComponent < 0.02f)
            material.SetColor("_DarkColor", new Color(0.55f, 0.55f, 0.55f, 1f));
        if (material.HasProperty("_BrightColor") && material.GetColor("_BrightColor").maxColorComponent < 0.02f)
            material.SetColor("_BrightColor", Color.white);

        // Timeline personal-light clips are missing offline; use capture-neutral 0.5
        // so recovered CharacterOutline/Hair don't black-mul or over-boost.
        if (material.HasProperty("_PersonalLight"))
        {
            var pl = material.GetColor("_PersonalLight");
            if (pl.maxColorComponent < 0.15f || pl.a <= 0.01f)
                material.SetColor("_PersonalLight", RecoveredPrismShaderGlobals.PersonalLightNeutral);
        }

        PrepareCommonCharacterMaterial(material);
        PreparePreviewRenderState(material, shaderName);

        if (Contains(shaderName, "Hair"))
            PrepareHairMaterial(material);
        else if (Contains(shaderName, "EyeBall"))
            PrepareEyeMaterial(material);
        else if (Contains(shaderName, "NormalTextureMaskBlend"))
            PrepareNormalTextureMaskBlendMaterial(material);
        else if (Contains(shaderName, "NormalTexture"))
            PrepareNormalTextureMaterial(material);
        else if (Contains(shaderName, "CharacterOutline"))
            PrepareCharacterOutlineMaterial(material);
        else if (Contains(shaderName, "MaskTexture"))
            PrepareMaskMaterial(material);

        if (!Contains(shaderName, "NormalTextureMaskBlend") && IsFaceSurfaceMaterial(material.name))
            PrepareFaceSurfaceMaterial(material);
    }

    internal static bool IsNativeMouthDetailMaterial(Material material)
    {
        if (material == null || material.shader == null || material.shader.name != "Anim2D3D/CharacterOutline")
            return false;
        var name = material.name;
        return string.Equals(name, "M_teeth_tongue", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("M_teeth_tongue (", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "M_mouthline", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("M_mouthline (", StringComparison.OrdinalIgnoreCase);
    }

    private static void PrepareCommonCharacterMaterial(Material material)
    {
        SetColorIfInvisible(material, "_EmissionColor", Color.black);
        SetColorIfInvisible(material, "_SpecularColor", Color.white);
        SetTextureIfMissing(material, "_EmissionMap", Texture2D.blackTexture);
        SetTextureIfMissing(material, "_SpecularMap", Texture2D.whiteTexture);
        SetTextureIfMissing(material, "_RimTex", Texture2D.blackTexture);
        SetTextureIfMissing(material, "_RimEffectTex", Texture2D.whiteTexture);
        SetTextureIfMissing(material, "_ShadeTex", Texture2D.whiteTexture);
        SetTextureIfMissing(material, "_OutlineTex", Texture2D.whiteTexture);
        SetTextureIfMissing(material, "_BumpMap", Texture2D.normalTexture);
    }

    private static void PreparePreviewRenderState(Material material, string shaderName)
    {
        if (material == null)
            return;

        var isExplicitMask = Contains(shaderName, "MaskTexture") || Contains(shaderName, "MaskedRigid");
        if (isExplicitMask)
            return;

        SetFloatIfExists(material, "_ZWrite", 1f);
        SetFloatIfExists(material, "_ZTest", (float)UnityEngine.Rendering.CompareFunction.LessEqual);
        SetFloatIfExists(material, "_Cull", (float)UnityEngine.Rendering.CullMode.Back);
        // NormalTextureMaskBlend's shader selects its math from the source
        // factor itself. The authored cheek material uses DstColor/Zero;
        // replacing it with ordinary alpha blending paints its white texture
        // background over the face.
        if (!Contains(shaderName, "NormalTextureMaskBlend"))
        {
            SetFloatIfExists(material, "_BlendSrcFactor", (float)UnityEngine.Rendering.BlendMode.One);
            SetFloatIfExists(material, "_BlendDstFactor", (float)UnityEngine.Rendering.BlendMode.Zero);
        }
        SetFloatIfExists(material, "_BlendAlphaSrcFactor", (float)UnityEngine.Rendering.BlendMode.One);
        SetFloatIfExists(material, "_BlendAlphaDstFactor", (float)UnityEngine.Rendering.BlendMode.Zero);
        SetFloatIfExists(material, "_UseAlphaClip", 0f);
        SetFloatIfExists(material, "_AlphaClip", 0f);
        // Game defaults: Comp=Always(8). Body Pass often Replace(2); viewer still uses Keep
        // until mask writers run. Outline stencil Comp stays Always so silhouette draws.
        SetFloatIfExists(material, "_StencilComp", (float)UnityEngine.Rendering.CompareFunction.Always);
        SetFloatIfExists(material, "_OutlineStencilComp", (float)UnityEngine.Rendering.CompareFunction.Always);
        SetFloatIfExists(material, "_StencilPass", (float)UnityEngine.Rendering.StencilOp.Keep);
        SetFloatIfExists(material, "_StencilFail", (float)UnityEngine.Rendering.StencilOp.Keep);
        SetFloatIfExists(material, "_StencilZFail", (float)UnityEngine.Rendering.StencilOp.Keep);
        // Face overlays are authored after the facial surface (e.g. cheek at
        // queue 2400). Moving them into the opaque queue changes overlap order
        // relative to eyes, lashes and the face itself.
        if (!Contains(shaderName, "NormalTextureMaskBlend"))
            material.renderQueue = 2000;

        // Viewer has no PrismShadowMapPass caster. Keep the unshadowed path instead of
        // sampling a dummy RT under _PRISM_RECEIVE_SELF_SHADOW (game-only variant).
        if (material.IsKeywordEnabled("_PRISM_RECEIVE_SELF_SHADOW"))
            material.DisableKeyword("_PRISM_RECEIVE_SELF_SHADOW");
        // Alpha clip often discards almost everything without game mask/threshold setup.
        if (material.IsKeywordEnabled("_ALPHATEST_ON"))
            material.DisableKeyword("_ALPHATEST_ON");
        material.DisableKeyword("_MAIN_LIGHT_SHADOWS");
        material.DisableKeyword("_MAIN_LIGHT_SHADOWS_CASCADE");
        material.DisableKeyword("_MAIN_LIGHT_SHADOWS_SCREEN");
        // Prefer simpler lighting variants offline.
        material.DisableKeyword("_ADDITIONAL_LIGHTS");
        material.DisableKeyword("_CLUSTER_LIGHT_LOOP");
        material.DisableKeyword("_LIGHT_LAYERS");
        material.DisableKeyword("PROBE_VOLUMES_L1");
        material.DisableKeyword("PROBE_VOLUMES_L2");
        material.DisableKeyword("DOTS_INSTANCING_ON");
        material.enableInstancing = false;
    }

    private static void PrepareCharacterOutlineMaterial(Material material)
    {
        SetColorIfInvisible(material, "_OutlineColor", Color.black);
        SetColorIfInvisible(material, "_DarkColor", new Color(0.55f, 0.55f, 0.55f, 1f));
        SetColorIfInvisible(material, "_BrightColor", Color.white);
        // Viewer policy: disable silhouette outline expansion.
        SetFloatIfExists(material, "_OutlineWidth", 0f);
    }

    private static bool IsFaceSurfaceMaterial(string materialName)
    {
        if (string.IsNullOrEmpty(materialName))
            return false;

        var name = materialName.ToLowerInvariant();
        if (name.Contains("hole") || name.Contains("mask") || name.Contains("mouth_inner"))
            return false;

        return name.Contains("m_face") ||
            name.Contains("face") ||
            name.Contains("faceline") ||
            name.Contains("mouthline") ||
            name.Contains("teeth") ||
            name.Contains("tongue") ||
            name.Contains("cheek") ||
            name.Contains("bodyskin") ||
            name.Contains("_skin_") ||
            name.EndsWith("_skin");
    }

    private static void PrepareFaceSurfaceMaterial(Material material)
    {
        // The original game drives face/skin warmth from timeline personal-light clips.
        // In this standalone preview those clips are missing, so keep the recovered shader
        // but neutralize only obviously warm multiplier colors.
        if (material.HasProperty("_Color"))
        {
            var color = material.GetColor("_Color");
            if (color.r > color.g * 1.12f && color.g > color.b * 1.08f)
                material.SetColor("_Color", new Color(1f, 1f, 1f, Mathf.Max(1f, color.a)));
        }

        if (material.HasProperty("_PersonalLight"))
        {
            var light = material.GetColor("_PersonalLight");
            // Capture-neutral 0.5; only reset when warm-tinted or near-black.
            if (light.r > light.b * 1.12f || light.g > light.b * 1.08f || light.maxColorComponent < 0.15f)
                material.SetColor("_PersonalLight", RecoveredPrismShaderGlobals.PersonalLightNeutral);
        }

        if (material.HasProperty("_DarkColor"))
        {
            var dark = material.GetColor("_DarkColor");
            if (dark.r > dark.b * 1.18f && dark.g > dark.b * 1.08f)
                material.SetColor("_DarkColor", new Color(0.58f, 0.52f, 0.50f, Mathf.Max(1f, dark.a)));
        }

        if (material.HasProperty("_BrightColor"))
        {
            var bright = material.GetColor("_BrightColor");
            if (bright.r > bright.b * 1.12f && bright.g > bright.b * 1.04f)
                material.SetColor("_BrightColor", new Color(1f, 1f, 1f, Mathf.Max(1f, bright.a)));
        }

        if (material.HasProperty("_ShadeEffect") && material.GetFloat("_ShadeEffect") > 0.45f)
            material.SetFloat("_ShadeEffect", 0.28f);
    }

    private static void PrepareHairMaterial(Material material)
    {
        SetFloatIfExists(material, "_HairZBias", 0f);
        SetFloatIfExists(material, "_ShadeOn", 1f);
        SetFloatIfExists(material, "_ShadeEffect", 0.25f);
        SetFloatIfExists(material, "_OutlineWidth", 0.002f);
        SetFloatIfExists(material, "_AngelRingPower", 1f);
        SetFloatIfExists(material, "_RimPower", 0f);
        SetFloatIfExists(material, "_UseAlphaClip", 0f);
        SetTextureIfMissing(material, "_MaskTex", Texture2D.whiteTexture);
        SetTextureIfMissing(material, "_NoiseTex", Texture2D.grayTexture);
        SetTextureIfMissing(material, "_HairMatcapTex", Texture2D.blackTexture);
    }

    private static void PrepareEyeMaterial(Material material)
    {
        SetFloatIfExists(material, "_Parallax", 0f);
        SetFloatIfExists(material, "_IrisScale", 1f);
        SetFloatIfExists(material, "_HighlightScale", 1f);
        SetFloatIfExists(material, "_BlendSrcFactor", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        SetFloatIfExists(material, "_BlendDstFactor", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        SetFloatIfExists(material, "_ZWrite", 1f);
        // Rest gaze: game Material.SetVector(_IrisUV) writes small [x,0,x,0].
        // Do not leave OutUvConst=10 or garbage in _IrisUV.
        if (material.HasProperty("_IrisUV"))
            material.SetVector("_IrisUV", Vector4.zero);
        if (material.HasProperty("_Flip"))
            material.SetFloat("_Flip", 0f);
        SetTextureIfMissing(material, "_HighLightTex", Texture2D.blackTexture);
        // Missing iris must not default to solid white (white eyes).
        SetTextureIfMissing(material, "_IrisTex", Texture2D.blackTexture);
        SetTextureIfMissing(material, "_BaseTex", Texture2D.whiteTexture);
    }

    private static void PrepareNormalTextureMaskBlendMaterial(Material material)
    {
        SetFloatIfExists(material, "_ShadeOn", 1f);
        SetFloatIfExists(material, "_ShadeEffect", 0.2f);
        SetFloatIfExists(material, "_NormalScale", 1f);
        SetFloatIfExists(material, "_MaskBlend", 1f);
        SetTextureIfMissing(material, "_NormalTex", Texture2D.normalTexture);
        SetTextureIfMissing(material, "_MaskTex", Texture2D.whiteTexture);
        SetTextureIfMissing(material, "_BlendTex", Texture2D.whiteTexture);
    }

    private static void PrepareNormalTextureMaterial(Material material)
    {
        SetFloatIfExists(material, "_NormalScale", 1f);
        SetTextureIfMissing(material, "_NormalTex", Texture2D.normalTexture);
        SetTextureIfMissing(material, "_BumpMap", Texture2D.normalTexture);
    }

    private static void PrepareMaskMaterial(Material material)
    {
        SetTextureIfMissing(material, "_MaskTex", Texture2D.whiteTexture);
        SetFloatIfExists(material, "_BlendSrcFactor", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        SetFloatIfExists(material, "_BlendDstFactor", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        SetFloatIfExists(material, "_BlendAlphaSrcFactor", (float)UnityEngine.Rendering.BlendMode.One);
        SetFloatIfExists(material, "_BlendAlphaDstFactor", (float)UnityEngine.Rendering.BlendMode.One);
        SetFloatIfExists(material, "_ZWrite", 1f);
        SetFloatIfExists(material, "_UseAlphaClip", 0f);
    }

    private static string NormalizeShaderName(string shaderName, bool isHeadPart, bool isHairPart)
    {
        if (Contains(shaderName, "Hair Bloom"))
            return "Anim2D3D/Hair";
        if (Contains(shaderName, "Hair") || isHairPart)
            return "Anim2D3D/Hair";
        // Do not normalize eyes onto stripped Anim2D3D/EyeBall.
        if (Contains(shaderName, "EyeBall") || Contains(shaderName, "Eye Ball"))
            return shaderName;
        if (Contains(shaderName, "NormalTextureMaskBlend"))
            return "Anim2D3D/NormalTextureMaskBlend";
        if (Contains(shaderName, "NormalTexture"))
            return "Anim2D3D/NormalTexture";
        if (Contains(shaderName, "FakeShadow"))
            return "Anim2D3D/FakeShadow";
        if (Contains(shaderName, "MaskTexture"))
            return "Anim2D3D/MaskTexture";
        if (Contains(shaderName, "MaskedRigid"))
            return "Anim2D3D/MaskedRigid";
        if (Contains(shaderName, "CharacterOutline"))
            return "Anim2D3D/CharacterOutline";
        if (Contains(shaderName, "CharacterUnlit-Bloom"))
            return "Anim2D3D/CharacterUnlit-Bloom";
        if (Contains(shaderName, "Character Unlit") || Contains(shaderName, "CharacterUnlit"))
            return "Anim2D3D/CharacterOutline";
        if (Contains(shaderName, "Character") || isHeadPart)
            return "Anim2D3D/CharacterOutline";

        return shaderName;
    }

    private static string GetSupportedOriginalFallback(string shaderName, bool isHeadPart, bool isHairPart)
    {
        if (Contains(shaderName, "Hair Bloom"))
            return "Anim2D3D/Hair";
        if (Contains(shaderName, "Hair") || isHairPart)
            return "Anim2D3D/Hair";
        // Stripped recovered EyeBall must never be selected as "supported original".
        if (Contains(shaderName, "EyeBall") || Contains(shaderName, "Eye Ball") || Contains(shaderName, "Eye"))
            return null;
        if (Contains(shaderName, "NormalTextureMaskBlend"))
            return "Anim2D3D/NormalTextureMaskBlend";
        if (Contains(shaderName, "NormalTexture"))
            return "Anim2D3D/NormalTexture";
        if (Contains(shaderName, "MaskTexture"))
            return "Anim2D3D/MaskTexture";
        if (Contains(shaderName, "MaskedRigid"))
            return "Anim2D3D/MaskedRigid";
        // Prefer CharacterOutline (has FORWARD) over CharacterUnlit-Bloom (pass names stripped → hard to force-draw).
        if (Contains(shaderName, "CharacterOutline") ||
            Contains(shaderName, "Character Unlit") ||
            Contains(shaderName, "CharacterUnlit") ||
            Contains(shaderName, "Character") ||
            isHeadPart)
            return "Anim2D3D/CharacterOutline";
        return null;
    }

    /// <summary>Warm recovered Anim2D3D shaders from archive/game bundles.</summary>
    public static void Preload()
    {
        EnsureLoaded();
    }

    private static void EnsureLoaded()
    {
        // CharacterLoader can run its Awake before BundleManager has initialized
        // the installed game and download paths.
        if (_loaded || (Application.isPlaying && BundleManager.Instance == null)) return;
        _loaded = true;

        var loaded = 0;
        var supported = 0;
        var reused = 0;
        // Prefer game hash / already-loaded ABs. StreamingAssets copies of the same
        // content fail with "already loaded" after a character load.
        // Never call LoadAllAssets on the full game AB set (that freezes the player).
        var streamingRoot = Path.Combine(Application.streamingAssetsPath, "RecoveredShaders", "Bundles");
        var root = Path.Combine(Application.dataPath, "RecoveredShaders", "Bundles");
        foreach (var entry in Entries)
        {
            // Only skip if we already hold a real Shader object for this name.
            if (ShadersByName.TryGetValue(entry.ShaderName, out var existing) && existing != null)
                continue;

            try
            {
                var shader = LoadShaderForEntry(entry, streamingRoot, root, out var viaReuse);
                if (shader == null)
                {
                    Debug.LogWarning("[RecoveredPrismOriginalShaders] Shader not found: " +
                                     entry.ShaderName + " / " + entry.BundleName + " / " + entry.SourceHash);
                    continue;
                }

                RegisterShader(entry.ShaderName, shader);
                loaded++;
                if (viaReuse) reused++;
                if (shader.isSupported)
                    supported++;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[RecoveredPrismOriginalShaders] Failed to load " + entry.BundleName + ": " + ex.Message);
            }
        }

        if (!_loggedSummary)
        {
            _loggedSummary = true;
            Debug.Log($"[RecoveredPrismOriginalShaders] Loaded recovered original shaders: {loaded}, supported={supported}, reusedAlreadyLoaded={reused}");
        }
    }

    private static Shader LoadShaderForEntry(Entry entry, string streamingRoot, string archiveRoot, out bool viaReuse)
    {
        viaReuse = false;

        // 1) Game hash already in BundleManager (character load often preloads these).
        var fromMgr = TryLoadShaderFromBundleManager(entry);
        if (fromMgr != null)
        {
            viaReuse = true;
            return fromMgr;
        }

        // 2) Targeted LoadAsset from already-loaded ABs (no LoadAllAssets).
        var fromLoaded = TryLoadShaderFromAlreadyLoadedBundles(entry);
        if (fromLoaded != null)
        {
            viaReuse = true;
            return fromLoaded;
        }

        // 3) Viewer-packaged compatibility shaders only. Game content is resolved
        // by BundleManager above; never silently reopen the old external dump.
        var streamingPath = Path.Combine(streamingRoot, entry.BundleName);
        var archivePath = Path.Combine(archiveRoot, entry.BundleName);
        var bundle = LoadBundleWithFallback(entry.SourceHash, streamingPath, archivePath);
        if (bundle == null)
            return null;

        // Fresh-loaded recovered/game shader packages are small — allow LoadAllAssets<Shader>.
        return LoadShaderAsset(bundle, entry, allowNameScan: true, allowLoadAllShaders: true);
    }

    private static Shader TryLoadShaderFromBundleManager(Entry entry)
    {
        if (BundleManager.Instance == null || string.IsNullOrEmpty(entry.SourceHash))
            return null;

        try
        {
            // LoadOnly reuses already-loaded content without dep thrash.
            var ab = BundleManager.Instance.LoadOnly(entry.SourceHash);
            if (ab == null)
                return null;
            LoadedBundles[entry.SourceHash] = ab;
            // Known single-shader game hashes: LoadAllAssets is safe and path-agnostic.
            return LoadShaderAsset(ab, entry, allowNameScan: true, allowLoadAllShaders: true);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// When StreamingAssets\Hair.bundle fails because game already loaded hash Z5H…,
    /// pull the shader from the already-loaded AB (exact hash name only).
    /// Never match short names like "Hair" (hits mesh ABs) and never LoadAllAssets on them.
    /// </summary>
    private static Shader TryLoadShaderFromAlreadyLoadedBundles(Entry entry)
    {
        if (string.IsNullOrEmpty(entry.SourceHash))
            return null;

        foreach (var ab in AssetBundle.GetAllLoadedAssetBundles())
        {
            if (ab == null)
                continue;

            var name = ab.name ?? "";
            // Exact hash or path ending with /HASH. Never substring "Hair" into mesh ABs.
            if (!IsHashNamedBundle(name, entry.SourceHash))
                continue;

            var hit = LoadShaderAsset(ab, entry, allowNameScan: true, allowLoadAllShaders: true);
            if (hit != null)
            {
                LoadedBundles[entry.SourceHash] = ab;
                Debug.Log($"[RecoveredPrismOriginalShaders] Reused hash-AB '{ab.name}' for {entry.ShaderName}");
                return hit;
            }
        }

        return null;
    }

    private static Shader LoadShaderAsset(
        AssetBundle bundle,
        Entry entry,
        bool allowNameScan = true,
        bool allowLoadAllShaders = false)
    {
        if (bundle == null)
            return null;

        var shader = bundle.LoadAsset<Shader>(entry.AssetPath);
        if (shader == null)
            shader = bundle.LoadAsset<Shader>(Path.GetFileName(entry.AssetPath));
        if (shader == null)
            shader = bundle.LoadAsset<Shader>(entry.ShaderName);
        if (shader == null)
            shader = bundle.LoadAsset<Shader>(Path.GetFileNameWithoutExtension(entry.AssetPath));

        // Single-shader recovered / game-hash bundles: path in AB may differ from Entry.AssetPath.
        if (shader == null && allowLoadAllShaders)
        {
            try
            {
                var all = bundle.LoadAllAssets<Shader>();
                if (all != null && all.Length > 0)
                {
                    for (var i = 0; i < all.Length; i++)
                    {
                        if (all[i] == null) continue;
                        if (string.Equals(all[i].name, entry.ShaderName, StringComparison.OrdinalIgnoreCase) ||
                            (all[i].name != null &&
                             all[i].name.IndexOf(Path.GetFileNameWithoutExtension(entry.BundleName),
                                 StringComparison.OrdinalIgnoreCase) >= 0))
                            return all[i];
                    }
                    // One-shader bundle: take the only asset.
                    if (all.Length == 1 && all[0] != null)
                        return all[0];
                    for (var i = 0; i < all.Length; i++)
                    {
                        if (all[i] != null)
                            return all[i];
                    }
                }
            }
            catch
            {
                // ignore
            }
        }

        if (shader == null && allowNameScan)
        {
            // Only for small recovered / hash-named shader bundles (few assets).
            try
            {
                var names = bundle.GetAllAssetNames();
                if (names != null && names.Length > 0 && names.Length <= 8)
                {
                    for (var i = 0; i < names.Length; i++)
                    {
                        var n = names[i];
                        if (string.IsNullOrEmpty(n))
                            continue;
                        if (n.IndexOf("shader", StringComparison.OrdinalIgnoreCase) < 0 &&
                            n.IndexOf(Path.GetFileNameWithoutExtension(entry.AssetPath), StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        shader = bundle.LoadAsset<Shader>(n);
                        if (shader != null)
                            break;
                    }
                }
            }
            catch
            {
                // ignore
            }
        }

        return shader;
    }

    private static void RegisterShaderFind(string shaderName)
    {
        if (string.IsNullOrEmpty(shaderName))
            return;
        if (ShadersByName.TryGetValue(shaderName, out var existing) && existing != null)
            return;

        // Prefer already-registered recovered object; Shader.Find only as last cache fill.
        var found = Shader.Find(shaderName);
        if (found != null)
            RegisterShader(shaderName, found);
    }

    private static void RegisterShader(string alias, Shader shader)
    {
        if (shader == null) return;
        if (!string.IsNullOrEmpty(alias))
            ShadersByName[alias] = shader;
        if (!string.IsNullOrEmpty(shader.name))
            ShadersByName[shader.name] = shader;
    }

    private static bool IsRecoveredShaderName(string shaderName)
    {
        return Contains(shaderName, "Anim2D3D");
    }

    private static AssetBundle LoadBundleWithFallback(string sourceHash, params string[] candidates)
    {
        if (!string.IsNullOrEmpty(sourceHash) &&
            LoadedBundles.TryGetValue(sourceHash, out var byHash) &&
            byHash != null)
            return byHash;

        foreach (var path in candidates)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                continue;

            if (LoadedBundles.TryGetValue(path, out var cached) && cached != null)
                return cached;

            // Match already-loaded by file/hash name without reloading content.
            var already = FindAlreadyLoadedBundleByPathOrHash(path, sourceHash);
            if (already != null)
            {
                LoadedBundles[path] = already;
                if (!string.IsNullOrEmpty(sourceHash))
                    LoadedBundles[sourceHash] = already;
                return already;
            }

            var bundle = AssetBundle.LoadFromFile(path);
            if (bundle != null)
            {
                LoadedBundles[path] = bundle;
                if (!string.IsNullOrEmpty(sourceHash))
                    LoadedBundles[sourceHash] = bundle;
                return bundle;
            }

            // LoadFromFile null: content already loaded under another handle. Re-scan by hash.
            already = FindAlreadyLoadedBundleByPathOrHash(path, sourceHash);
            if (already != null)
            {
                LoadedBundles[path] = already;
                if (!string.IsNullOrEmpty(sourceHash))
                    LoadedBundles[sourceHash] = already;
                Debug.Log($"[RecoveredPrismOriginalShaders] Bound already-loaded AB '{already.name}' after LoadFromFile null: {path}");
                return already;
            }

            // Never LoadFromMemory — same-content AB fails and thrash freezes toggle.
            Debug.LogWarning("[RecoveredPrismOriginalShaders] LoadFromFile returned null (already loaded, no matching handle): " + path);
        }

        return null;
    }

    private static bool IsHashNamedBundle(string bundleName, string sourceHash)
    {
        if (string.IsNullOrEmpty(bundleName) || string.IsNullOrEmpty(sourceHash))
            return false;
        if (string.Equals(bundleName, sourceHash, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!bundleName.EndsWith(sourceHash, StringComparison.OrdinalIgnoreCase))
            return false;
        if (bundleName.Length == sourceHash.Length)
            return true;
        var prev = bundleName[bundleName.Length - sourceHash.Length - 1];
        return prev == '/' || prev == '\\';
    }

    private static AssetBundle FindAlreadyLoadedBundleByPathOrHash(string path, string sourceHash)
    {
        var normalizedPath = (path ?? "").Replace('\\', '/');
        var file = Path.GetFileName(normalizedPath);
        foreach (var bundle in AssetBundle.GetAllLoadedAssetBundles())
        {
            if (bundle == null)
                continue;
            var name = bundle.name ?? "";
            if (IsHashNamedBundle(name, sourceHash))
                return bundle;
            // Only exact file name matches (Hair.bundle), never substring into mesh ABs.
            if (!string.IsNullOrEmpty(file) &&
                (string.Equals(name, file, StringComparison.OrdinalIgnoreCase) ||
                 name.EndsWith("/" + file, StringComparison.OrdinalIgnoreCase) ||
                 name.EndsWith("\\" + file, StringComparison.OrdinalIgnoreCase)))
                return bundle;
            if (!string.IsNullOrEmpty(normalizedPath) &&
                string.Equals(name.Replace('\\', '/'), normalizedPath, StringComparison.OrdinalIgnoreCase))
                return bundle;
        }

        return null;
    }

    private static void SetFloatIfExists(Material material, string property, float value)
    {
        if (material.HasProperty(property))
            material.SetFloat(property, value);
    }

    private static void SetColorIfInvisible(Material material, string property, Color value)
    {
        if (!material.HasProperty(property))
            return;

        var color = material.GetColor(property);
        if (color.a <= 0.01f || color.maxColorComponent < 0.02f)
            material.SetColor(property, value);
    }

    private static void SetTextureIfMissing(Material material, string property, Texture texture)
    {
        if (!material.HasProperty(property) || material.GetTexture(property) != null)
            return;

        var propertyIndex = material.shader != null ? material.shader.FindPropertyIndex(property) : -1;
        if (propertyIndex >= 0)
        {
            var expected = material.shader.GetPropertyTextureDimension(propertyIndex);
            var textureIsCube = texture is Cubemap || texture.dimension == UnityEngine.Rendering.TextureDimension.Cube;
            if (expected == UnityEngine.Rendering.TextureDimension.Cube && !textureIsCube)
                return;
            if (expected != UnityEngine.Rendering.TextureDimension.Unknown &&
                expected != UnityEngine.Rendering.TextureDimension.Any &&
                expected != UnityEngine.Rendering.TextureDimension.Cube &&
                textureIsCube)
                return;
        }

        material.SetTexture(property, texture);
    }

    private static bool Contains(string value, string token)
    {
        return !string.IsNullOrEmpty(value) &&
               value.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
