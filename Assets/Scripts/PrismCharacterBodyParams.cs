using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

/// <summary>
/// Per-character Magica body parameters from game MasterData.MstCharacterInfo.
/// Mapping used by AssembleCharacter._applyParamForMagica:
///   height &lt;- HeightScale, bust &lt;- Shape, head &lt;- HeadShape
/// Raw master values are remapped using each controller's authored body range.
/// </summary>
public static class PrismCharacterBodyParams
{
    public const string FileName = "prism_character_body_params.tsv";
    public const float Neutral = 0.5f;

    public readonly struct BodyParams
    {
        public readonly float Height;
        public readonly float Bust;
        public readonly float Head;
        public readonly bool IsFromMaster;

        public BodyParams(float height, float bust, float head, bool isFromMaster)
        {
            Height = height;
            Bust = bust;
            Head = head;
            IsFromMaster = isFromMaster;
        }

        public static BodyParams NeutralParams => new BodyParams(Neutral, Neutral, Neutral, false);

        public override string ToString() =>
            $"h={Height:F3}, b={Bust:F3}, head={Head:F3}, master={IsFromMaster}";
    }

    static readonly Dictionary<string, BodyParams> ByCharacterId =
        new Dictionary<string, BodyParams>(StringComparer.OrdinalIgnoreCase);

    static bool _loaded;
    static string _loadedPath;
    static int _rowCount;

    public static int Count
    {
        get
        {
            EnsureLoaded();
            return _rowCount;
        }
    }

    public static string LoadedPath
    {
        get
        {
            EnsureLoaded();
            return _loadedPath;
        }
    }

    public static void Reload()
    {
        _loaded = false;
        ByCharacterId.Clear();
        _rowCount = 0;
        _loadedPath = null;
        EnsureLoaded();
    }

    public static BodyParams Get(string characterId)
    {
        EnsureLoaded();
        if (string.IsNullOrWhiteSpace(characterId))
            return BodyParams.NeutralParams;

        var key = characterId.Trim();
        if (ByCharacterId.TryGetValue(key, out var found))
            return found;

        // "019" / "19" / leading zeros
        if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
        {
            var bare = n.ToString(CultureInfo.InvariantCulture);
            if (ByCharacterId.TryGetValue(bare, out found))
                return found;
            var padded = n.ToString("D3", CultureInfo.InvariantCulture);
            if (ByCharacterId.TryGetValue(padded, out found))
                return found;
        }

        return BodyParams.NeutralParams;
    }

    public static void ApplyToModel(GameObject modelRoot, string characterId, bool log = false)
    {
        if (modelRoot == null)
            return;

        var body = Get(characterId);
        ApplyToModel(modelRoot, body, log);
    }

    public static void ApplyToModel(GameObject modelRoot, BodyParams body, bool log = false)
    {
        if (modelRoot == null)
            return;

        var groups = modelRoot.GetComponentsInChildren<PRISM.Module.CustomMagicaCloth.MagicaClothGroup>(true);
        var appliedGroups = 0;
        if (groups != null)
        {
            foreach (var group in groups)
            {
                if (group == null) continue;
                try
                {
                    group.ApplyBodyParam(body.Height, body.Bust, body.Head);
                    appliedGroups++;
                }
                catch (Exception ex)
                {
                    if (log)
                        Debug.LogWarning("[BodyParams] group ApplyBodyParam failed: " + ex.Message);
                }
            }
        }

        var controllers = modelRoot.GetComponentsInChildren<PRISM.Module.CustomMagicaCloth.MagicaClothController>(true);
        var appliedControllers = 0;
        if (controllers != null)
        {
            foreach (var c in controllers)
            {
                if (c == null) continue;
                try
                {
                    PRISM.Module.CustomMagicaCloth.AffectedByBodyParamExtensions.ApplyBodyParam(
                        c, body.Height, body.Bust, body.Head);
                    appliedControllers++;
                }
                catch (Exception ex)
                {
                    if (log)
                        Debug.LogWarning("[BodyParams] controller ApplyBodyParam failed: " + ex.Message);
                }
            }
        }

        if (log)
            Debug.Log($"[BodyParams] applied {body} groups={appliedGroups} controllers={appliedControllers} path={_loadedPath}");
    }

    static void EnsureLoaded()
    {
        if (_loaded)
            return;
        _loaded = true;

        var path = PrismDataPaths.File(FileName);
        _loadedPath = path;
        if (!File.Exists(path))
        {
            Debug.LogWarning(
                $"[BodyParams] Missing {FileName}. Using neutral 0.5 for all characters. " +
                "Dump with: python tools/runtime_master_dump/dump_character_body_params.py");
            return;
        }

        try
        {
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0)
                return;

            var header = lines[0].Split('\t');
            var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Length; i++)
                col[header[i].Trim()] = i;

            int Col(params string[] names)
            {
                foreach (var n in names)
                    if (col.TryGetValue(n, out var idx))
                        return idx;
                return -1;
            }

            var idCol = Col("character_id", "id", "MstCharacterInfoId");
            // Prefer raw master columns; height_scale can be >1 (skeleton scale).
            // Magica receivers normalize to their own range before clamping.
            var heightCol = Col("height_scale", "HeightScale", "height");
            var bustCol = Col("shape", "Shape", "bust");
            var headCol = Col("head_shape", "HeadShape", "head");
            if (idCol < 0)
            {
                Debug.LogWarning($"[BodyParams] {FileName} missing character_id column");
                return;
            }

            for (var lineIndex = 1; lineIndex < lines.Length; lineIndex++)
            {
                var line = lines[lineIndex];
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
                    continue;
                var cells = line.Split('\t');
                if (idCol >= cells.Length)
                    continue;
                var id = cells[idCol].Trim();
                if (string.IsNullOrEmpty(id))
                    continue;

                var height = ReadCell(cells, heightCol, Neutral);
                var bust = ReadCell(cells, bustCol, Neutral);
                var head = ReadCell(cells, headCol, Neutral);
                var body = new BodyParams(height, bust, head, true);
                ByCharacterId[id] = body;
                if (int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                {
                    ByCharacterId[n.ToString(CultureInfo.InvariantCulture)] = body;
                    ByCharacterId[n.ToString("D3", CultureInfo.InvariantCulture)] = body;
                }
                _rowCount++;
            }

            Debug.Log($"[BodyParams] Loaded {_rowCount} characters from {path}");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[BodyParams] Failed to load {path}: {ex.Message}");
        }
    }

    static float ReadCell(string[] cells, int index, float fallback)
    {
        if (index < 0 || index >= cells.Length)
            return fallback;
        var raw = cells[index].Trim();
        if (string.IsNullOrEmpty(raw))
            return fallback;
        if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return fallback;
        if (float.IsNaN(value) || float.IsInfinity(value))
            return fallback;
        // Keep master values as-authored; HeightScale may exceed 1. The game's
        // receiver-specific range normalization happens before curve sampling.
        return value;
    }

    public static BodyParams ForMagica(BodyParams body)
    {
        // Do not clamp raw HeightScale to 1 before receiver range normalization.
        return body;
    }
}
