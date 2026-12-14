#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public class IconExporter : EditorWindow
{
    private string _outputFolder = @"C:\Users\Akuuus\Desktop\exported_icons";
    private string _iconMapPath = "PrismData/prism_icon_map.json";
    private Vector2 _scroll;
    private List<string> _logs = new();

    [MenuItem("Tools/导出图标缩略图")]
    static void Open() => GetWindow<IconExporter>("图标导出");

    void OnGUI()
    {
        _outputFolder = EditorGUILayout.TextField("导出目录", _outputFolder);
        _iconMapPath = EditorGUILayout.TextField("IconMap JSON", _iconMapPath);

        if (GUILayout.Button("一键导出全部图标", GUILayout.Height(40)))
            ExportAll();

        EditorGUILayout.Space(10);
        _scroll = EditorGUILayout.BeginScrollView(_scroll);
        foreach (var log in _logs.TakeLast(50))
            EditorGUILayout.LabelField(log);
        EditorGUILayout.EndScrollView();
    }

    void Log(string msg)
    {
        _logs.Add(msg);
        Debug.Log(msg);
    }

    void ExportAll()
    {
        var resolvedIconMapPath = PrismDataPaths.Resolve(_iconMapPath);
        if (!File.Exists(resolvedIconMapPath))
        {
            Log("[错误] 找不到 icon map: " + resolvedIconMapPath);
            return;
        }
        Directory.CreateDirectory(_outputFolder);

        var json = File.ReadAllText(resolvedIconMapPath);
        var map = ParseIconMap(json);
        int totalExported = 0, totalSkipped = 0;

        foreach (var kvp in map)
        {
            string charId = kvp.Key;
            foreach (var icon in kvp.Value)
            {
                bool ok = ExportSingle(icon, charId);
                if (ok) totalExported++; else totalSkipped++;
            }
        }

        Log($"导出完成: {totalExported} 成功, {totalSkipped} 失败/跳过");
        AssetDatabase.Refresh();
    }

    bool ExportSingle(IconInfo icon, string charId)
    {
        var manager = BundleManager.Instance;
        if (manager == null || !manager.TryResolveBundle(icon.file, out _))
        {
            Log($"[跳过] Bundle 不存在: {icon.file}");
            return false;
        }

        var ab = manager.LoadOnly(icon.file);
        if (ab == null)
        {
            Log($"[失败] 无法加载 bundle: {icon.file}");
            return false;
        }

        Texture2D tex = null;
        try
        {
            tex = ab.LoadAsset<Texture2D>(icon.name);
            if (tex == null)
            {
                var allTex = ab.LoadAllAssets<Texture2D>();
                if (allTex.Length > 0) tex = allTex[0];
            }

            if (tex == null)
            {
                Log($"[失败] Bundle 中找不到 Texture: {icon.file} ({icon.name})");
                return false;
            }

            byte[] png = tex.EncodeToPNG();
            string safeName = string.Join("_", icon.name.Split(Path.GetInvalidFileNameChars()));
            string outPath = Path.Combine(_outputFolder, $"{charId}_{safeName}.png");
            File.WriteAllBytes(outPath, png);
            Log($"[成功] {outPath}");
            return true;
        }
        finally
        {
            manager.Unload(icon.file);
        }
    }

    // 复用你项目里的 IconEntry 结构，这里自己解析 JSON
    Dictionary<string, List<IconInfo>> ParseIconMap(string json)
    {
        var result = new Dictionary<string, List<IconInfo>>();
        // 简单 string 分割解析（避免依赖 Newtonsoft）
        int brace = json.IndexOf('{');
        int endBrace = json.LastIndexOf('}');
        if (brace < 0 || endBrace <= brace) return result;

        string body = json.Substring(brace + 1, endBrace - brace - 1);
        int i = 0;
        while (i < body.Length)
        {
            int q = body.IndexOf('"', i);
            if (q < 0) break;
            int q2 = body.IndexOf('"', q + 1);
            string key = body.Substring(q + 1, q2 - q - 1);

            int arrStart = body.IndexOf('[', q2);
            int arrEnd = body.IndexOf(']', arrStart);
            string arr = body.Substring(arrStart + 1, arrEnd - arrStart - 1);

            var list = new List<IconInfo>();
            int j = 0;
            while (j < arr.Length)
            {
                int nameIdx = arr.IndexOf("\"name\"", j);
                if (nameIdx < 0) break;
                int nameQuote = arr.IndexOf('"', nameIdx + 6);
                int nameEnd = arr.IndexOf('"', nameQuote + 1);
                string name = arr.Substring(nameQuote + 1, nameEnd - nameQuote - 1);

                int fileIdx = arr.IndexOf("\"file\"", nameEnd);
                int fileQuote = arr.IndexOf('"', fileIdx + 6);
                int fileEnd = arr.IndexOf('"', fileQuote + 1);
                string file = arr.Substring(fileQuote + 1, fileEnd - fileQuote - 1);

                list.Add(new IconInfo { name = name, file = file });
                j = fileEnd + 1;
            }

            result[key] = list;
            i = arrEnd + 1;
            while (i < body.Length && body[i] != '"') i++; // 跳到下一个 key
        }
        return result;
    }

    struct IconInfo
    {
        public string name;
        public string file;
    }
}
#endif
