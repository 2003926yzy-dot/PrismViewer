using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

public sealed partial class ViewerUI
{
    [Serializable]
    sealed class CostumeSetThumbnailCatalog { public CostumeSetThumbnail[] sets; }
    [Serializable]
    sealed class CostumeSetThumbnail
    {
        public string bodyPrefab, characterId, costumeId, setId, source;
        public int sortId, costumeType;
        public CostumeSetThumbnailPart[] parts;
        public CostumeSetThumbnailPart[] hairAttachments;
    }
    [Serializable]
    sealed class CostumeSetThumbnailPart
    {
        public string role, productId, prefab, iconName, iconBundle;
        public int accessoryType;
        public IconEntry Icon => new() { name = iconName, file = iconBundle };
        public string Label => role == "body" ? "服装" : role == "hair" ? "发型" : accessoryType switch
        { 1 => "眼镜", 2 => "耳饰", 3 => "妆容", 4 => "右眼美瞳", 5 => "左眼美瞳", 6 => "牙饰", _ => "配件" };
    }

    readonly Dictionary<string, List<CostumeSetThumbnail>> _costumeSetThumbnails = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, CostumeSetThumbnail> _costumeSetSelection = new(StringComparer.OrdinalIgnoreCase);

    void LoadCostumeSetThumbnails()
    {
        _costumeSetThumbnails.Clear(); _costumeSetSelection.Clear();
        var path = PrismDataPaths.Resolve("PrismData/prism_costume_set_thumbnails.json");
        if (!File.Exists(path)) { Debug.LogWarning("[CostumeSetThumbnails] Verified set index not installed."); return; }
        try
        {
            var catalog = JsonUtility.FromJson<CostumeSetThumbnailCatalog>(File.ReadAllText(path));
            foreach (var set in catalog?.sets ?? Array.Empty<CostumeSetThumbnail>())
            {
                if (set.source != "game_master_costume_set" || string.IsNullOrEmpty(set.bodyPrefab) ||
                    string.IsNullOrEmpty(set.characterId) || set.parts == null || set.parts.Length < 2 ||
                    set.parts[0].role != "body" || set.parts[1].role != "hair") continue;
                var key = set.bodyPrefab + "|" + set.characterId;
                if (!_costumeSetThumbnails.TryGetValue(key, out var list)) _costumeSetThumbnails[key] = list = new();
                list.Add(set);
            }
            Debug.Log($"[CostumeSetThumbnails] Loaded {_costumeSetThumbnails.Count} body/character pairs, {_costumeSetThumbnails.Values.Sum(v => v.Count)} real sets.");
        }
        catch (Exception e) { Debug.LogError("[CostumeSetThumbnails] " + e.Message); }
    }

    CostumeSetThumbnail FindCostumeSetThumbnail(CharacterDatabase.BundleEntry entry)
    {
        if (entry?.containers == null || string.IsNullOrEmpty(_selectedChar)) return null;
        foreach (var address in entry.containers)
        {
            var prefab = Path.GetFileName(address);
            var key = prefab + "|" + _selectedChar;
            if (_costumeSetSelection.TryGetValue(key, out var cached)) return cached;
            if (!_costumeSetThumbnails.TryGetValue(key, out var sets)) continue;
            // Keep the same costume SKU as the existing verified body thumbnail.
            // A shared mesh can have multiple products with different hair/parts.
            EnsureCostumeMasterMapLoaded();
            var costume = _costumeMasterByPrefab.TryGetValue(prefab, out var masters)
                ? SelectCostumeMaster(masters, int.TryParse(_selectedChar, out var id) ? id : -1) : null;
            var chosen = sets.FirstOrDefault(s => s.costumeId == costume?.costumeId && s.costumeType == 1) ??
                         sets.FirstOrDefault(s => s.costumeId == costume?.costumeId) ??
                         sets.FirstOrDefault(s => s.costumeType == 1) ?? sets[0];
            _costumeSetSelection[key] = chosen;
            return chosen;
        }
        return null;
    }

    void OpenCostumeSetPart(CostumeSetThumbnailPart part, int bodyIndex)
    {
        if (part.role == "body")
        {
            if (Event.current != null && Event.current.shift) SelectBodyIndex(bodyIndex);
            else SelectCostumeSetIndex(bodyIndex);
            return;
        }
        if (part.role == "hair")
        {
            _rightTab = 1; _partViewMode = 0; _hairScroll = Vector2.zero;
            _hairSearch = part.prefab ?? "";
        }
        else
        {
            _rightTab = 3; _accessoryCategory = 0; _accessoryScroll = Vector2.zero;
            _accessorySearch = part.prefab ?? "";
        }
    }

