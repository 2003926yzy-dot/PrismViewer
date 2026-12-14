using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Debug = UnityEngine.Debug;

internal static class PrismViewerBuildRetention
{
    const int VersionsToKeep = 3;
    const string DataFolder = "PrismViewer_Data";
    static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<string> BuildPayload = new(PathComparer)
    {
        DataFolder, PrismViewerPlayerBuilder.BuildNotesName, "D3D12", "MonoBleedingEdge",
        "PrismViewer_BurstDebugInformation_DoNotShip", "UnityPlayer.dll", "UnityCrashHandler64.exe"
    };
    static readonly HashSet<string> ProjectExtensions = new(PathComparer)
    {
        ".blend", ".blend1", ".blend2", ".fbx", ".pmx", ".obj", ".gltf", ".glb", ".prismmv", ".lnk"
    };

    internal static void Prune(string completedOutput, IEnumerable<string> managedRoots)
    {
        try
        {
            var output = GetFolder(completedOutput);
            var roots = managedRoots.Select(GetFolder)
                .Where(root => root.Exists && !HasLinkedParent(root))
                .Select(root => root.FullName).Distinct(PathComparer).ToArray();
            // Explicit destinations outside the build folders can contain other projects.
            if (output.Parent == null || !roots.Contains(output.Parent.FullName, PathComparer) || !IsCompletedBuild(output))
                return;

            var older = roots.SelectMany(root => new DirectoryInfo(root).EnumerateDirectories())
                .Where(dir => !PathComparer.Equals(dir.FullName, output.FullName) && IsCompletedBuild(dir))
                .OrderByDescending(dir => File.GetLastWriteTimeUtc(Path.Combine(dir.FullName, PrismViewerPlayerBuilder.BuildNotesName)))
                .ThenBy(dir => dir.FullName, PathComparer)
                .Skip(VersionsToKeep - 1).ToArray();
            if (older.Length == 0) return;

            var openPlayers = GetOpenPlayerPaths();
            foreach (var build in older)
            {
                try { RemoveBuild(build, openPlayers); }
                catch (IOException ex) { Debug.LogWarning($"[PrismBuild] Could not remove {build.FullName}: {ex.Message}"); }
                catch (UnauthorizedAccessException ex) { Debug.LogWarning($"[PrismBuild] Could not remove {build.FullName}: {ex.Message}"); }
            }
        }
        catch (IOException ex) { Debug.LogWarning("[PrismBuild] Could not check build retention: " + ex.Message); }
        catch (UnauthorizedAccessException ex) { Debug.LogWarning("[PrismBuild] Could not check build retention: " + ex.Message); }
        catch (System.ComponentModel.Win32Exception ex) { Debug.LogWarning("[PrismBuild] Could not check running players: " + ex.Message); }
    }

    static bool IsCompletedBuild(DirectoryInfo folder)
    {
        var data = new DirectoryInfo(Path.Combine(folder.FullName, DataFolder));
        if (IsLink(folder) || !data.Exists || IsLink(data) ||
            !IsRegularFile(Path.Combine(folder.FullName, PrismViewerPlayerBuilder.ExeName))) return false;
        var notes = Path.Combine(folder.FullName, PrismViewerPlayerBuilder.BuildNotesName);
        if (!IsRegularFile(notes)) return false;
        using var reader = File.OpenText(notes);
        return reader.ReadLine() == PrismViewerPlayerBuilder.BuildNotesTitle && reader.ReadLine() != null &&
            reader.ReadLine() == "result: Succeeded";
    }

    static HashSet<string> GetOpenPlayerPaths()
    {
        var paths = new HashSet<string>(PathComparer);
        foreach (var process in Process.GetProcessesByName("PrismViewer"))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is string path) paths.Add(Path.GetFullPath(path));
                }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }
        return paths;
    }

    static void RemoveBuild(DirectoryInfo build, HashSet<string> openPlayers)
    {
        var exe = Path.Combine(build.FullName, PrismViewerPlayerBuilder.ExeName);
        if (openPlayers.Contains(exe))
        {
            Debug.LogWarning($"[PrismBuild] Old player is still open and will be retried on the next build: {exe}");
            return;
        }

        var payload = build.EnumerateFileSystemInfos().Where(entry => BuildPayload.Contains(entry.Name))
            .Where(entry => PathComparer.Equals(Path.GetDirectoryName(entry.FullName), build.FullName) && !ContainsLocalFiles(entry))
            .ToArray();
        // Remove the executable first. A Windows image lock must leave the rest of the player intact.
        File.Delete(exe);
        foreach (var entry in payload)
        {
            if (entry is DirectoryInfo directory) directory.Delete(recursive: true);
            else entry.Delete();
        }
        if (!build.EnumerateFileSystemInfos().Any()) build.Delete();
        Debug.Log($"[PrismBuild] Removed old player: {build.FullName}");
    }

    static bool ContainsLocalFiles(FileSystemInfo entry) => IsLink(entry) ||
        (entry is DirectoryInfo directory
            ? directory.EnumerateFileSystemInfos().Any(ContainsLocalFiles)
            : ProjectExtensions.Contains(entry.Extension));

    static bool HasLinkedParent(DirectoryInfo directory)
    {
        for (var parent = directory; parent != null; parent = parent.Parent)
            if (IsLink(parent)) return true;
        return false;
    }

    static bool IsRegularFile(string path) => File.Exists(path) && !IsLink(new FileInfo(path));
    static bool IsLink(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;
    static DirectoryInfo GetFolder(string path) => new(Path.GetFullPath(path)
        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
}
