using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

/// <summary>
/// Character-specific skin colors from the game's MstCharacterInfo table.
/// Color codes are GPU values: frame1158 independently confirms all four
/// Fuyuko codes against the game's body and face pixel-shader constants.
/// Missing or invalid data leaves the source material untouched.
/// </summary>
public static class PrismCharacterSkinColors
{
    public const string FileName = "prism_character_skin_colors.tsv";

    public readonly struct SkinColors
    {
        public readonly Color BodyBright, BodyDark, FaceBright, FaceDark;
        public SkinColors(Color bodyBright, Color bodyDark, Color faceBright, Color faceDark)
        {
            BodyBright = bodyBright;
            BodyDark = bodyDark;
            FaceBright = faceBright;
            FaceDark = faceDark;
        }
    }

    private static readonly Dictionary<int, SkinColors> ByCharacterId = new();
    private static bool _loaded;

    public static int Count { get { EnsureLoaded(); return ByCharacterId.Count; } }

    public static bool TryGet(int characterId, out SkinColors colors)
    {
        EnsureLoaded();
        return ByCharacterId.TryGetValue(characterId, out colors);
    }

    // Match the character ID on the actual albedo. Generic M_face names alone
    // cannot identify the character, and face details must not be recolored.
    public static bool TryIdentifyMaterial(Material material, out int characterId, out bool isBody)
    {
        characterId = 0;
        isBody = false;
        if (material == null || !material.HasProperty("_MainTex")) return false;
        var texture = material.GetTexture("_MainTex");
        if (texture == null || string.IsNullOrEmpty(texture.name)) return false;
        var textureName = texture.name;
        var separator = textureName.IndexOf('_');
        if (separator <= 0 || separator > 3 ||
            !int.TryParse(textureName.Substring(0, separator), NumberStyles.None,
                CultureInfo.InvariantCulture, out characterId) || characterId <= 0)
            return false;

        var suffix = textureName.Substring(separator + 1);
        if (suffix.StartsWith("bodyskin_", StringComparison.OrdinalIgnoreCase))
        {
            isBody = true;
            return true;
        }
        if (!suffix.StartsWith("face_", StringComparison.OrdinalIgnoreCase)) return false;
        return string.Equals(material.name, "M_face", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(material.name, "M_face (Instance)", StringComparison.OrdinalIgnoreCase);
    }

    public static bool ApplyFaceSurface(Material material)
    {
        if (material == null || material.shader == null ||
            !string.Equals(material.shader.name, "Anim2D3D/CharacterOutline", StringComparison.OrdinalIgnoreCase) ||
            !TryIdentifyMaterial(material, out var characterId, out var isBody) || isBody ||
            !TryGet(characterId, out var colors))
            return false;

        RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_DarkColor", colors.FaceDark);
        RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_BrightColor", colors.FaceBright);
        return true;
    }

    // AssembleCharacter.SetSkinColor (0x48BAD9D..0x48BAF1C) iterates
    // DressMeta.MeshRenderers and tests renderer.sharedMaterial.name.Contains("skin").
    // The caller supplies only the primary slot and the character's master
    // values. The albedo may be shared across multiple characters.
    internal static bool IsDressSkinPrimary(string sourceName) =>
        sourceName != null && sourceName.Contains("skin", StringComparison.Ordinal);

    public static bool ApplyDressPrimary(Material material, string sourceName, SkinColors colors)
    {
        if (!IsDressSkinPrimary(sourceName) || material == null || material.shader == null ||
            !material.shader.name.StartsWith("Anim2D3D/", StringComparison.Ordinal) ||
            !material.HasProperty("_DarkColor") || !material.HasProperty("_BrightColor"))
            return false;

        RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_DarkColor", colors.BodyDark);
        RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_BrightColor", colors.BodyBright);
        return true;
    }

    // AssembleCharacter.SetSkinColor also passes body colors to the primary
    // material of each HairMeta renderer (RVA 0x48BAC64..0x48BAD97).
    // Frame 1158 EID3664/3676 independently confirm these GPU values.
    public static bool ApplyHair(Material material, SkinColors colors)
    {
        if (material == null || material.shader == null || material.shader.name != "Anim2D3D/Hair" ||
            !material.HasProperty("_DarkColor") || !material.HasProperty("_BrightColor")) return false;
        RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_DarkColor", colors.BodyDark);
        RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_BrightColor", colors.BodyBright);
        return true;
    }

    // SetSkinColor's FaceMeta loop (RVA 0x48BAB30..0x48BAC59) sets
    // these two properties on Renderer.material, i.e. the first slot.
    // Eye/mask compatibility shaders without the properties are not recolored.
    public static bool ApplyFaceMeta(Material material, SkinColors colors)
    {
        if (material == null || material.shader == null ||
            !material.shader.name.StartsWith("Anim2D3D/", StringComparison.Ordinal) ||
            !material.HasProperty("_DarkColor") || !material.HasProperty("_BrightColor")) return false;
        RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_DarkColor", colors.FaceDark);
        RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_BrightColor", colors.FaceBright);
        return true;
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        var path = PrismDataPaths.File(FileName);
        if (!File.Exists(path))
        {
            Debug.LogWarning("[SkinColors] Game character skin data missing: " + path);
            return;
        }
        try
        {
            using var reader = new StreamReader(path);
            var headerLine = reader.ReadLine();
            if (headerLine == null) return;
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var header = headerLine.Split('\t');
            for (var i = 0; i < header.Length; i++) columns[header[i].Trim('\uFEFF', ' ')] = i;
            string[] required = { "character_id", "body_skin_bright_code", "body_skin_dark_code", "face_skin_bright_code", "face_skin_dark_code", "source" };
            foreach (var name in required)
                if (!columns.ContainsKey(name)) throw new FormatException("Missing column " + name);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var fields = line.Split('\t');
                string Field(string name) => columns[name] < fields.Length ? fields[columns[name]].Trim() : "";
                if (!string.Equals(Field("source"), "game_master", StringComparison.OrdinalIgnoreCase) ||
                    !int.TryParse(Field("character_id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0 ||
                    !ColorUtility.TryParseHtmlString(Field("body_skin_bright_code"), out var bodyBright) ||
                    !ColorUtility.TryParseHtmlString(Field("body_skin_dark_code"), out var bodyDark) ||
                    !ColorUtility.TryParseHtmlString(Field("face_skin_bright_code"), out var faceBright) ||
                    !ColorUtility.TryParseHtmlString(Field("face_skin_dark_code"), out var faceDark))
                {
                    Debug.LogWarning("[SkinColors] Ignoring invalid or unverified character row");
                    continue;
                }
                if (!ByCharacterId.TryAdd(id, new SkinColors(bodyBright, bodyDark, faceBright, faceDark)))
                    Debug.LogWarning("[SkinColors] Duplicate character ID ignored: " + id);
            }
            Debug.Log("[SkinColors] Loaded game master skin colors: " + ByCharacterId.Count);
        }
        catch (Exception ex)
        {
            ByCharacterId.Clear();
            Debug.LogWarning("[SkinColors] Could not load game master skin colors: " + ex.Message);
        }
    }
}
