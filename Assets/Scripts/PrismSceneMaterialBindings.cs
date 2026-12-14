using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Own the scene's display copies. Prefabs and game bundle materials stay intact.
internal sealed class PrismSceneMaterialBindings : MonoBehaviour
{
    static readonly string[] ColorTextures = { "_BaseMap", "_MainTex", "_BaseColorMap", "_BaseTex", "_AlbedoTex", "_ColorTex" };
    readonly Dictionary<Material, Material> _previews = new();
    readonly Dictionary<Material, Material> _sources = new();

    internal Material GetSource(Material material) => _sources.TryGetValue(material, out var source) ? source : material;

    internal Material GetPreview(Material source, Shader shader)
    {
        if (_previews.TryGetValue(source, out var preview)) return preview;
        // Retain Unity's serialized material properties during shader exchange.
        // This also exposes authored properties when the original shader bundle
        // is not installed; the texture object is still the exact source PPtr.
        preview = new Material(source) { shader = shader, name = source.name + "_ScenePreview" };
        var property = GetColorTextureProperty(source);
        var texture = property == null ? preview.GetTexture("_MainTex") as Texture2D : source.GetTexture(property) as Texture2D;
        var uvSource = property == null ? preview : source;
        var uv = property ?? "_MainTex";
        var tint = property == null && texture != null ? preview.GetColor("_Color") : GetColor(source, property);
        if (property == null && texture == null && !source.HasProperty("_Color") && !source.HasProperty("_BaseColor"))
            tint = preview.GetColor("_Color");
        var transparent = preview.GetFloat("_Surface") > .5f || preview.GetFloat("_Mode") >= 2 ||
                          source.GetTag("RenderType", false) == "Transparent";
        var cutout = preview.GetFloat("_AlphaClip") > .5f || preview.GetFloat("_UseAlphaClip") > .5f ||
                     source.GetTag("RenderType", false) == "TransparentCutout";
        var additive = source.shader != null && source.shader.name == "Giken/3d/Texture_Add_Scroll_LightAdjust";
        transparent |= additive;
        var src = transparent ? preview.GetInt("_SrcBlend") : (int)BlendMode.One;
        var dst = transparent ? preview.GetInt("_DstBlend") : (int)BlendMode.Zero;
        if (additive) { src = (int)BlendMode.SrcAlpha; dst = (int)BlendMode.One; }
        else if (transparent && src == (int)BlendMode.One && dst == (int)BlendMode.Zero)
        { src = (int)BlendMode.SrcAlpha; dst = (int)BlendMode.OneMinusSrcAlpha; }
        var scale = uvSource.GetTextureScale(uv);
        var offset = uvSource.GetTextureOffset(uv);
        preview.renderQueue = transparent ? 3000 + Mathf.Clamp(source.renderQueue - 2100, 0, 99) : cutout ? 2450 : 2000;
        preview.SetOverrideTag("RenderType", transparent ? "Transparent" : cutout ? "TransparentCutout" : "Opaque");
        preview.SetInt("_SceneSrcBlend", src);
        preview.SetInt("_SceneDstBlend", dst);
        preview.SetInt("_SceneZWrite", transparent ? 0 : 1);
        preview.SetInt("_SceneCull", preview.GetInt("_Cull"));
        preview.SetFloat("_SceneCutout", cutout ? 1 : 0);
        preview.SetFloat("_SceneCutoff", preview.GetFloat("_Cutoff"));
        preview.SetFloat("_SceneAlphaTransform", transparent && src == (int)BlendMode.One && dst == (int)BlendMode.OneMinusSrcAlpha ? 1 : 0);
        preview.color = tint;
        preview.mainTexture = texture;
        preview.mainTextureScale = scale;
        preview.mainTextureOffset = offset;
        _previews.Add(source, preview);
        _sources.Add(preview, source);
        return preview;
    }

    internal static string GetColorTextureProperty(Material material)
    {
        if (material == null || material.shader == null) return null;
        var shader = material.shader;
        for (var i = 0; i < shader.GetPropertyCount(); i++)
        {
            if (shader.GetPropertyType(i) != ShaderPropertyType.Texture ||
                (shader.GetPropertyFlags(i) & ShaderPropertyFlags.MainTexture) == 0) continue;
            var prop = shader.GetPropertyName(i);
            if (material.GetTexture(prop) is Texture2D) return prop;
        }
        foreach (var prop in ColorTextures)
            if (material.HasProperty(prop) && material.GetTexture(prop) is Texture2D) return prop;
        return null;
    }

    internal static Color GetColor(Material material, string textureProperty)
    {
        var shader = material.shader;
        if (shader != null)
            for (var i = 0; i < shader.GetPropertyCount(); i++)
                if (shader.GetPropertyType(i) == ShaderPropertyType.Color &&
                    (shader.GetPropertyFlags(i) & ShaderPropertyFlags.MainColor) != 0)
                    return material.GetColor(shader.GetPropertyName(i));
        if (textureProperty == "_MainTex" && material.HasProperty("_Color")) return material.GetColor("_Color");
        if (material.HasProperty("_BaseColor")) return material.GetColor("_BaseColor");
        return material.HasProperty("_Color") ? material.GetColor("_Color") : Color.white;
    }

    void OnDestroy()
    {
        foreach (var preview in _previews.Values)
            if (preview != null) Destroy(preview);
    }
}
