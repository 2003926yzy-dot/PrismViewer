using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

public sealed partial class ViewerUI
{
    sealed class ItemThumbnail
    {
        public string characterId, productId, source;
        public int accessoryType;
        public IconEntry icon;
        public bool IsHairAttachment => source == "game_master_hairstyle_attachment";
    }

    readonly Dictionary<string, List<ItemThumbnail>> _itemThumbnailMap = new(StringComparer.OrdinalIgnoreCase);
    int _accessoryViewMode, _accessoryCategory;
    static readonly string[] AccessoryCategories = { "全部", "眼镜", "耳饰", "妆容", "美瞳", "发饰", "其它" };

    void LoadItemThumbnailMap()
    {
        _itemThumbnailMap.Clear();
        var path = PrismDataPaths.Resolve("PrismData/prism_item_thumbnail_map.tsv");
        if (!File.Exists(path)) { Debug.LogWarning("[ItemThumbnails] Verified item index is not installed."); return; }
        using var reader = new StreamReader(path);
        var headers = (reader.ReadLine() ?? "").TrimStart('\uFEFF').Split('\t');
        int Col(string name) => Array.IndexOf(headers, name);
        var prefabCol = Col("prefab_name"); var characterCol = Col("character_id");
        var productCol = Col("product_id"); var typeCol = Col("accessory_type");
        var iconCol = Col("icon_name"); var bundleCol = Col("icon_bundle"); var sourceCol = Col("source");
        if (new[] { prefabCol, characterCol, productCol, typeCol, iconCol, bundleCol, sourceCol }.Any(i => i < 0))
        { Debug.LogError("[ItemThumbnails] Invalid index columns: " + path); return; }
        string line;
        while ((line = reader.ReadLine()) != null)
        {
            var cells = line.Split('\t');
            string Cell(int i) => i < cells.Length ? cells[i].Trim() : "";
            var source = Cell(sourceCol);
            if (source != "game_master_accessory" && source != "game_master_hairstyle_attachment") continue;
            var prefab = Path.GetFileName(Cell(prefabCol));
            if (string.IsNullOrEmpty(prefab) || string.IsNullOrEmpty(Cell(iconCol)) || string.IsNullOrEmpty(Cell(bundleCol))) continue;
            if (!_itemThumbnailMap.TryGetValue(prefab, out var items)) _itemThumbnailMap[prefab] = items = new();
            int.TryParse(Cell(typeCol), out var type);
            items.Add(new ItemThumbnail { characterId = Cell(characterCol), productId = Cell(productCol), source = source,
                accessoryType = type, icon = new IconEntry { name = Cell(iconCol), file = Cell(bundleCol) } });
        }
        Debug.Log($"[ItemThumbnails] Loaded {_itemThumbnailMap.Count} exact resource mappings.");
    }

    bool TryFindItemThumbnail(CharacterDatabase.BundleEntry entry, out ItemThumbnail thumbnail)
    {
        thumbnail = null;
        if (entry?.containers == null) return false;
        foreach (var container in entry.containers)
        {
            var name = Path.GetFileName(container);
            if (name == null || !_itemThumbnailMap.TryGetValue(name, out var candidates)) continue;
            thumbnail = candidates.FirstOrDefault(item => item.characterId == _selectedChar);
            if (thumbnail != null) return true;
        }
        return false;
    }

    Texture2D TryGetItemThumbnail(CharacterDatabase.BundleEntry entry) =>
        TryFindItemThumbnail(entry, out var item) ? GetOrQueueIconTexture(item.icon) : null;

    static string ItemTypeLabel(ItemThumbnail item) => item == null ? "未匹配图标" : item.IsHairAttachment ? "发型附属" : item.accessoryType switch
    { 1 => "眼镜", 2 => "耳饰", 3 => "妆容", 4 => "右眼美瞳", 5 => "左眼美瞳", 6 => "牙饰", _ => "配件" };

    bool MatchesAccessoryCategory(CharacterDatabase.BundleEntry entry)
    {
        if (_accessoryCategory == 0) return true;
        if (!TryFindItemThumbnail(entry, out var item)) return _accessoryCategory == 6;
        if (item.IsHairAttachment) return _accessoryCategory == 5;
        return _accessoryCategory switch
        { 1 => item.accessoryType == 1, 2 => item.accessoryType == 2, 3 => item.accessoryType == 3,
          4 => item.accessoryType == 4 || item.accessoryType == 5, 6 => item.accessoryType == 6 || item.accessoryType == 0, _ => false };
    }

    ItemThumbnail SelectedAccessoryThumbnailForSlot(int slot)
    {
        foreach (var index in _selectedAccessories.OrderBy(i => i))
        {
            if (index < 0 || index >= _accessories.Count || !TryFindItemThumbnail(_accessories[index], out var item) || item.IsHairAttachment) continue;
            if ((slot == 2 && item.accessoryType == 1) || (slot == 5 && (item.accessoryType == 2 || item.accessoryType == 3 || item.accessoryType == 6))) return item;
        }
        return null;
    }

