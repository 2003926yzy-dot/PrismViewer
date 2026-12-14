using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

// FBX carries the material slot ID through Blender's two import passes.
// The companion file carries the inputs FBX Lambert cannot represent.
internal sealed class BlenderMaterialExport
{
    const string MaterialIdPrefix = "PrismSlot_";
    public const string SlotPropertyName = "PrismMaterialSlot";

    static readonly HashSet<string> TextureProperties = new(StringComparer.Ordinal)
    {
        "_MainTex", "_BaseMap", "_BaseTex", "_ColorMap", "_ColorTex", "_Albedo",
        "_ShadeTex", "_BlendTex", "_MaskTex", "_EmissionMap", "_SpecularMap", "_SPMap",
        "_RimTex", "_RimEffectTex", "_RMask", "_OutlineTex", "_IrisTex", "_HighLightTex", "_LightTex"
    };

    static readonly HashSet<string> ValueProperties = new(StringComparer.Ordinal)
    {
        "_BaseColor", "_Color", "_DarkColor", "_BrightColor", "_ShadowColor",
        "_AmbientColor", "_EmissionColor", "_SpecularColor", "_RimColor", "_OutlineColor",
        "_ShadowThreshold", "_ShadowSmooth", "_ShadowStrength", "_ShadeOn", "_ShadeEffect",
        "_LightInfluence", "_NprStrength", "_GameColorStrength", "_GameSaturation",
        "_GameUseMaterialColorBase", "_MaskBlend", "_SpecularIntensity", "_Roughness",
        "_RimPower", "_RimIntensity", "_UseAlphaClip", "_AlphaCutoff", "_Cutoff",
        "_Cull", "_BlendSrcFactor", "_IrisUV", "_Flip", "_OutlineWidth", "_SceneCutout", "_SceneCutoff",
        "_Intensity"
    };

    [Serializable]
    sealed class Manifest
    {
        public int version = 1;
        public List<Slot> materials = new();
    }

    [Serializable]
    sealed class Slot
    {
        public string id;
        public string name;
        public string shader;
        public string renderType;
        public List<Property> properties = new();
        public List<Image> images = new();
    }

    [Serializable]
    sealed class Property
    {
        public string name;
        public float[] value;
    }

    [Serializable]
    sealed class Image
    {
        public string name;
        public string path;
        public bool srgb;
        public string wrap;
        public bool point;
        public Vector2 scale;
        public Vector2 offset;
    }

    readonly Manifest manifest = new();
    readonly Dictionary<Texture2D, string> writtenTextures = new();
    readonly List<(Image image, Texture2D texture)> images = new();

    public string Path { get; }

    public BlenderMaterialExport(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
    }

    public void RecordWrittenTexture(Texture2D texture, string path)
    {
        writtenTextures.TryAdd(texture, path);
    }

    public string Add(Material material)
    {
        var shader = material.shader;
        var slot = new Slot
        {
            id = MaterialIdPrefix + manifest.materials.Count.ToString("D6"),
            name = material.name,
            shader = shader.name,
            renderType = material.GetTag("RenderType", searchFallbacks: false)
        };
        manifest.materials.Add(slot);

        for (var i = 0; i < shader.GetPropertyCount(); i++)
        {
            var name = shader.GetPropertyName(i);
            if (TextureProperties.Contains(name))
            {
                if (material.GetTexture(name) is Texture2D texture)
                {
                    var image = new Image
                    {
                        name = name,
                        srgb = texture.isDataSRGB,
                        wrap = texture.wrapMode.ToString(),
                        point = texture.filterMode == FilterMode.Point,
                        scale = material.GetTextureScale(name),
                        offset = material.GetTextureOffset(name)
                    };
                    slot.images.Add(image);
                    images.Add((image, texture));
                }
            }
            else if (ValueProperties.Contains(name))
            {
                var type = shader.GetPropertyType(i);
                float[] value;
                if (type == ShaderPropertyType.Color)
                {
                    var color = material.GetColor(name);
                    // These two original screen passes use their serialized
                    // shader-space color directly in the stage composite.
                    if (shader.name is not ("Custom/AllinOne(ParticleSystem)" or "Giken/3d/Texture_Add_Scroll_LightAdjust"))
                        color = color.linear;
                    value = new[] { color.r, color.g, color.b, color.a };
                }
                else if (type == ShaderPropertyType.Vector)
                {
                    var vector = material.GetVector(name);
                    value = new[] { vector.x, vector.y, vector.z, vector.w };
                }
                else
                {
                    value = new[] { type == ShaderPropertyType.Int ? material.GetInteger(name) : material.GetFloat(name) };
                }
                slot.properties.Add(new Property { name = name, value = value });
            }
        }

        return slot.id;
    }

    public IEnumerator Write()
    {
        var directory = System.IO.Path.GetDirectoryName(Path);
        var textureDirectory = System.IO.Path.Combine(directory, System.IO.Path.GetFileNameWithoutExtension(Path) + "_Textures");
        var extraTextures = 0;
        foreach (var (image, texture) in images)
        {
            if (!writtenTextures.TryGetValue(texture, out var path))
            {
                Directory.CreateDirectory(textureDirectory);
                path = System.IO.Path.Combine(textureDirectory, (extraTextures++).ToString("D6") + ".png");
                FbxExporter.WriteMaterialTexture(texture, path);
                RecordWrittenTexture(texture, path);
                yield return null;
            }

            image.path = System.IO.Path.GetRelativePath(directory, path).Replace('\\', '/');
        }

        File.WriteAllText(Path, JsonUtility.ToJson(manifest, prettyPrint: false));
        Debug.Log($"[BlenderMaterials] {manifest.materials.Count} materials, {images.Count} texture inputs -> {Path}");
    }
}
