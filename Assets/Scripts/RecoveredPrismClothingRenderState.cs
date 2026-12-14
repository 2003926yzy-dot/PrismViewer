using System;
using UnityEngine;

// Wardrobe atlases, including accessory decals, contain transparent padding.
// Keep the authored alpha and blend state when applying preview defaults.
public static class RecoveredPrismClothingRenderState
{
    private static bool IsWardrobeSurface(Material material)
    {
        var name = material != null ? material.name : string.Empty;
        return name.IndexOf("_dress_", StringComparison.OrdinalIgnoreCase) >= 0 ||
               name.IndexOf("_acce_", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public readonly struct Scope : IDisposable
    {
        readonly Material target;
        readonly int mask, queue;
        readonly bool alphaTest;
        readonly float clip, alphaClip, cutoff, alphaCutoff, src, dst, alphaSrc, alphaDst;

        public Scope(Material material, Material source = null)
        {
            source = source != null ? source : material;
            target = IsWardrobeSurface(source) ? material : null;
            mask = 0; queue = source != null ? source.renderQueue : 2000;
            alphaTest = source != null && source.IsKeywordEnabled("_ALPHATEST_ON");
            clip = alphaClip = cutoff = alphaCutoff = src = dst = alphaSrc = alphaDst = 0;
            if (target == null) return;
            if (source.HasProperty("_UseAlphaClip")) { mask |= 1; clip = source.GetFloat("_UseAlphaClip"); }
            if (source.HasProperty("_AlphaClip")) { mask |= 2; alphaClip = source.GetFloat("_AlphaClip"); }
            if (source.HasProperty("_Cutoff")) { mask |= 4; cutoff = source.GetFloat("_Cutoff"); }
            if (source.HasProperty("_AlphaCutoff")) { mask |= 128; alphaCutoff = source.GetFloat("_AlphaCutoff"); }
            else if ((mask & 4) != 0) { mask |= 128; alphaCutoff = cutoff; }
            if (source.HasProperty("_BlendSrcFactor")) { mask |= 8; src = source.GetFloat("_BlendSrcFactor"); }
            if (source.HasProperty("_BlendDstFactor")) { mask |= 16; dst = source.GetFloat("_BlendDstFactor"); }
            if (source.HasProperty("_BlendAlphaSrcFactor")) { mask |= 32; alphaSrc = source.GetFloat("_BlendAlphaSrcFactor"); }
            if (source.HasProperty("_BlendAlphaDstFactor")) { mask |= 64; alphaDst = source.GetFloat("_BlendAlphaDstFactor"); }
        }

        public void Dispose()
        {
            if (target == null) return;
            Set(1, "_UseAlphaClip", clip); Set(2, "_AlphaClip", alphaClip); Set(4, "_Cutoff", cutoff);
            Set(128, "_AlphaCutoff", alphaCutoff);
            Set(8, "_BlendSrcFactor", src); Set(16, "_BlendDstFactor", dst);
            Set(32, "_BlendAlphaSrcFactor", alphaSrc); Set(64, "_BlendAlphaDstFactor", alphaDst);
            target.renderQueue = queue;
            if (alphaTest) target.EnableKeyword("_ALPHATEST_ON"); else target.DisableKeyword("_ALPHATEST_ON");
        }

        void Set(int bit, string property, float value)
        { if ((mask & bit) != 0 && target.HasProperty(property)) target.SetFloat(property, value); }
    }
}