    void DrawItemThumbnailAccessories(List<CharacterDatabase.BundleEntry> entries, HashSet<int> selected, ref Vector2 scroll,
        float height, bool visible, Action<bool> onVisibility, Action<int, bool> onToggle)
    {
        if (_itemThumbnailProbe && Event.current.type == EventType.Repaint) _itemThumbnailProbeRepaints++;
        GUILayout.BeginHorizontal();
        var nextVisible = GUILayout.Toggle(visible, GUIContent.none, _toggleStyle, GUILayout.Width(24));
        if (nextVisible != visible) onVisibility(nextVisible);
        GUILayout.Label($"配件 {entries.Count} / 已穿戴 {selected.Count}", _lblStyle);
        _accessoryViewMode = GUILayout.Toolbar(_accessoryViewMode, PartViewTabs, _segmentStyle, GUILayout.Width(120), GUILayout.Height(26));
        if (GUILayout.Button("清空", _btnStyle, GUILayout.Width(52), GUILayout.Height(26)))
        { foreach (var index in selected.ToArray()) onToggle(index, false); selected.Clear(); }
        GUILayout.EndHorizontal();
        var search = GUILayout.TextField(_accessorySearch ?? "", _searchStyle, GUILayout.Height(28));
        var category = GUILayout.Toolbar(_accessoryCategory, AccessoryCategories, _segmentStyle, GUILayout.Height(28));
        if (search != _accessorySearch || category != _accessoryCategory)
        { _accessorySearch = search; _accessoryCategory = category; scroll = Vector2.zero; }
        var filtered = Enumerable.Range(0, entries.Count).Where(i => MatchesAccessoryCategory(entries[i]) &&
            (MatchesResourceSearch(entries[i], _accessorySearch) || GetAccessorySlotLabel(entries[i]).IndexOf(_accessorySearch, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        var mapped = filtered.Count(i => TryFindItemThumbnail(entries[i], out _));
        GUILayout.Label($"显示 {filtered.Count} · 游戏图标 {mapped} · 发饰显示所属发型图", _smallStyle, GUILayout.Height(22));
        var area = GUILayoutUtility.GetRect(GUIContent.none, GUIStyle.none, GUILayout.ExpandWidth(true), GUILayout.Height(Mathf.Max(60, height - 140)));
        var columns = _accessoryViewMode == 0 ? Mathf.Clamp(Mathf.FloorToInt((area.width - 18) / 105), 3, 6) : 1;
        var rowHeight = _accessoryViewMode == 0 ? 136f : 82f;
        var contentWidth = Mathf.Max(1, area.width - 18);
        var cellWidth = contentWidth / columns;
        var rows = Mathf.CeilToInt(filtered.Count / (float)columns);
        var enabled = GUI.enabled;
        GUI.enabled = enabled && visible && !IsCharacterLoadPending;
        PushWardrobeTooltipClip(area);
        scroll = GUI.BeginScrollView(area, scroll, new Rect(0, 0, contentWidth, rows * rowHeight));
        // Only visible cards enqueue icons, including in list mode.
        var first = Mathf.Max(0, Mathf.FloorToInt(scroll.y / rowHeight));
        var last = Mathf.Min(rows, Mathf.CeilToInt((scroll.y + area.height) / rowHeight));
        for (var row = first; row < last; row++) for (var col = 0; col < columns; col++)
        {
            var offset = row * columns + col;
            if (offset >= filtered.Count) break;
            var index = filtered[offset]; var entry = entries[index];
            TryFindItemThumbnail(entry, out var item);
            var icon = TryGetItemThumbnail(entry);
            var card = new Rect(col * cellWidth + 2, row * rowHeight + 4, cellWidth - 6, rowHeight - 8);
            var isSelected = selected.Contains(index);
            var status = item == null ? "尚未匹配到当前主表中的游戏图标" : _iconFailed.Contains(item.icon.file + "|" + item.icon.name) ? "游戏图标资源未下载或不可用" : icon == null ? "正在加载游戏图标…" : item.icon.name;
            var tooltip = GetResourceRowLabel(entry, null) + "\n" + status + (item?.IsHairAttachment == true ? "\n此图属于该配件的真实发型商品" : "");
            if (WardrobeTooltipButton(card, "", tooltip, isSelected ? _wardrobeSelectedCard : _btnStyle))
            {
                var next = !isSelected;
                if (next) selected.Add(index); else selected.Remove(index);
                onToggle(index, next);
            }
            var iconSize = _accessoryViewMode == 0 ? Mathf.Min(78, card.width - 12) : 66;
            var image = new Rect(_accessoryViewMode == 0 ? card.center.x - iconSize * .5f : card.x + 6, card.y + 7, iconSize, iconSize);
            if (icon != null) GUI.DrawTexture(image, icon, ScaleMode.ScaleToFit, true);
            else
            {
                GUI.Box(image, GUIContent.none, _wardrobeSlot);
                DrawItemPlaceholderGlyph(new Rect(image.x + 15, image.y + 15, image.width - 30, image.height - 30), item?.IsHairAttachment == true, new Color(.65f, .7f, .72f));
                GUI.Label(new Rect(image.x, image.yMax - 18, image.width, 16), item == null ? "暂无图标" : icon == null && _iconFailed.Contains(item.icon.file + "|" + item.icon.name) ? "未下载" : "加载中", _itemPlaceholderLabel);
            }
            var textX = _accessoryViewMode == 0 ? card.x + 5 : image.xMax + 12;
            var textY = _accessoryViewMode == 0 ? image.yMax + 3 : card.y + 12;
            var textWidth = _accessoryViewMode == 0 ? card.width - 10 : card.xMax - textX - 8;
            GUI.Label(new Rect(textX, textY, textWidth, 19), ItemTypeLabel(item), _smallStyle);
            GUI.Label(new Rect(textX, textY + 19, textWidth, 20), GetCompactResourceName(entry, _accessoryViewMode == 0 ? 14 : 48, null), _smallStyle);
            if (isSelected) GUI.Label(new Rect(card.x + 5, card.y - 3, 58, 18), "已穿戴", _wardrobeBadge);
        }
        GUI.EndScrollView(); PopWardrobeTooltipClip(); GUI.enabled = enabled;
    }
}
