using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

public sealed partial class ViewerUI
{
    string _animationCatalogStatus;
    readonly List<ClassifiedAnimation> _filteredAnimations = new();
    string _animationFilterSearch;
    int _animationFilterTab = -1, _animationFilterRevision = -1;
    int _incompatibleSDAnimationCount;

    IEnumerator ClassifyAnimations()
    {
        _shortAnimations.Clear(); _longAnimations.Clear(); _liveAnimations.Clear(); _lipAnimations.Clear();
        _animationClassificationReady = false; _animationClassifyDone = 0; _animationClassifyTotal = 0;
        _ignoredAnimationCount = 0; _animationRoleRevision = -1; InvalidateAnimationFilter();
        _incompatibleSDAnimationCount = 0;
        _animationCatalogStatus = "正在读取已验证的人形动作索引…";
        var path = PrismDataPaths.Resolve("PrismData/prism_animation_clip_catalog.tsv");
        var task = PrismAnimationClipCatalog.BeginLoad(path);
        while (!task.IsCompleted) yield return null;
        if (task.Status != System.Threading.Tasks.TaskStatus.RanToCompletion)
        {
            _animationCatalogStatus = "人形动作索引读取失败，请检查安装文件";
            Debug.LogWarning("[UI] Verified animation catalog unavailable: " + task.Exception);
            _animationClassifier = null; _animationClassificationReady = true; yield break;
        }
        var snapshot = task.Result;
        var db = CharacterDatabase.Instance;
        var entries = db.AllEntries.GroupBy(entry => entry.BundleName).ToDictionary(group => group.Key, group => group.First());
        var seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        _animationClassifyTotal = snapshot.Clips.Count;
        foreach (var row in snapshot.Clips)
        {
            if (_animationClassifyDone > 0 && _animationClassifyDone % 256 == 0)
            {
                yield return null;
                while (IsCharacterLoadPending || CharacterLoader.Instance != null && CharacterLoader.Instance.IsSpringPhysicsRefreshPending)
                    yield return null;
            }
            _animationClassifyDone++;
            if (!row.IsHumanoid) { _ignoredAnimationCount++; continue; }
            // Same-name standalone and BodyAsset clips can differ. Always use
            // the game's exact BodyAnimationAsset.clip when one is indexed.
            var source = PrismBodyAnimationCatalog.Find(db.AllEntries, row.Name);
            var clip = source != null ? snapshot.Find(source.entry.BundleName, source.clipName) : row;
            if (clip == null || !clip.IsHumanoid || IsNonBodyAnimationClip(clip.Name)) continue;
            if (!seen.Add(clip.Identity)) continue; // identical CAB+PathID, not a name/length guess
            if (clip.IsSDMotion) { _incompatibleSDAnimationCount++; continue; }
            var role = PrismAnimationClipRoles.Get(clip.Bundle, clip.Name);
            if (role == PrismAnimationClipRole.Generic || role == PrismAnimationClipRole.Lip) continue;
            var entry = source?.entry ?? (entries.TryGetValue(clip.Bundle, out var known) ? known :
                new CharacterDatabase.BundleEntry { file = clip.Bundle,
                    containers = new List<string> { string.IsNullOrEmpty(clip.BodyAsset) ? clip.Address : clip.BodyAsset },
                    assets = new List<CharacterDatabase.AssetInfo> { new() { type = "AnimationClip", name = clip.Name } } });
            var item = new ClassifiedAnimation { entry = entry, displayName = source?.clipName ?? PrismBodyAnimationCatalog.MotionName(clip.Name),
                loadName = source?.clipName ?? (!string.IsNullOrEmpty(clip.BodyAsset) ? PrismBodyAnimationCatalog.MotionName(clip.BodyAsset) : clip.Address),
                humanMotion = true, length = clip.Length };
            (item.length >= LongAnimationSeconds ? _longAnimations : _shortAnimations).Add(item);
            if (IsLiveBodyAnimationClip(item.displayName)) _liveAnimations.Add(item);
        }
        SortAnimationLists(); InvalidateAnimationFilter();
        _animationCatalogStatus = $"非身体片段 {_ignoredAnimationCount} · 已隔离 Q版/SD 动作 {_incompatibleSDAnimationCount} · 不删除游戏资源";
        _animationClassificationReady = true; _animationClassifier = null;
        Debug.Log($"[UI] Verified humanoid catalog: all={_shortAnimations.Count + _longAnimations.Count}, short={_shortAnimations.Count}, long={_longAnimations.Count}, live={_liveAnimations.Count}, nonHuman={_ignoredAnimationCount}, incompatibleSD={_incompatibleSDAnimationCount}, bundlePreloads=0");
    }

    void InvalidateAnimationFilter() { _animationFilterTab = -1; }

    List<ClassifiedAnimation> FilteredAnimationRows()
    {
        if (_animationFilterTab == _animationDurationTab && _animationFilterSearch == _animationSearch &&
            _animationFilterRevision == PrismAnimationClipRoles.Revision)
            return _filteredAnimations;
        _filteredAnimations.Clear();
        var source = _animationDurationTab == 0 ? _shortAnimations : _animationDurationTab == 1 ? _longAnimations : _liveAnimations;
        foreach (var item in source)
            if (string.IsNullOrEmpty(_animationSearch) ||
                item.displayName.IndexOf(_animationSearch, System.StringComparison.OrdinalIgnoreCase) >= 0) _filteredAnimations.Add(item);
        _animationFilterTab = _animationDurationTab; _animationFilterSearch = _animationSearch;
        _animationFilterRevision = PrismAnimationClipRoles.Revision;
        return _filteredAnimations;
    }
}
