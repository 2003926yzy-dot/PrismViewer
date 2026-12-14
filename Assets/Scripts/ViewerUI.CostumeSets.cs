using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

public sealed partial class ViewerUI
{
    PrismCoroutineBatch _outfitPrefetchBatch;
    string _outfitLoadStatus;
    double _outfitPreviousFrame, _outfitMaxFrameGap;
    int _outfitFramesOver100ms;
    CostumeSetLoadPlan _equippedCostumeSet;
    readonly Dictionary<string, string> _incompleteCostumes = new(StringComparer.Ordinal);

    void TrackOutfitLoadFrame()
    {
        if (_outfitLoadStatus == null) return;
        var now = Time.realtimeSinceStartupAsDouble;
        if (_outfitPreviousFrame > 0)
        {
            var milliseconds = (now - _outfitPreviousFrame) * 1000;
            _outfitMaxFrameGap = Math.Max(_outfitMaxFrameGap, milliseconds);
            if (milliseconds > 100) _outfitFramesOver100ms++;
        }
        _outfitPreviousFrame = now;
    }

    void CancelOutfitPrefetch()
    {
        if (_outfitLoadStatus != null)
            Debug.Log($"[OutfitLoad] maxFrameGapMs={_outfitMaxFrameGap:F1} framesOver100ms={_outfitFramesOver100ms} lastPhase={_outfitLoadStatus}");
        _outfitPrefetchBatch?.Dispose(); _outfitPrefetchBatch = null;
        _outfitLoadStatus = null;
        _outfitPreviousFrame = _outfitMaxFrameGap = 0; _outfitFramesOver100ms = 0;
    }

    sealed class CostumeSetLoadPlan
    {
        public CostumeSetThumbnail set;
        public int body, hair, head;
        public readonly List<int> accessories = new();
    }

    bool IsCostumeSetEquipped(CostumeSetThumbnail set) =>
        _equippedCostumeSet != null && _equippedCostumeSet.set == set &&
        _selectedBody == _equippedCostumeSet.body && _selectedHair == _equippedCostumeSet.hair &&
        _selectedAccessories.SetEquals(_equippedCostumeSet.accessories);

    static int FindExactPartIndex(List<CharacterDatabase.BundleEntry> entries, string prefab)
    {
        if (string.IsNullOrEmpty(prefab)) return -1;
        return entries.FindIndex(entry => entry.containers != null && entry.containers.Any(address =>
            string.Equals(Path.GetFileName(address), prefab, StringComparison.OrdinalIgnoreCase)));
    }

    bool TryPlanCostumeSet(int bodyIndex, out CostumeSetLoadPlan plan, out string error)
    {
        plan = null; error = null;
        if (bodyIndex < 0 || bodyIndex >= _bodies.Count) { error = "服装资源不可用"; return false; }
        var set = FindCostumeSetThumbnail(_bodies[bodyIndex]);
        if (set == null) { error = "此服装尚无游戏套装关系，请点击服装图独立更换"; return false; }
        var result = new CostumeSetLoadPlan { set = set, body = bodyIndex, hair = -1 };
        foreach (var part in set.parts.Concat(set.hairAttachments ?? Array.Empty<CostumeSetThumbnailPart>()))
        {
            if (part.role == "body") continue;
            var entries = part.role == "hair" ? _hairs : _accessories;
            var index = FindExactPartIndex(entries, part.prefab);
            // A shared (character 00) accessory may be outside this character's
            // tab. Only accept the complete prefab recorded by the game master.
            if (index < 0 && part.role != "hair" && !string.IsNullOrEmpty(part.prefab) && CharacterDatabase.Instance != null)
            {
                var shared = CharacterDatabase.Instance.AllEntries.FirstOrDefault(entry => entry.containers != null && entry.containers.Any(address =>
                    string.Equals(Path.GetFileName(address), part.prefab, StringComparison.OrdinalIgnoreCase)));
                if (shared != null) { index = entries.Count; entries.Add(shared); }
            }
            if (index < 0)
            {
                error = $"套装 {set.setId} 缺少{part.Label}资源 {part.productId}，未更换";
                return false;
            }
            if (part.role == "hair") result.hair = index;
            else if (!result.accessories.Contains(index)) result.accessories.Add(index);
        }
        if (result.hair < 0) { error = "套装发型未匹配，未更换"; return false; }
        plan = result;
        return true;
    }

