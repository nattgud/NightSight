using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Serilog;
using Serilog.Events;

namespace NightSight.Core.Storage;

public static class AppPaths
{
    /// <summary>%APPDATA%\NightSight – inställningar, historik och loggar. Bevaras vid uppdatering.</summary>
    public static string DataDir { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NightSight");

    /// <summary>%LOCALAPPDATA%\NightSightData – karantän och återställningskopia (stora filer, ej roaming).</summary>
    public static string LocalDataDir { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NightSightData");

    public static string LogsDir => Path.Combine(DataDir, "logs");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string HistoryFile => Path.Combine(DataDir, "history.json");
    public static string NotificationsFile => Path.Combine(DataDir, "notifications.json");
    public static string StateFile => Path.Combine(DataDir, "state.json");
    public static string AnalysisFile => Path.Combine(DataDir, "analysis.json");
    public static string UserQuarantineDir => Path.Combine(LocalDataDir, "quarantine");
    public static string RollbackDir => Path.Combine(LocalDataDir, "rollback");

    /// <summary>Karantän för C:\Windows\Temp, skapas av hjälpprocessen med skyddad behörighet.</summary>
    public static string MachineQuarantineDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NightSight", "quarantine");
}

public static class AppLog
{
    /// <summary>Roterande loggar: en fil per dag, max 5 MB per fil, 14 filer sparas.</summary>
    public static void Configure(string processName)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Debug()
                .WriteTo.File(Path.Combine(AppPaths.LogsDir, processName + "-.log"),
                    rollingInterval: RollingInterval.Day,
                    fileSizeLimitBytes: 5 * 1024 * 1024,
                    rollOnFileSizeLimit: true,
                    retainedFileCountLimit: 14,
                    restrictedToMinimumLevel: LogEventLevel.Information,
                    shared: true)
                .CreateLogger();
        }
        catch
        {
            // Loggning får aldrig stoppa programmet.
        }
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
}

/// <summary>
/// Versionerade JSON-datafiler. Varje fil har fältet schema_version.
/// Migreringar körs i ordning vid inläsning och filen skrivs tillbaka i den nya versionen.
/// </summary>
public sealed class DataStore<T> where T : class, new()
{
    private readonly string _path;
    private readonly int _currentVersion;
    private readonly IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> _migrations;
    private readonly object _gate = new();
    private T? _cache;
    private DateTime _cacheStamp;

    /// <param name="migrations">Nyckel = versionen som migreras FRÅN. Funktionen returnerar data i version nyckel+1.</param>
    public DataStore(string path, int currentVersion, IReadOnlyDictionary<int, Func<JsonObject, JsonObject>>? migrations = null)
    {
        _path = path;
        _currentVersion = currentVersion;
        _migrations = migrations ?? new Dictionary<int, Func<JsonObject, JsonObject>>();
    }

    public string FilePath => _path;

    public T Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return _cache ??= new T();
                var stamp = File.GetLastWriteTimeUtc(_path);
                // Samma objekt delas inom processen så länge filen inte ändrats utifrån.
                if (_cache is not null && stamp == _cacheStamp) return _cache;
                var text = File.ReadAllText(_path);
                var node = JsonNode.Parse(text) as JsonObject;
                if (node is null) return new T();
                var (migrated, changed) = Migrate(node, _currentVersion, _migrations);
                var result = migrated.Deserialize<T>(Json.Options) ?? new T();
                if (changed)
                {
                    Backup("pre-migration");
                    SaveUnlocked(result);
                }
                else
                {
                    _cache = result;
                    _cacheStamp = stamp;
                }
                return result;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Kunde inte läsa {Path}; en kopia sparas och standardvärden används", _path);
                Backup("corrupt");
                try { _cacheStamp = File.GetLastWriteTimeUtc(_path); } catch { /* ignoreras */ }
                return _cache = new T();
            }
        }
    }

    /// <summary>Läser, ändrar och sparar under samma lås (flera delar av appen delar filen).</summary>
    public T Update(Action<T> change)
    {
        lock (_gate)
        {
            var data = Load();
            change(data);
            SaveUnlocked(data);
            return data;
        }
    }

    public void Save(T data)
    {
        lock (_gate)
        {
            SaveUnlocked(data);
        }
    }

    private void SaveUnlocked(T data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var node = JsonSerializer.SerializeToNode(data, Json.Options) as JsonObject ?? new JsonObject();
        node["schema_version"] = _currentVersion;
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, node.ToJsonString(Json.Options));
        File.Move(tmp, _path, true);
        _cache = data;
        _cacheStamp = File.GetLastWriteTimeUtc(_path);
    }

    private void Backup(string suffix)
    {
        try
        {
            if (File.Exists(_path)) File.Copy(_path, $"{_path}.{suffix}-{DateTime.Now:yyyyMMddHHmmss}.bak", true);
        }
        catch
        {
            // ignoreras
        }
    }

    /// <summary>Kör migreringar från filens schema_version upp till currentVersion.</summary>
    public static (JsonObject Data, bool Changed) Migrate(JsonObject node, int currentVersion, IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> migrations)
    {
        var version = node["schema_version"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
        if (version > currentVersion)
        {
            // Data från en nyare version (t.ex. efter återställning): läs det som går, ändra inget.
            return (node, false);
        }
        var changed = false;
        while (version < currentVersion)
        {
            if (!migrations.TryGetValue(version, out var migrate))
            {
                throw new InvalidOperationException($"Migration from schema_version {version} is missing.");
            }
            node = migrate(node);
            version++;
            node["schema_version"] = version;
            changed = true;
        }
        return (node, changed);
    }
}
