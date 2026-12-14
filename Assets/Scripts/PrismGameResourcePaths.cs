using System;
using System.IO;
using System.Text;

/// <summary>Read-only access to the game's sharded download/installation bundles.</summary>
public static class PrismGameResourcePaths
{
    public const string DefaultGameInstallRoot = @"C:\DMMGAMES\SONGforPRISM";

    [Serializable] sealed class DmmConfig { public DmmProduct[] contents; }
    [Serializable] sealed class DmmProduct { public string productId; public DmmInstall detail; }
    [Serializable] sealed class DmmInstall { public bool installed; public string path; }

    public static string DetectInstallRoot()
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "dmmgameplayer5", "dmmgame.cnf");
        if (!File.Exists(file)) return DefaultGameInstallRoot;
        try
        {
            var config = UnityEngine.JsonUtility.FromJson<DmmConfig>(File.ReadAllText(file));
            var prism = Array.Find(config?.contents ?? Array.Empty<DmmProduct>(),
                product => product?.productId == "prism" && product.detail?.installed == true);
            if (prism == null) return DefaultGameInstallRoot;
            var root = prism.detail.path;
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root) ||
                !File.Exists(Path.Combine(root, "imasscprism.exe")) || !Directory.Exists(InstallationBundleRoot(root)))
                throw new InvalidDataException("Invalid SONG for PRISM installation in DMM Game Player: " + root);
            UnityEngine.Debug.Log("[BundleMgr] Found SONG for PRISM via DMM Game Player: " + root);
            return root;
        }
        catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException ||
                                   ex is InvalidDataException)
        {
            throw new InvalidDataException("[BundleMgr] DMM installation lookup failed: " + ex.Message +
                ". Set -prismGameRoot explicitly to select another installation.", ex);
        }
    }

    public readonly struct BundleLocation
    {
        public readonly string Path;
        public readonly ulong Offset;

        public BundleLocation(string path, ulong offset)
        {
            Path = path;
            Offset = offset;
        }
    }

    public static string DefaultDownloadRoot => Path.GetFullPath(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "..", "LocalLow", "BNE", "imasscprism", "D"));

    public static string InstallationBundleRoot(string installRoot) => Path.Combine(
        string.IsNullOrWhiteSpace(installRoot) ? DefaultGameInstallRoot : installRoot,
        "imasscprism_Data", "StreamingAssets", "L");

    public static bool TryFind(string root, string fileName, out BundleLocation location, out string error)
    {
        location = default;
        error = null;
        // Catalog bundle IDs are filenames, never arbitrary paths into the game.
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrEmpty(fileName) ||
            fileName == "." || fileName == ".." || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            fileName.IndexOf('/') >= 0 || fileName.IndexOf('\\') >= 0)
            return false;

        var flat = Path.Combine(root, fileName);
        if (TryReadLocation(flat, out location, out error))
            return true;
        if (fileName.Length < 2)
            return false;
        var sharded = Path.Combine(root, fileName.Substring(0, 2), fileName);
        if (TryReadLocation(sharded, out location, out var shardedError))
            return true;
        error = shardedError ?? error;
        return false;
    }

    public static bool TryReadLocation(string path, out BundleLocation location, out string error)
    {
        location = default;
        error = null;
        if (!File.Exists(path))
            return false;
        try
        {
            // Native PRISM files contain a four-byte wrapper before UnityFS.
            // Unity's file-offset API reads them in place; do not rewrite game data
            // or allocate/copy entire bundles to memory on the main thread.
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var header = new byte[128];
                var count = 0;
                while (count < header.Length)
                {
                    var n = stream.Read(header, count, header.Length - count);
                    if (n == 0) break;
                    count += n;
                }
                if (HasBundleSignature(header, count, 0))
                    location = new BundleLocation(path, 0);
                else if (HasBundleSignature(header, count, 4))
                    location = new BundleLocation(path, 4);
                else
                {
                    error = "Unsupported or incomplete game bundle header: " + path;
                    return false;
                }
                var start = (int)location.Offset;
                if (Encoding.ASCII.GetString(header, start, 8) == "UnityFS\0")
                {
                    // A signature alone also accepts partially downloaded files.
                    // Read only the fixed-size header, not the compressed payload.
                    var position = start + 12;
                    for (var field = 0; field < 2; ++field)
                    {
                        while (position < count && header[position] != 0) ++position;
                        if (position >= count) { error = "Incomplete UnityFS size header: " + path; location = default; return false; }
                        ++position;
                    }
                    if (position + 8 > count) { error = "Incomplete UnityFS size header: " + path; location = default; return false; }
                    ulong declared = 0;
                    for (var i = 0; i < 8; ++i) declared = (declared << 8) | header[position + i];
                    var available = stream.Length - start;
                    if (declared < (ulong)(position + 8 - start) || declared > (ulong)available)
                    {
                        error = $"Incomplete game bundle: declared={declared}, available={available}. Redownload this content in the game: {path}";
                        location = default;
                        return false;
                    }
                }
            }
            return true;
        }
        catch (IOException ex) { error = path + ": " + ex.Message; }
        catch (UnauthorizedAccessException ex) { error = path + ": " + ex.Message; }
        return false;
    }

    static bool HasBundleSignature(byte[] header, int count, int offset)
    {
        if (count < offset + 8) return false;
        var signature = Encoding.ASCII.GetString(header, offset, Math.Min(9, count - offset));
        return signature.StartsWith("UnityFS\0", StringComparison.Ordinal) ||
               signature.StartsWith("UnityRaw\0", StringComparison.Ordinal) ||
               signature.StartsWith("UnityWeb\0", StringComparison.Ordinal);
    }
}
