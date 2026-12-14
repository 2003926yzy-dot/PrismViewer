using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

public sealed partial class ViewerUI
{
    bool _itemThumbnailProbe;
    int _itemThumbnailProbeRepaints;

    // Explicit, background-only Player self-test. No OS input or window capture.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void BootItemThumbnailProbe()
    {
        if (!Environment.GetCommandLineArgs().Contains("-prismItemThumbnailProbe")) return;
        Application.runInBackground = true;
        var viewer = FindFirstObjectByType<ViewerUI>();
        if (viewer != null) { viewer._itemThumbnailProbe = true; viewer.StartCoroutine(viewer.RunItemThumbnailProbe()); }
    }

    IEnumerator RunItemThumbnailProbe()
    {
        QualitySettings.vSyncCount = 0; Application.targetFrameRate = 30;
        _wardrobePanelOpen = false; _wardrobeCharacterDrawer = false;
        var deadline = Time.realtimeSinceStartup + 120;
        while (!_dbReady) { if (Time.realtimeSinceStartup > deadline) { Application.Quit(1); yield break; } yield return null; }
        var output = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PrismViewer_logs", "item_thumbnails_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(output);
        var records = _itemThumbnailMap.SelectMany(pair => pair.Value.Select(item => (prefab: pair.Key, item))).ToList();
        var lookupErrors = 0;
        foreach (var record in records)
        {
            _selectedChar = record.item.characterId;
            var entry = new CharacterDatabase.BundleEntry { containers = new List<string> { record.prefab } };
            if (!TryFindItemThumbnail(entry, out var found) || found.icon.name != record.item.icon.name) lookupErrors++;
        }
        Debug.Log($"[ItemThumbnailProbe] exactLookup records={records.Count} errors={lookupErrors}");
        if (records.Count == 0 || lookupErrors > 0) { Application.Quit(1); yield break; }
        var samples = new List<ItemThumbnail>();
        foreach (var character in new[] { "14", "17", "18" })
            samples.AddRange(records.Where(r => r.item.characterId == character).Select(r => r.item)
                .GroupBy(item => item.IsHairAttachment ? 0 : item.accessoryType).Select(group => group.First()));
        samples.AddRange(records.Where(r => r.item.icon.name.StartsWith("product_icon_26_"))
            .Select(r => r.item).GroupBy(item => item.icon.name.Substring("product_icon_26_".Length).Length).Select(group => group.First()));
        var failures = 0; var loadedCount = 0;
        foreach (var item in samples.GroupBy(item => item.icon.name).Select(group => group.First()))
        {
            Texture2D loaded = null;
            yield return LoadIconTextureAsync(item.icon, value => loaded = value);
            if (loaded == null) { failures++; Debug.LogError("[ItemThumbnailProbe] FAILED " + item.icon.name); continue; }
            _iconCache[item.icon.file + "|" + item.icon.name] = loaded;
            loadedCount++;
            Debug.Log($"[ItemThumbnailProbe] loaded character={item.characterId} type={item.accessoryType} source={item.source} icon={item.icon.name} texture={loaded.name} size={loaded.width}x{loaded.height}");
            SaveItemProbeTexture(loaded, Path.Combine(output, item.icon.name + ".png"));
            // Same bundle, nonexistent name: must never return an atlas/other ID.
            Texture2D wrong = null;
            yield return LoadIconTextureAsync(new IconEntry { file = item.icon.file, name = item.icon.name + "_DOES_NOT_EXIST" }, value => wrong = value);
            if (wrong != null) { failures++; Debug.LogError("[ItemThumbnailProbe] incorrect fallback " + item.icon.name); }
        }
        _selectedChar = null;
        QueueCharacterSelection("17"); _rightTab = 3; _wardrobePanelOpen = true;
        do { yield return null; if (Time.realtimeSinceStartup > deadline) { Application.Quit(1); yield break; } }
        while (IsCharacterLoadPending || CharacterLoader.Instance.IsSpringPhysicsRefreshPending);
        var mappedAccessories = _accessories.Count(entry => TryFindItemThumbnail(entry, out _));
        Debug.Log($"[ItemThumbnailProbe] character17 catalog={_accessories.Count} mapped={mappedAccessories}");
        for (var category = 0; category < AccessoryCategories.Length; category++)
        {
            _accessoryCategory = category; _accessoryScroll = Vector2.zero;
            yield return null; yield return null;
            var until = Time.realtimeSinceStartup + 8;
            while (IsIconLoadPending && Time.realtimeSinceStartup < until) yield return null;
            Debug.Log($"[ItemThumbnailProbe] category={category} matches={_accessories.Count(MatchesAccessoryCategory)} queue={_iconQueue.Count} cached={_iconCache.Count} repaint={_itemThumbnailProbeRepaints}");
        }
        _accessoryViewMode = 1; _accessoryCategory = 0; _accessoryScroll.y = 82 * 18;
        yield return new WaitForSeconds(.5f);
        var manager = BundleManager.Instance;
        if (_itemThumbnailProbeRepaints == 0)
            Debug.Log("[ItemThumbnailProbe] Batch mode: OnGUI rendering skipped. Verified metadata, category filters, actual textures and character loading; not an interactive UI capture.");
        Debug.Log($"[ItemThumbnailProbe] COMPLETE loaded={loadedCount} errors={failures} lookupErrors={lookupErrors} repaints={_itemThumbnailProbeRepaints} CResolved={manager.ResolvedBundleCount} wrapped={manager.WrappedBundleCount} aliased={manager.AliasedBundleCount} missing={manager.MissingBundleCount} output={output}");
        Application.Quit(failures == 0 && manager.MissingBundleCount == 0 ? 0 : 1);
    }

    static void SaveItemProbeTexture(Texture2D texture, string path)
    {
        var target = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32);
        var previous = RenderTexture.active;
        var readable = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
        try
        {
            Graphics.Blit(texture, target); RenderTexture.active = target;
            readable.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); readable.Apply();
            File.WriteAllBytes(path, readable.EncodeToPNG());
        }
        finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target); Destroy(readable); }
    }
}
