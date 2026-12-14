using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

public sealed partial class CharacterLoader
{
    const uint MaterialCatalogMagic = 0x31434D50; // PMC1
    const int MaterialCatalogVersion = 2;
    const string MaterialCatalogFile = "prism_material_lookup.bytes";

    static byte[] CatalogDigest(string path)
    {
        using var hash = SHA256.Create();
        using var stream = File.OpenRead(path);
        return hash.ComputeHash(stream);
    }

    static string CatalogCachePath(string source) => Path.Combine(Path.GetDirectoryName(source), MaterialCatalogFile);

    static TextureCatalogSnapshot ReadTextureCatalogWithCache(string path)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        TextureCatalogSnapshot snapshot = null;
        var cache = CatalogCachePath(path);
        if (File.Exists(cache))
        {
            try
            {
                // The builder verifies the complete source SHA256 and exact
                // entries, then preserves its timestamp in the packaged copy.
                // Rehashing 160 MB with Mono's managed SHA on every selection
                // merely replaced parsing with another multi-second delay.
                // Runtime checks version/length/mtime plus the cache checksum;
                // a normal edit (even same-length) invalidates the fast path.
                using var stream = File.OpenRead(cache);
                var source = new FileInfo(path);
                snapshot = ReadCatalogCache(stream, source.Length, source.LastWriteTimeUtc.Ticks);
                snapshot.Source = "binary-v2-checksummed";
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is ArgumentException || ex is CryptographicException)
            {
                Debug.LogWarning("[CharLoader] Material lookup cache rejected; using source catalog: " + ex.Message);
            }
        }
        snapshot ??= ReadTextureCatalogText(path);
        CompleteCatalogHashes(snapshot);
        snapshot.ReadMilliseconds = watch.Elapsed.TotalMilliseconds;
        return snapshot;
    }

    static TextureCatalogSnapshot ReadTextureCatalogText(string path)
    {
        var snapshot = new TextureCatalogSnapshot();
        foreach (var line in File.ReadLines(path))
        {
            var texture = line.StartsWith("Texture2D\t", StringComparison.OrdinalIgnoreCase);
            var material = !texture && line.StartsWith("Material\t", StringComparison.OrdinalIgnoreCase);
            var bundle = !texture && !material && line.StartsWith("AssetBundle\t", StringComparison.OrdinalIgnoreCase);
            if (!texture && !material && !bundle) continue;
            var cols = line.Split('\t');
            if (cols.Length < 3) continue;
            if (texture || material)
            {
                var name = CleanMaterialName(cols[1]);
                if (string.IsNullOrEmpty(name)) continue;
                var hashes = texture ? snapshot.TextureHashes : snapshot.MaterialHashes;
                var key = (texture ? "Texture2D\t" : "Material\t") + name;
                if (!hashes.TryGetValue(key, out var prior) || string.IsNullOrEmpty(prior)) hashes[key] = cols[2];
            }
            else
            {
                if (!snapshot.BundlePaths.TryGetValue(cols[2], out var entries)) snapshot.BundlePaths[cols[2]] = entries = new();
                entries.Add(new CatalogAssetEntry(cols[0], cols[1], cols[2]));
            }
        }
        return snapshot;
    }

    static void CompleteCatalogHashes(TextureCatalogSnapshot snapshot)
    {
        foreach (var pair in snapshot.TextureHashes) snapshot.CombinedHashes[pair.Key] = pair.Value;
        foreach (var pair in snapshot.MaterialHashes) snapshot.CombinedHashes[pair.Key] = pair.Value;
    }

    void PublishTextureCatalogSnapshot(TextureCatalogSnapshot snapshot)
    {
        // The completed worker transfers ownership. Merge only the few lookups
        // made before warmup, rather than reinserting all 200k entries in one
        // UI frame. Preserve positive overrides and fill earlier negative hits.
        foreach (var pair in _catalogAssetHashCache)
            if (!string.IsNullOrEmpty(pair.Value) || !snapshot.CombinedHashes.ContainsKey(pair.Key))
                snapshot.CombinedHashes[pair.Key] = pair.Value;
        _catalogAssetHashCache = snapshot.CombinedHashes;
        if (!_textureAssetIndexLoaded)
        {
            foreach (var pair in _catalogAssetsByHashCache)
            {
                if (snapshot.BundlePaths.TryGetValue(pair.Key, out var entries)) entries.InsertRange(0, pair.Value);
                else snapshot.BundlePaths[pair.Key] = pair.Value;
            }
            _catalogAssetsByHashCache = snapshot.BundlePaths;
        }
        _textureAssetIndexLoaded = _textureAssetIndexComplete = true;
        _materialAssetIndexLoaded = _materialAssetIndexComplete = true;
    }

    static int ReadCatalogCount(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        if (count < 0 || count > 1000000) throw new InvalidDataException("Invalid material catalog count");
        return count;
    }

    static TextureCatalogSnapshot ReadCatalogCache(Stream stream, long sourceLength, long sourceTicks, byte[] sourceDigest = null)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != MaterialCatalogMagic || reader.ReadInt32() != MaterialCatalogVersion ||
            reader.ReadInt64() != sourceLength || reader.ReadInt64() != sourceTicks)
            throw new InvalidDataException("Material catalog source/version mismatch");
        var storedSourceDigest = reader.ReadBytes(32);
        if (storedSourceDigest.Length != 32 || (sourceDigest != null && !storedSourceDigest.SequenceEqual(sourceDigest)))
            throw new InvalidDataException("Material catalog source checksum mismatch");
        var digest = reader.ReadBytes(32);
        var size = reader.ReadInt32();
        if (size < 0 || size > 128 * 1024 * 1024 || stream.Length - stream.Position != size)
            throw new InvalidDataException("Invalid material catalog payload size");
        var payload = reader.ReadBytes(size);
        using var hash = SHA256.Create();
        if (!hash.ComputeHash(payload).SequenceEqual(digest)) throw new InvalidDataException("Material catalog payload checksum mismatch");
        using var data = new MemoryStream(payload, writable: false);
        using var fields = new BinaryReader(data, Encoding.UTF8);
        var result = new TextureCatalogSnapshot();
        foreach (var map in new[] { result.TextureHashes, result.MaterialHashes })
        {
            var count = ReadCatalogCount(fields);
            for (var i = 0; i < count; i++) map.Add(fields.ReadString(), fields.ReadString());
        }
        var bundles = ReadCatalogCount(fields);
        for (var i = 0; i < bundles; i++)
        {
            var key = fields.ReadString(); var count = ReadCatalogCount(fields);
            var entries = new List<CatalogAssetEntry>(count);
            for (var j = 0; j < count; j++) entries.Add(new CatalogAssetEntry(fields.ReadString(), fields.ReadString(), fields.ReadString()));
            result.BundlePaths.Add(key, entries);
        }
        if (data.Position != data.Length) throw new InvalidDataException("Trailing material catalog data");
        return result;
    }