    void DrawVerifiedWardrobeOutfitCard(Rect rect, int index)
    {
        var entry = _bodies[index]; var selected = index == _selectedBody;
        var set = FindCostumeSetThumbnail(entry);
        var equippedSet = set != null && IsCostumeSetEquipped(set);
        if (selected) DrawUiRect(rect, WorkspaceSelection);
        DrawUiRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), WorkspaceLine);
        GUI.Label(new Rect(rect.x + 12, rect.y + 6, rect.width - 94, 26), $"服装 {ExtractDressId(entry)}", _wardrobeCardTitle);
        if (selected)
            GUI.Label(new Rect(rect.xMax - 78, rect.y + 9, 65, 19), equippedSet ? "已穿戴" : "已穿服装", _wardrobeBadge);
        var count = set?.parts.Length ?? 1;
        // Render only real configured parts. No fake face/expression shortcuts,
        // and no selected-row gate for the preset hairstyle/accessory images.
        const float gap = 7;
        var size = Mathf.Clamp((rect.width - 24 - gap * (count - 1)) / count, 22, 64);
        for (var slot = 0; slot < count; slot++)
        {
            var part = set?.parts[slot];
            var texture = part == null ? TryGetPartIcon(entry, "Body", out _) : GetOrQueueIconTexture(part.Icon);
            var key = part == null ? "" : part.iconBundle + "|" + part.iconName;
            var status = part == null ? "未收录套装关系" : string.IsNullOrEmpty(part.iconBundle) ? "图标未收录" : _iconFailed.Contains(key) ? "图标不可用" : "加载中";
            var label = part?.Label ?? "服装";
            var tip = part == null ? GetCompactResourceName(entry, 90, "Body") :
                $"游戏套装 {set.setId} / {label} {part.productId}\n{part.iconName}\n" +
                (texture == null ? status + "\n" : "") + (part.role == "body" ? "点击更换整套；Shift+点击仅换服装" : "点击查看对应资源，独立更换此部件");
            var thumb = new Rect(rect.x + 12 + slot * (size + gap), rect.y + 38, size, size);
            var enabled = GUI.enabled; GUI.enabled = enabled && !IsCharacterLoadPending;
            if (WardrobeTooltipButton(thumb, "", tip, _wardrobeSlot))
            { if (part == null) SelectBodyIndex(index); else OpenCostumeSetPart(part, index); }
            GUI.enabled = enabled;
            if (texture != null) GUI.DrawTexture(new Rect(thumb.x + 2, thumb.y + 2, size - 4, size - 4), texture, ScaleMode.ScaleToFit, true);
            else GUI.Label(new Rect(thumb.x, thumb.y + size * .3f, thumb.width, size * .5f), status, _itemPlaceholderLabel);
            GUI.Label(new Rect(thumb.x - 2, thumb.yMax + 1, size + 4, 17), label, _itemPlaceholderLabel);
        }
        var footer = set == null ? "单件服装" : $"套装 {set.setId}";
        if (set != null && _incompleteCostumes.TryGetValue(set.setId, out var reason))
            footer = $"套装 {set.setId} · {reason}";
        var action = new Rect(rect.xMax - 98, rect.yMax - 34, 86, 26);
        GUI.Label(new Rect(rect.x + 12, action.y + 4, action.x - rect.x - 18, 20), footer, _smallStyle);
        if (WardrobeTooltipButton(action, set == null ? "更换服装" : "整套换装", "更换服装及套装中的关联部件", _segmentStyle) &&
            !IsCharacterLoadPending) SelectCostumeSetIndex(index);
    }

#if UNITY_EDITOR
    public static void ValidateCostumeSetThumbnailIndex()
    {
        var go = new GameObject("__CostumeSetThumbnailValidation");
        try
        {
            var ui = go.AddComponent<ViewerUI>(); ui.LoadCostumeSetThumbnails();
            if (ui._costumeSetThumbnails.Count < 3000) throw new Exception("Costume set index is incomplete.");
            ui._selectedChar = "20"; ui._selectedBody = -1;
            var examples = new[] { ("0854_20mntd", "320004", 4), ("2249_20anfm", "320010", 5),
                ("0796_20th01", "20040", 3), ("2168_20smjp", "320008", 4) };
            foreach (var (name, hair, parts) in examples)
            {
                var entry = new CharacterDatabase.BundleEntry { containers = new List<string> { "m_dress_" + name + "_00.prefab" } };
                var set = ui.FindCostumeSetThumbnail(entry);
                if (set == null || set.parts.Length != parts || set.parts[1].productId != hair || set.parts.Any(p => string.IsNullOrEmpty(p.iconBundle)))
                    throw new Exception("Screenshot outfit failed: " + name);
                Debug.Log($"[CostumeSetValidation] unselected row={name} set={set.setId} hair={hair} realParts={parts} allIconsMapped=True");
            }
            Debug.Log($"[CostumeSetValidation] PASS pairs={ui._costumeSetThumbnails.Count} noPlayerLaunched=True");
        }
        finally { DestroyImmediate(go); }
    }
#endif
}
