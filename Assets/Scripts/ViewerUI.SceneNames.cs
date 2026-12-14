using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

public sealed partial class ViewerUI
{
    // Descriptive labels from the specified local prefabs, not official titles.
    // Match both bundle and original root address; never infer from a number range.
    static readonly Dictionary<string, (string File, string Label)> SceneNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["YIKO3VPITDVQU77735SKE36QCE"] = ("bgmodel_0010.prefab", "办公室"),
        ["HUHSH65DZQHG7I54HYFYCVRASA"] = ("bgmodel_0011.prefab", "办公室"),
        ["RIMFTQ3D4OX62VTO6YAXQ5GIIU"] = ("bgmodel_0012.prefab", "办公室"),
        ["S5LRRKVUTF4CPWLRS4C7HYBPXQ"] = ("bgmodel_0013.prefab", "办公室"),
        ["ISKTWRSWZ62LRDI7V2WUFHKWRM"] = ("bgmodel_0014.prefab", "办公室"),
        ["PP7D5QSYXQWCBZSGSYSUY4QZM4"] = ("bgmodel_0017.prefab", "办公室"),
        ["JQYHIQKUYUPL3K62LROX3F6NYY"] = ("bgmodel_0018.prefab", "办公室"),
        ["VGOLYUYHITV6PIR4MTLX3SVWC4"] = ("bgmodel_0060.prefab", "用餐室"),
        ["WNOMQIZPAYVHOKU6E2VUYIKP5M"] = ("bgmodel_0061.prefab", "用餐室"),
        ["SMWGWJYBKH7MHV3NN6KGDYTHXQ"] = ("bgmodel_0062.prefab", "用餐室"),
        ["37E45GZR2KEPJ6PTJXPQZ24UYU"] = ("bgmodel_0065.prefab", "用餐室"),
        ["DECDI7YGFRCROOEALQHSDKJNLQ"] = ("bgmodel_0066.prefab", "用餐室"),
        ["3VGADQJDUN2SBFZ5SLOVIHG5AM"] = ("bgmodel_0070.prefab", "镜墙房间"),
        ["4YCZLGSJDILDKSX6EDH6ALNXKA"] = ("bgmodel_0050_presetpos.prefab", "角色与相机站位"),
        ["4I267MU7FDMJSET233N6KYA6KY"] = ("stage_001701.prefab", "床铺与吧台舞台"),
        ["ZZ3ICRASGKF5XBP2JJUZYQY3UM"] = ("stage_001702.prefab", "床铺与吧台舞台"),
    };

    static string GetVerifiedSceneName(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.BundleName) || !SceneNames.TryGetValue(entry.BundleName, out var name))
            return null;
        var file = Path.GetFileName(CharacterDatabase.GetSceneContainerPath(entry));
        return string.Equals(file, name.File, StringComparison.OrdinalIgnoreCase) ? name.Label : null;
    }

#if UNITY_EDITOR
    public static void ValidateSceneNames(IReadOnlyList<CharacterDatabase.BundleEntry> scenes)
    {
        foreach (var pair in SceneNames)
        {
            var entry = scenes.SingleOrDefault(item => string.Equals(item.BundleName, pair.Key, StringComparison.OrdinalIgnoreCase));
            if (entry == null || GetVerifiedSceneName(entry) != pair.Value.Label)
                throw new InvalidOperationException("Missing catalog identity: " + pair.Value.File);
            var label = GetSceneDisplayNameCompact(entry, 46);
            if (!label.StartsWith(pair.Value.Label + " · ", StringComparison.Ordinal) ||
                !label.Contains(pair.Value.File) ||
                !SceneMatchesSearch(entry, pair.Value.Label) ||
                !SceneMatchesSearch(entry, Path.GetFileNameWithoutExtension(pair.Value.File)))
                throw new InvalidOperationException("Scene alias or raw ID lost: " + pair.Value.File);
        }
        var unknown = scenes.Single(item => item.BundleName == "A6Y6YKZSOOEWEG52YHUF3GBT7U");
        if (GetVerifiedSceneName(unknown) != null || SceneMatchesSearch(unknown, "用餐室") ||
            !GetSceneDisplayNameCompact(unknown, 46).StartsWith("bgmodel_0053.prefab", StringComparison.Ordinal))
            throw new InvalidOperationException("Unverified scene acquired a label.");
        UnityEngine.Debug.Log($"[SceneNames] PASS verified={SceneNames.Count} originalIds=True chineseSearch=True unknownUnchanged=True");
    }
#endif
}