#if UNITY_EDITOR
    static byte[] EncodeCatalogCache(TextureCatalogSnapshot snapshot, long sourceLength, long sourceTicks, byte[] sourceDigest)
    {
        using var data = new MemoryStream();
        using (var fields = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true))
        {
            foreach (var map in new[] { snapshot.TextureHashes, snapshot.MaterialHashes })
            {
                fields.Write(map.Count);
                foreach (var pair in map) { fields.Write(pair.Key); fields.Write(pair.Value); }
            }
            fields.Write(snapshot.BundlePaths.Count);
            foreach (var pair in snapshot.BundlePaths)
            {
                fields.Write(pair.Key); fields.Write(pair.Value.Count);
                foreach (var entry in pair.Value) { fields.Write(entry.Type); fields.Write(entry.Name); fields.Write(entry.Hash); }
            }
        }
        var payload = data.ToArray();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        using var hash = SHA256.Create();
        writer.Write(MaterialCatalogMagic); writer.Write(MaterialCatalogVersion); writer.Write(sourceLength); writer.Write(sourceTicks); writer.Write(sourceDigest);
        writer.Write(hash.ComputeHash(payload)); writer.Write(payload.Length); writer.Write(payload); writer.Flush();
        return output.ToArray();
    }

    public static void EnsureMaterialCatalogCacheForBuild()
    {
        var path = AssetCatalogPath; var digest = CatalogDigest(path); var info = new FileInfo(path);
        var cache = CatalogCachePath(path);
        if (File.Exists(cache))
        {
            try { using var stream = File.OpenRead(cache); ReadCatalogCache(stream, info.Length, info.LastWriteTimeUtc.Ticks, digest); return; }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is ArgumentException) { Debug.LogWarning("[MaterialCatalogCache] Rebuilding: " + ex.Message); }
        }
        var snapshot = ReadTextureCatalogText(path);
        File.WriteAllBytes(cache, EncodeCatalogCache(snapshot, info.Length, info.LastWriteTimeUtc.Ticks, digest));
        UnityEditor.AssetDatabase.ImportAsset("Assets/StreamingAssets/PrismData/" + MaterialCatalogFile);
        Debug.Log($"[MaterialCatalogCache] Built textures={snapshot.TextureHashes.Count} materials={snapshot.MaterialHashes.Count} bundles={snapshot.BundlePaths.Count} bytes={new FileInfo(cache).Length}");
    }

    public static void ValidateMaterialCatalogCache()
    {
        EnsureMaterialCatalogCacheForBuild();
        var path = AssetCatalogPath; var info = new FileInfo(path); var digest = CatalogDigest(path);
        var source = ReadTextureCatalogText(path); var bytes = File.ReadAllBytes(CatalogCachePath(path));
        using var stream = new MemoryStream(bytes, writable: false);
        var cache = ReadCatalogCache(stream, info.Length, info.LastWriteTimeUtc.Ticks, digest);
        foreach (var pair in new[] { (source.TextureHashes, cache.TextureHashes), (source.MaterialHashes, cache.MaterialHashes) })
            if (pair.Item1.Count != pair.Item2.Count || pair.Item1.Any(kv => !pair.Item2.TryGetValue(kv.Key, out var value) || value != kv.Value))
                throw new Exception("Material catalog cache changed an exact material/texture identity");
        if (source.BundlePaths.Count != cache.BundlePaths.Count || source.BundlePaths.Any(kv =>
            !cache.BundlePaths.TryGetValue(kv.Key, out var entries) || !kv.Value.Select(e => (e.Type, e.Name, e.Hash)).SequenceEqual(entries.Select(e => (e.Type, e.Name, e.Hash)))))
            throw new Exception("Material catalog cache changed bundle entry order/identity");
        void ExpectRejected(byte[] contents, byte[] sourceHash)
        {
            try { using var invalid = new MemoryStream(contents, writable: false); ReadCatalogCache(invalid, info.Length, info.LastWriteTimeUtc.Ticks, sourceHash); }
            catch (InvalidDataException) { return; }
            throw new Exception("Stale or corrupt material catalog accepted");
        }
        var wrongHash = (byte[])digest.Clone(); wrongHash[0] ^= 1; ExpectRejected(bytes, wrongHash);
        var damaged = (byte[])bytes.Clone(); damaged[damaged.Length - 1] ^= 1; ExpectRejected(damaged, digest);
        var timestampRejected = false;
        try { using var edited = new MemoryStream(bytes, writable: false); ReadCatalogCache(edited, info.Length, info.LastWriteTimeUtc.Ticks + 1); }
        catch (InvalidDataException) { timestampRejected = true; }
        if (!timestampRejected) throw new Exception("Same-length edited catalog accepted at runtime");
        CompleteCatalogHashes(cache);
        var host = new GameObject("__MaterialCatalogPublish");
        try
        {
            var loader = host.AddComponent<CharacterLoader>();
            var first = source.TextureHashes.First();
            loader._catalogAssetHashCache[first.Key] = null; // Earlier negative must be filled.
            loader._catalogAssetHashCache["Material\t__override"] = "preserved";
            loader.PublishTextureCatalogSnapshot(cache);
            if (!ReferenceEquals(loader._catalogAssetHashCache, cache.CombinedHashes) ||
                !ReferenceEquals(loader._catalogAssetsByHashCache, cache.BundlePaths) ||
                loader._catalogAssetHashCache[first.Key] != first.Value || loader._catalogAssetHashCache["Material\t__override"] != "preserved")
                throw new Exception("Snapshot ownership/earlier lookups were not preserved");
        }
        finally { DestroyImmediate(host); }
        Debug.Log($"[MaterialCatalogCache] PASS exactSource=True textures={source.TextureHashes.Count} materials={source.MaterialHashes.Count} bundles={source.BundlePaths.Count} corruptRejected=True sameLengthStaleRejected=True runtimeTimestampGuard=True ownershipTransfer=True negativeFilled=True overridePreserved=True");
    }

    public static void VerifyAndStampPackagedMaterialCatalog(string outputDirectory)
    {
        var packaged = Path.Combine(outputDirectory, "PrismViewer_Data", "StreamingAssets", "PrismData", "asset_catalog.txt");
        var source = new FileInfo(AssetCatalogPath);
        var digest = CatalogDigest(source.FullName);
        if (!CatalogDigest(packaged).SequenceEqual(digest)) throw new Exception("Packaged catalog does not match the validated source");
        // Only the copied Player metadata is changed; never touch game files.
        File.SetLastWriteTimeUtc(packaged, source.LastWriteTimeUtc);
        using var stream = File.OpenRead(CatalogCachePath(packaged));
        ReadCatalogCache(stream, source.Length, new FileInfo(packaged).LastWriteTimeUtc.Ticks, digest);
        Debug.Log("[MaterialCatalogCache] Packaged PASS fullSourceSHA256=True runtimeStamp=True payloadChecksum=True");
    }
#endif
}
