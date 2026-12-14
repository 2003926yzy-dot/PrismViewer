#if UNITY_EDITOR
using System;
using System.IO;
using System.Text;
using UnityEngine;

public static class PrismGameResourceDiagnostics
{
    public static void ValidateAndBuildWindows()
    {
        ValidatePaths();
        ValidateRealBundles();
        ValidateCatalogMapping();
        PrismViewerPlayerBuilder.BuildWindowsPlayerBatch();
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[GameResourceTest] " + message);
    }

    public static void ValidatePaths()
    {
        var fixture = Path.Combine(Path.GetTempPath(), "PrismResourceTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(fixture, "RA"));
        try
        {
            var plain = new byte[96];
            var prefix = Encoding.ASCII.GetBytes("UnityFS\0\0\0\0\b5.x.x\0" + "6000.1.16f1\0");
            Buffer.BlockCopy(prefix, 0, plain, 0, prefix.Length);
            plain[prefix.Length + 7] = (byte)plain.Length;
            File.WriteAllBytes(Path.Combine(fixture, "PLAIN"), plain);
            var wrapped = new byte[plain.Length + 4];
            wrapped[0] = 0xba;
            wrapped[1] = 1;
            Buffer.BlockCopy(plain, 0, wrapped, 4, plain.Length);
            File.WriteAllBytes(Path.Combine(fixture, "RA", "RAW"), wrapped);
            File.WriteAllBytes(Path.Combine(fixture, "INVALID"), Encoding.ASCII.GetBytes("not a bundle header"));
            File.WriteAllBytes(Path.Combine(fixture, "SHORT"), new byte[] { 0xba, 1 });
            var incomplete = (byte[])plain.Clone(); incomplete[prefix.Length + 6] = 1;
            File.WriteAllBytes(Path.Combine(fixture, "TRUNCATED"), incomplete);
            Require(PrismGameResourcePaths.TryFind(fixture, "PLAIN", out var flat, out _) && flat.Offset == 0,
                "Flat ordinary bundle not resolved.");
            Require(PrismGameResourcePaths.TryFind(fixture, "RAW", out var raw, out _) && raw.Offset == 4,
                "Sharded game bundle not resolved at offset 4.");
            Require(!PrismGameResourcePaths.TryFind(fixture, "MISSING", out _, out _), "Missing file accepted.");
            Require(!PrismGameResourcePaths.TryFind(fixture, "INVALID", out _, out var error) && error != null,
                "Unsupported header accepted or not explained.");
            Require(!PrismGameResourcePaths.TryFind(fixture, "SHORT", out _, out _), "Truncated header accepted.");
            Require(!PrismGameResourcePaths.TryFind(fixture, "TRUNCATED", out _, out var sizeError) && sizeError.Contains("declared="), "Truncated compressed payload accepted.");
            Require(!PrismGameResourcePaths.TryFind(fixture, "../PLAIN", out _, out _), "Traversal accepted.");
            File.WriteAllBytes(Path.Combine(fixture, "MISSING"), plain);
            Require(PrismGameResourcePaths.TryFind(fixture, "MISSING", out _, out _), "New download still treated as missing.");
            Debug.Log("[GameResourceTest] PASS flat/sharded, offsets 0/4, missing, unsupported/truncated, traversal, new download");
        }
        finally
        {
            // Only this GUID-named test fixture, created above, is removed.
            foreach (var file in Directory.GetFiles(fixture, "*", SearchOption.AllDirectories)) File.Delete(file);
            Directory.Delete(Path.Combine(fixture, "RA"));
            Directory.Delete(fixture);
        }
    }

    static void ValidateRealBundles()
    {
        var roots = new[]
        {
            PrismGameResourcePaths.DefaultDownloadRoot,
            PrismGameResourcePaths.InstallationBundleRoot(PrismGameResourcePaths.DefaultGameInstallRoot)
        };
        var hashes = new[] { "6PZTYZ7BUVL6WGGBBAKF3KI2FM", "2JEBVGPTOAE32UNWUI2DV53TWU" };
        for (var i = 0; i < hashes.Length; i++)
        {
            Require(PrismGameResourcePaths.TryFind(roots[i], hashes[i], out var source, out var error),
                "Cannot resolve actual C-drive game resource: " + (error ?? hashes[i]));
            Require(source.Offset == 4 && source.Path.StartsWith("C:\\", StringComparison.OrdinalIgnoreCase),
                "Test did not use a C-drive original wrapped resource.");
            var bundle = AssetBundle.LoadFromFile(source.Path, 0, source.Offset);
            Require(bundle != null, "Unity cannot load the original file at its detected offset: " + source.Path);
            try
            {
                var assets = bundle.GetAllAssetNames();
                Require(assets.Length > 0, "Actual bundle is empty.");
                if (i == 0)
                    Require(bundle.LoadAllAssets<Texture2D>().Length > 0, "Texture could not be read from original bundle.");
                Debug.Log($"[GameResourceTest] PASS actual C-drive file={source.Path}; offset={source.Offset}; assets={assets.Length}");
            }
            finally { bundle.Unload(true); }
        }
    }

    static void ValidateCatalogMapping()
    {
        var testObject = new GameObject("__GameResourceCatalogTest");
        try
        {
            var manager = testObject.AddComponent<BundleManager>();
            Require(manager.TryResolveBundle("2NGWMSCFE5BOJWCPO4DPRFNALM", out var source),
                "Old catalog head17 identity does not resolve to the C-drive game cache.");
            Require(manager.AliasedBundleCount == 1 && Path.GetFileName(source.Path) == "KGWYDJPDSNVOWGGXYXAV2QKMJA",
                "Unexpected head17 catalog compatibility result.");
            var bundle = AssetBundle.LoadFromFile(source.Path, 0, source.Offset);
            Require(bundle != null, "Mapped head17 bundle failed to load.");
            try
            {
                Require(Array.Exists(bundle.GetAllAssetNames(), name => name == "m_head_17.prefab"),
                    "Mapped bundle does not contain the exact expected prefab address.");
                Debug.Log("[GameResourceTest] PASS old catalog -> exact CAB identity -> current C-drive head17 prefab");
            }
            finally { bundle.Unload(true); }
        }
        finally { UnityEngine.Object.DestroyImmediate(testObject); }
    }
}
#endif
