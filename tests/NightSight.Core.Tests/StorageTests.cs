using System.Text.Json.Nodes;
using NightSight.Core.Storage;
using Xunit;

namespace NightSight.Core.Tests;

public class StorageTests
{
    [Fact]
    public void Old_settings_are_migrated()
    {
        var old = JsonNode.Parse("""{"cpu_threshold": 40}""")!.AsObject();
        var (data, changed) = DataStore<AppSettings>.Migrate(old, Stores.SettingsVersion, Stores.SettingsMigrations);
        Assert.True(changed);
        Assert.Equal(1, (int)data["schema_version"]!);
        Assert.Equal(40, (double)data["monitor"]!["cpu_threshold_percent"]!);
    }

    [Fact]
    public void Newer_data_is_left_untouched()
    {
        var future = JsonNode.Parse("""{"schema_version": 99, "x": 1}""")!.AsObject();
        var (_, changed) = DataStore<AppSettings>.Migrate(future, Stores.SettingsVersion, Stores.SettingsMigrations);
        Assert.False(changed);
    }

    [Fact]
    public void Missing_migration_step_throws()
    {
        var old = JsonNode.Parse("{}")!.AsObject();
        Assert.Throws<InvalidOperationException>(() => DataStore<AppSettings>.Migrate(old, 2, Stores.SettingsMigrations));
    }

    [Fact]
    public void Corrupt_file_loads_defaults_and_round_trips()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nightsight-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{ not json");
            var store = new DataStore<AppSettings>(path, Stores.SettingsVersion, Stores.SettingsMigrations);
            var s = store.Load();
            Assert.True(s.Monitor.Enabled);
            s.Language = "en";
            s.Monitor.CpuThresholdPercent = 33;
            store.Save(s);
            var again = new DataStore<AppSettings>(path, Stores.SettingsVersion, Stores.SettingsMigrations).Load();
            Assert.Equal("en", again.Language);
            Assert.Equal(33, again.Monitor.CpuThresholdPercent);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