    void SelectCostumeSetIndex(int bodyIndex)
    {
        if (CharacterLoader.Instance == null) return;
        if (!TryPlanCostumeSet(bodyIndex, out var plan, out var error))
        { Debug.LogWarning("[CostumeSet] " + error); ShowExportToast(error, false); return; }
        CancelDefaultPartLoad();
        StartManualPartLoad(LoadCostumeSetAsync(plan));
    }

    internal IEnumerator EquipCostumeSetForRenderProbe(string character, string prefab, string setId)
    {
        while (!_dbReady) yield return null;
        if (_selectedChar != character)
        {
            _selectedChar = character;
            MagicaClothRuntimeActivator.CurrentCharacterId = character;
            RefreshParts();
        }
        var index = FindExactPartIndex(_bodies, prefab);
        if (!TryPlanCostumeSet(index, out var plan, out var error) || plan.set.setId != setId)
            throw new InvalidOperationException($"Cloth probe: could not match set {setId} ({prefab}): {error}");
        SelectCostumeSetIndex(index);
        while (IsCharacterLoadPending || CharacterLoader.Instance.IsSpringPhysicsRefreshPending) yield return null;
        if (_selectedBody != index || !_selectedAccessories.SetEquals(plan.accessories))
            throw new InvalidOperationException($"Cloth probe: set {setId} was not equipped");
    }

    IEnumerator LoadCostumeSetAsync(CostumeSetLoadPlan plan)
    {
        var loader = CharacterLoader.Instance;
        var generation = _partsLoadGeneration;
        loader.SuspendSpringPhysicsRefresh();
        try
        {
            yield return null;
            if (generation != _partsLoadGeneration) yield break;
            var replaceCharacter = loader.CurrentHead == null || loader.CurrentCharacterId != _selectedChar;
            string error = null;
            yield return EquipPlannedCostumeAsync(plan, generation, replaceCharacter, result => error = result);
            if (generation != _partsLoadGeneration) yield break;
            if (error != null)
            {
                ShowExportToast(error, false);
                yield break;
            }
            if (replaceCharacter) loader.FrameModelForViewer("CostumeSet");
            ShowExportToast("已更换整套服装、发型和配件", true);
        }
        finally
        {
            CancelOutfitPrefetch();
            loader.ResumeSpringPhysicsRefresh();
            if (generation == _partsLoadGeneration) _manualPartLoader = null;
        }
    }

