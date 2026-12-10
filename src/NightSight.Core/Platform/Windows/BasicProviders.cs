using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using Microsoft.Win32;
using Serilog;

namespace NightSight.Core.Platform.Windows;

public sealed class WmiQuery : IWmi
{
    public IReadOnlyList<WmiObject> Query(string wql, string scope = @"root\cimv2")
    {
        var result = new List<WmiObject>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            searcher.Options.Timeout = TimeSpan.FromSeconds(20);
            using var collection = searcher.Get();
            foreach (ManagementBaseObject mo in collection)
            {
                using (mo)
                {
                    var o = new WmiObject();
                    foreach (var p in mo.Properties)
                    {
                        o[p.Name] = p.Value;
                    }
                    result.Add(o);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "WMI-frågan misslyckades: {Scope} {Wql}", scope, wql);
        }
        return result;
    }
}

public sealed class RegistryAccess : IRegistry
{
    private static RegistryKey? Open(RegHive hive, string key)
    {
        var root = RegistryKey.OpenBaseKey(hive == RegHive.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);
        return root.OpenSubKey(key, false);
    }

    public object? GetValue(RegHive hive, string key, string name)
    {
        try
        {
            using var k = Open(hive, key);
            return k?.GetValue(name);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Kunde inte läsa registret {Key}\\{Name}", key, name);
            return null;
        }
    }

    public IReadOnlyList<string> GetSubKeyNames(RegHive hive, string key)
    {
        try
        {
            using var k = Open(hive, key);
            return k?.GetSubKeyNames() ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public IReadOnlyList<string> GetValueNames(RegHive hive, string key)
    {
        try
        {
            using var k = Open(hive, key);
            return k?.GetValueNames() ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public bool KeyExists(RegHive hive, string key)
    {
        try
        {
            using var k = Open(hive, key);
            return k is not null;
        }
        catch
        {
            return false;
        }
    }

    public void SetUserDword(string key, string name, int value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(key, true);
        k.SetValue(name, value, RegistryValueKind.DWord);
    }

    public void SetUserString(string key, string name, string value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(key, true);
        k.SetValue(name, value, RegistryValueKind.String);
    }

    public void DeleteUserValue(string key, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key, true);
        k?.DeleteValue(name, false);
    }
}

public sealed class WindowsEventLogReader : IEventLogReader
{
    public IReadOnlyList<EventEntry> Read(string logName, string xpath, int max = 500)
    {
        var list = new List<EventEntry>();
        try
        {
            var query = new EventLogQuery(logName, PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (var i = 0; i < max; i++)
            {
                using var rec = reader.ReadEvent();
                if (rec is null) break;
                string? msg = null;
                try { msg = rec.FormatDescription(); } catch { /* beskrivning saknas ibland */ }
                list.Add(new EventEntry(rec.ProviderName ?? "", rec.Id, rec.TimeCreated ?? DateTime.MinValue, msg));
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Kunde inte läsa händelseloggen {Log}", logName);
            throw;
        }
        return list;
    }
}

public sealed class ProcessApi : IProcessApi
{
    public IReadOnlyList<ProcInfo> GetProcesses()
    {
        var list = new List<ProcInfo>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { /* skyddade processer */ }
                list.Add(new ProcInfo(p.Id, p.ProcessName, path));
            }
        }
        return list;
    }
}

public sealed class DriveApi : IDriveApi
{
    public IReadOnlyList<DriveData> GetFixedDrives()
    {
        var sys = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        var list = new List<DriveData>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0) continue;
                list.Add(new DriveData(d.Name, d.TotalSize, d.AvailableFreeSpace, string.Equals(d.Name, sys, StringComparison.OrdinalIgnoreCase)));
            }
            catch
            {
                // enheten kan försvinna mitt i
            }
        }
        return list;
    }
}

public sealed class FileSystemApi : IFileSystem
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);

    public string? ReadAllText(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            return sr.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    public byte[]? ReadAllBytes(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    public IReadOnlyList<string> GetFiles(string dir, string pattern)
    {
        try
        {
            return Directory.GetFiles(dir, pattern);
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public (long Bytes, bool Partial) GetDirectorySize(string dir, CancellationToken ct = default)
    {
        long total = 0;
        var partial = false;
        if (!Directory.Exists(dir)) return (0, false);
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = stack.Pop();
            try
            {
                var di = new DirectoryInfo(current);
                foreach (var f in di.EnumerateFiles())
                {
                    try { total += f.Length; } catch { partial = true; }
                }
                foreach (var sub in di.EnumerateDirectories())
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    stack.Push(sub.FullName);
                }
            }
            catch
            {
                partial = true;
            }
        }
        return (total, partial);
    }
}
