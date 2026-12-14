using System;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Preserve authored lighting for native character surfaces and face overlays.
/// Do not copy one captured character's values to other materials.
/// Render state, textures, character-slot remapping and bridge shaders are separate.
/// </summary>
public static class RecoveredPrismMaterialLighting
{
    public const string ImportedToonKeyword = "_PRISM_IMPORTED_LIGHTING";

    internal static bool IsImportedToon(Material material) =>
        material != null && material.shader != null && material.shader.name == "Prism/Toon" &&
        material.IsKeywordEnabled(ImportedToonKeyword);

    internal static bool IsUmaFace(Material material) =>
        material != null && material.shader != null && material.shader.name == "Prism/Face" &&
        material.GetFloat("_UseUmaFaceMaps") > 0.5f;

    /// <summary>
    /// Captured constants are already GPU values. Unity linearizes Color/Gamma
    /// material properties on upload even when they were assigned with SetVector.
    /// Encode once for that upload, so the resulting constant matches the capture.
    /// This is for captured constants only, never ordinary authored material colors.
    /// </summary>
    public static void SetCapturedGpuColor(Material material, string property, Vector4 gpuValue)
    {
        if (material == null || material.shader == null) return;
        var index = material.shader.FindPropertyIndex(property);
        if (index < 0) return;
        var convertedOnUpload = material.shader.GetPropertyType(index) == ShaderPropertyType.Color ||
            (material.shader.GetPropertyFlags(index) & ShaderPropertyFlags.Gamma) != 0;
        if (QualitySettings.activeColorSpace == ColorSpace.Linear && convertedOnUpload)
        {
            var encoded = new Color(gpuValue.x, gpuValue.y, gpuValue.z, gpuValue.w).gamma;
            material.SetVector(property, new Vector4(encoded.r, encoded.g, encoded.b, gpuValue.w));
        }
        else material.SetVector(property, gpuValue);
    }

    public static bool Preserve(Material material)
    {
        if (material == null || material.shader == null) return false;
        var name = material.shader.name;
        return name == "Anim2D3D/CharacterOutline" || name == "Anim2D3D/Hair" ||
               name == "Anim2D3D/NormalTextureMaskBlend" ||
               IsUmaFace(material);
    }

    // A value type: no per-frame heap allocation or persistent material cache.
    public readonly struct Scope : IDisposable
    {
        private readonly Material material;
        private readonly int mask;
        private readonly Color color, bright, dark, specular, emission, personal;
        private readonly float lightInfluence, shadeOn, shadeEffect, outlineWidth;

        public Scope(Material source)
        {
            material = Preserve(source) ? source : null;
            mask = 0;
            color = bright = dark = specular = emission = personal = default;
            lightInfluence = shadeOn = shadeEffect = outlineWidth = 0;
            if (material == null) return;
            if (material.HasProperty("_Color")) { mask |= 1; color = material.GetColor("_Color"); }
            if (material.HasProperty("_BrightColor")) { mask |= 2; bright = material.GetColor("_BrightColor"); }
            if (material.HasProperty("_DarkColor")) { mask |= 4; dark = material.GetColor("_DarkColor"); }
            if (material.HasProperty("_LightInfluence")) { mask |= 8; lightInfluence = material.GetFloat("_LightInfluence"); }
            if (material.HasProperty("_ShadeOn")) { mask |= 16; shadeOn = material.GetFloat("_ShadeOn"); }
            if (material.HasProperty("_ShadeEffect")) { mask |= 32; shadeEffect = material.GetFloat("_ShadeEffect"); }
            if (material.HasProperty("_SpecularColor")) { mask |= 64; specular = material.GetColor("_SpecularColor"); }
            if (material.HasProperty("_EmissionColor")) { mask |= 128; emission = material.GetColor("_EmissionColor"); }
            if (material.HasProperty("_PersonalLight")) { mask |= 256; personal = material.GetColor("_PersonalLight"); }
            if (material.HasProperty("_OutlineWidth")) { mask |= 512; outlineWidth = material.GetFloat("_OutlineWidth"); }
        }

        public void Dispose()
        {
            if (material == null) return;
            if ((mask & 1) != 0) material.SetColor("_Color", color);
            if ((mask & 2) != 0) material.SetColor("_BrightColor", bright);
            if ((mask & 4) != 0) material.SetColor("_DarkColor", dark);
            if ((mask & 8) != 0) material.SetFloat("_LightInfluence", lightInfluence);
            if ((mask & 16) != 0) material.SetFloat("_ShadeOn", shadeOn);
            if ((mask & 32) != 0) material.SetFloat("_ShadeEffect", shadeEffect);
            if ((mask & 64) != 0) material.SetColor("_SpecularColor", specular);
            if ((mask & 128) != 0) material.SetColor("_EmissionColor", emission);
            if ((mask & 256) != 0) material.SetColor("_PersonalLight", personal);
            if ((mask & 512) != 0) material.SetFloat("_OutlineWidth", outlineWidth);
        }
    }
}