    IEnumerator EquipPlannedCostumeAsync(CostumeSetLoadPlan plan, int generation, bool replaceCharacter, Action<string> finished)
    {
        var loader = CharacterLoader.Instance;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var body = _bodies[plan.body];
        var hair = _hairs[plan.hair];
        var setId = plan.set?.setId;
        var label = setId == null ? CharacterDatabase.CharIdToName(_selectedChar) : $"套装 {setId}";
        var logKey = setId == null ? $"character={_selectedChar}" : $"set={setId}";
        var head = replaceCharacter && plan.head < _heads.Count ? _heads[plan.head] : null;
        var accessories = plan.accessories.Select(index => (index, entry: _accessories[index],
            key: GetAccessoryKey(_accessories[index], index))).ToArray();
        var parts = new List<CharacterDatabase.BundleEntry> { body, hair };
        if (head != null) parts.Add(head);
        parts.AddRange(accessories.Select(part => part.entry));
        var missing = parts.FirstOrDefault(part => BundleManager.Instance == null ||
            !BundleManager.Instance.TryResolveBundle(part.BundleName, out _));
        var reason = replaceCharacter && head == null ? "缺少角色头部" :
            missing == null ? null : $"本机缺少 {missing.containers?[0] ?? missing.BundleName}";
        if (reason == null)
        {
            _outfitLoadStatus = $"正在读取整套资源 0/{parts.Count}";
            _outfitPrefetchBatch = new PrismCoroutineBatch(parts.Distinct().Select(part => loader.PrefetchPartAsync(part)),
                concurrency: 2, onCompleted: done => _outfitLoadStatus = $"正在读取整套资源 {done}/{parts.Count}");
            yield return _outfitPrefetchBatch.Run();
            if (generation != _partsLoadGeneration) yield break;
            var error = _outfitPrefetchBatch.Error;
            _outfitPrefetchBatch.Dispose(); _outfitPrefetchBatch = null;
            if (error != null) Debug.LogException(error);
            if (error != null || parts.Any(part => !loader.IsPartPrefetched(part)))
                reason = "预制体读取失败";
            else if (loader.FindMissingCostumeBodyMesh(body) is string missingMesh)
                reason = $"缺少服装网格 {missingMesh}";
        }
        if (reason != null)
        {
            if (setId != null) _incompleteCostumes[setId] = reason;
            var detail = $"{label}：{reason}";
            Debug.LogWarning($"[CostumeSet] Skipped char={_selectedChar} outfit={label} body={body.BundleName} reason={reason}");
            finished(detail);
            yield break;
        }

        // Both initial entry and clicking a card commit the same exact plan.
        Debug.Log($"[OutfitLoad] {logKey} phase=prewarmed wallMs={clock.ElapsedMilliseconds}");
        if (replaceCharacter) loader.PrepareCharacterReplacement();
        else loader.PrepareCoordinatedPartReplacement();
        _equippedCostumeSet = null;
        _selectedBody = _selectedHair = -1;
        _selectedAccessories.Clear();
        _autoLoadedAccessoryBodyKey = ""; _autoLoadedAccessorySignatureKey = "";
        _outfitLoadStatus = "正在组装服装";
        loader.LoadBody(body);
        _bodyVisible = loader.BodyVisible = true;
        yield return null;
        if (generation != _partsLoadGeneration) yield break;
        if (head != null)
        {
            _outfitLoadStatus = "正在绑定面部";
            loader.LoadHead(head);
            loader.HeadVisible = true;
            yield return null;
            if (generation != _partsLoadGeneration) yield break;
        }
        _outfitLoadStatus = "正在绑定发型";
        loader.LoadHair(hair);
        _hairVisible = loader.HairVisible = true;
        yield return null;
        foreach (var (index, entry, key) in accessories)
        {
            if (generation != _partsLoadGeneration) yield break;
            _outfitLoadStatus = $"正在组装配件 {_selectedAccessories.Count + 1}/{accessories.Length}";
            loader.LoadAccessory(key, entry);
            _selectedAccessories.Add(index);
            yield return null;
        }
        if (generation != _partsLoadGeneration) yield break;
        if (!loader.IsCostumeAssemblyLoaded(body, hair, accessories.Select(part => part.key)))
        {
            _selectedAccessories.Clear();
            finished($"{label} 装配不完整，未标记为已穿戴");
            yield break;
        }
        _accessoryVisible = loader.AccessoryVisible = true;
        _selectedBody = plan.body; _selectedHair = plan.hair;
        if (setId != null)
        {
            _incompleteCostumes.Remove(setId);
            _equippedCostumeSet = plan;
            Debug.Log($"[CostumeSet] Equipped gameSet={setId} body={plan.set.bodyPrefab} hair={plan.set.parts[1].prefab} accessories={accessories.Length}");
        }
        Debug.Log($"[OutfitLoad] {logKey} phase=equipped wallMs={clock.ElapsedMilliseconds}");
        finished(null);
    }

#if UNITY_EDITOR
    public static void ValidateCostumeSetLoadPlans()
    {
        var go = new GameObject("__CostumeSetLoadPlanValidation");
        try
        {
            var db = go.AddComponent<CharacterDatabase>(); db.LoadIndex();
            var ui = go.AddComponent<ViewerUI>(); ui.LoadCostumeSetThumbnails();
            foreach (var sample in new[] { ("11", "m_dress_2333_11prsd_00.prefab", "611001", 2),
                ("20", "m_dress_2249_20anfm_00.prefab", "320010", 3) })
            {
                ui._selectedChar = sample.Item1;
                ui._bodies = db.GetDresses(sample.Item1); ui._hairs = db.GetHairs(sample.Item1);
                ui._accessories = db.GetAccessories(sample.Item1);
                var index = FindExactPartIndex(ui._bodies, sample.Item2);
                if (!ui.TryPlanCostumeSet(index, out var plan, out var error)) throw new Exception(error);
                if (plan.set.parts[1].productId != sample.Item3 || plan.accessories.Count < sample.Item4)
                    throw new Exception("Wrong coordinated parts: " + sample.Item2);
                Debug.Log($"[CostumeSetLoadValidation] set={plan.set.setId} body={sample.Item2} hair={plan.set.parts[1].prefab} accessories={plan.accessories.Count} exactMaster=True");
                // A missing resource must not silently replace only the dress.
                ui._hairs.Clear(); var previousBody = ui._selectedBody;
                if (ui.TryPlanCostumeSet(index, out _, out _) || ui._selectedBody != previousBody)
                    throw new Exception("Incomplete outfit mutated the current selection.");
            }
            Debug.Log("[CostumeSetLoadValidation] PASS fullSetPlanning=True missingResourceGuard=True noPlayerLaunched=True");
        }
        finally { DestroyImmediate(go); }
    }
#endif
}
