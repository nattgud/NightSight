using System.Text.Json;
using Serilog;
using NightSight.Core.Storage;

namespace NightSight.Core.Fixes;

public sealed class CleanManifest
{
    public string Root { get; set; } = "";
    public List<string> Files { get; set; } = new();
    public long Bytes { get; set; }
    public long SizeBefore { get; set; }
    public long SizeAfter { get; set; }
    public DateTimeOffset Time { get; set; } = DateTimeOffset.Now;
}

/// <summary>
/// Flyttar gamla, olåsta temp-filer till en karantänmapp så att rensningen kan ångras.
/// Följer aldrig symboliska länkar eller kopplingspunkter.
/// </summary>
public static class TempCleaner
{
    public const string ManifestName = "manifest.json";
    public static readonly TimeSpan MinAge = TimeSpan.FromDays(7);
    public static readonly TimeSpan KeepQuarantine = TimeSpan.FromDays(7);

    /// <summary>Uppskattar hur mycket som skulle rensas (utan att flytta något).</summary>
    public static (long Bytes, int Files, bool Partial) Estimate(string root, DateTime nowUtc, CancellationToken ct = default)
    {
        long bytes = 0;
        var files = 0;
        var partial = false;
        foreach (var f in EnumerateCandidates(root, nowUtc, () => partial = true, ct))
        {
            try
            {
                bytes += f.Length;
                files++;
            }
            catch
            {
                partial = true;
            }
        }
        return (bytes, files, partial);
    }

    public static CleanManifest MoveToQuarantine(string root, string quarantineDir, DateTime nowUtc, CancellationToken ct = default)
    {
        root = Path.GetFullPath(root).TrimEnd('\\');
        var manifest = new CleanManifest { Root = root, SizeBefore = DirSize(root) };
        Directory.CreateDirectory(quarantineDir);
        var filesDir = Path.Combine(quarantineDir, "files");

        foreach (var f in EnumerateCandidates(root, nowUtc, () => { }, ct).ToList())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var rel = Path.GetRelativePath(root, f.FullName);
                if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) continue;
                var size = f.Length;

                // Låst fil? Försök öppna exklusivt; misslyckas det används filen.
                using (new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.None)) { }

                var dest = Path.Combine(filesDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(f.FullName, dest, false);
                manifest.Files.Add(rel);
                manifest.Bytes += size;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Låst eller skyddad – lämnas orörd.
            }
        }

        manifest.SizeAfter = DirSize(root);
        File.WriteAllText(Path.Combine(quarantineDir, ManifestName), JsonSerializer.Serialize(manifest, Json.Options));
        Log.Information("Temp-rensning: {Count} filer ({Bytes} byte) flyttade från {Root} till karantän", manifest.Files.Count, manifest.Bytes, root);
        return manifest;
    }

    /// <summary>Flyttar tillbaka filerna. Skriver aldrig över filer som skapats sedan dess och skriver aldrig utanför roten.</summary>
    public static (int Restored, int Skipped) Restore(string quarantineDir, string expectedRoot)
    {
        var manifestPath = Path.Combine(quarantineDir, ManifestName);
        if (!File.Exists(manifestPath)) throw new FileNotFoundException(L.T("Karantänen finns inte längre.", "The quarantine no longer exists."));
        var manifest = JsonSerializer.Deserialize<CleanManifest>(File.ReadAllText(manifestPath), Json.Options) ?? new CleanManifest();
        var root = Path.GetFullPath(expectedRoot).TrimEnd('\\');
        var filesDir = Path.GetFullPath(Path.Combine(quarantineDir, "files"));
        int restored = 0, skipped = 0;
        foreach (var rel in manifest.Files)
        {
            try
            {
                var src = Path.GetFullPath(Path.Combine(filesDir, rel));
                var dest = Path.GetFullPath(Path.Combine(root, rel));
                if (!dest.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) ||
                    !src.StartsWith(filesDir + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    skipped++;
                    continue;
                }
                if (!File.Exists(src) || File.Exists(dest) || HasReparsePoint(src) || HasReparseInPath(Path.GetDirectoryName(dest)!, root))
                {
                    skipped++;
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(src, dest, false);
                restored++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }
        return (restored, skipped);
    }

    /// <summary>Tar bort en karantän permanent.</summary>
    public static void Purge(string quarantineDir)
    {
        if (!Directory.Exists(quarantineDir)) return;
        if (HasReparsePoint(quarantineDir)) return;
        Directory.Delete(quarantineDir, true);
    }

    private static bool HasReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static bool HasReparseInPath(string dir, string root)
    {
        var current = dir;
        while (current.Length > root.Length)
        {
            if (Directory.Exists(current) && HasReparsePoint(current)) return true;
            current = Path.GetDirectoryName(current) ?? root;
        }
        return false;
    }

    private static IEnumerable<FileInfo> EnumerateCandidates(string root, DateTime nowUtc, Action onPartial, CancellationToken ct)
    {
        if (!Directory.Exists(root)) yield break;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            FileInfo[] files;
            DirectoryInfo[] subs;
            try
            {
                files = dir.GetFiles();
                subs = dir.GetDirectories();
            }
            catch
            {
                onPartial();
                continue;
            }
            foreach (var s in subs)
            {
                if ((s.Attributes & FileAttributes.ReparsePoint) == 0 && !IsProtectedDir(s.Name)) stack.Push(s);
            }
            foreach (var f in files)
            {
                FileInfo? candidate = null;
                try
                {
                    if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var newest = f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc;
                    if (nowUtc - newest >= MinAge) candidate = f;
                }
                catch
                {
                    onPartial();
                }
                if (candidate is not null) yield return candidate;
            }
        }
    }

    /// <summary>Shader-cache och grafikdrivrutinernas mappar rörs aldrig.</summary>
    public static bool IsProtectedDir(string name)
    {
        var n = name.ToUpperInvariant();
        return n.Contains("CACHE") || n.Contains("SHADER") || n is "NVIDIA CORPORATION" or "NVIDIA" or "AMD" or "INTEL" or "D3DSCACHE";
    }

    public static long DirSize(string root)
    {
        long total = 0;
        if (!Directory.Exists(root)) return 0;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            try
            {
                foreach (var f in d.GetFiles()) total += f.Length;
                foreach (var s in d.GetDirectories())
                {
                    if ((s.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(s);
                }
            }
            catch
            {
                // ej läsbar
            }
        }
        return total;
    }
}
