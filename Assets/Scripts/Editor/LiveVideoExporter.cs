using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class LiveVideoExporter
{
    private const string BundleRoot = @"F:\1bundle_sorted\01_unity_bundle_fixed";
    private const string CandidatePath = @"C:\Users\Akuuus\Desktop\prism_live_video_stage_candidates.tsv";
    private const string OutputRoot = @"C:\Users\Akuuus\Desktop\prism_exported_live_videos";

    private static readonly string[] PriorityScenes =
    {
        "147_queenp.unity",
        "036_shineg.unity",
        "170_ineedy.unity",
        "033_plasum.unity",
        "046_apposg.unity",
    };

    [MenuItem("Tools/Prism/Export Priority Live Video Bytes")]
    public static void ExportPriorityMovies()
    {
        ExportMovies(PriorityScenes);
    }

    [MenuItem("Tools/Prism/Export All Live Video Bytes")]
    public static void ExportAllMovies()
    {
        ExportMovies(null);
    }

    public static void ExportMovies(string[] sceneFilter)
    {
        if (!File.Exists(CandidatePath))
        {
            Debug.LogError($"[LiveVideoExporter] Missing candidate file: {CandidatePath}");
            return;
        }

        Directory.CreateDirectory(OutputRoot);
        var wanted = sceneFilter != null ? new HashSet<string>(sceneFilter, StringComparer.OrdinalIgnoreCase) : null;
        var rows = ReadCandidateRows()
            .Where(row => wanted == null || wanted.Contains(row.Unity))
            .ToList();

        var report = new StringBuilder();
        report.AppendLine("Unity\tSceneHash\tVideoMarkers\tBundleHash\tAssetPath\tOutputPath\tStatus");

        int exported = 0;
        int missing = 0;
        foreach (var row in rows)
        {
            var sceneDir = Path.Combine(OutputRoot, SanitizeFileName(Path.GetFileNameWithoutExtension(row.Unity)));
            Directory.CreateDirectory(sceneDir);

            foreach (var candidate in row.Candidates)
            {
                var status = ExportCandidate(row, candidate, sceneDir, out var outputPath);
                if (status == "ok") exported++;
                else missing++;
                report.AppendLine($"{row.Unity}\t{row.SceneHash}\t{row.VideoMarkers}\t{candidate.BundleHash}\t{candidate.AssetPath}\t{outputPath}\t{status}");
            }
        }

        var manifestPath = Path.Combine(OutputRoot, "manifest.tsv");
        File.WriteAllText(manifestPath, report.ToString(), Encoding.UTF8);
        WriteDecodeNotes();
        Debug.Log($"[LiveVideoExporter] Exported {exported} movie byte assets, missing/failed {missing}. Output: {OutputRoot}");
        EditorUtility.RevealInFinder(OutputRoot);
    }

    private static string ExportCandidate(CandidateRow row, MovieCandidate candidate, string sceneDir, out string outputPath)
    {
        outputPath = "";
        var bundlePath = Path.Combine(BundleRoot, candidate.BundleHash);
        if (!File.Exists(bundlePath))
            return "missing bundle";

        AssetBundle bundle = null;
        try
        {
            bundle = AssetBundle.LoadFromFile(bundlePath);
            if (bundle == null)
                return "LoadFromFile returned null";

            var assetPath = FindAssetPath(bundle, candidate.AssetPath);
            if (string.IsNullOrEmpty(assetPath))
                return "asset path not found";

            var text = bundle.LoadAsset<TextAsset>(assetPath);
            if (text == null)
                return "TextAsset load failed";

            var fileName = $"{Path.GetFileNameWithoutExtension(row.Unity)}__{candidate.BundleHash}__{SanitizeFileName(Path.GetFileName(candidate.AssetPath))}";
            if (!fileName.EndsWith(".bytes", StringComparison.OrdinalIgnoreCase))
                fileName += ".bytes";
            outputPath = Path.Combine(sceneDir, fileName);
            File.WriteAllBytes(outputPath, text.bytes);
            return "ok";
        }
        catch (Exception ex)
        {
            return ex.GetType().Name + ": " + ex.Message;
        }
        finally
        {
            if (bundle != null)
                bundle.Unload(true);
        }
    }

    private static string FindAssetPath(AssetBundle bundle, string expected)
    {
        var names = bundle.GetAllAssetNames();
        foreach (var name in names)
            if (name.Equals(expected, StringComparison.OrdinalIgnoreCase))
                return name;

        var file = Path.GetFileName(expected);
        foreach (var name in names)
            if (Path.GetFileName(name).Equals(file, StringComparison.OrdinalIgnoreCase))
                return name;

        return names.FirstOrDefault();
    }

    private static List<CandidateRow> ReadCandidateRows()
    {
        var rows = new List<CandidateRow>();
        foreach (var line in File.ReadLines(CandidatePath).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var cols = SplitTsvLine(line);
            if (cols.Count < 4)
                continue;

            var row = new CandidateRow
            {
                Unity = cols[0],
                SceneHash = cols[1],
                VideoMarkers = cols[2],
            };

            foreach (var item in cols[3].Split(';'))
            {
                var value = item.Trim();
                if (string.IsNullOrEmpty(value) || !value.EndsWith(".bytes", StringComparison.OrdinalIgnoreCase))
                    continue;

                var colon = value.IndexOf(':');
                if (colon <= 0 || colon + 1 >= value.Length)
                    continue;

                var candidate = new MovieCandidate
                {
                    BundleHash = value.Substring(0, colon),
                    AssetPath = value.Substring(colon + 1),
                };
                if (!row.Candidates.Any(x => x.BundleHash == candidate.BundleHash && x.AssetPath == candidate.AssetPath))
                    row.Candidates.Add(candidate);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static List<string> SplitTsvLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;

        for (int i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (c == '\t' && !quoted)
            {
                result.Add(current.ToString());
                current.Length = 0;
                continue;
            }

            current.Append(c);
        }

        result.Add(current.ToString());
        return result;
    }

    private static string SanitizeFileName(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "unknown";

        foreach (var c in Path.GetInvalidFileNameChars())
            value = value.Replace(c, '_');
        return value;
    }

    private static void WriteDecodeNotes()
    {
        var notesPath = Path.Combine(OutputRoot, "decode_notes.txt");
        File.WriteAllText(notesPath,
            "Exported files are raw TextAsset bytes from Prism AssetBundles.\r\n" +
            "They are likely CRI Mana / Sofdec movie data. If ffmpeg does not open them directly,\r\n" +
            "try CRI/USM-specific demux or conversion tools, then extract a frame from the converted movie.\r\n",
            Encoding.UTF8);
    }

    private sealed class CandidateRow
    {
        public string Unity;
        public string SceneHash;
        public string VideoMarkers;
        public readonly List<MovieCandidate> Candidates = new();
    }

    private sealed class MovieCandidate
    {
        public string BundleHash;
        public string AssetPath;
    }
}
