using System.IO;
using System.Threading;
using Serilog;
using NightSight.App.Services;
using NightSight.Core.Storage;
using NightSight.Updater;
using Velopack;

namespace NightSight.App;

public static class Program
{
    private const string MutexName = @"Local\NightSight.SingleInstance";
    public const string ShowEventName = @"Local\NightSight.Show";
    public const string RestartArg = "--restart";

    [STAThread]
    public static int Main(string[] args)
    {
        // Vakten som återställer föregående version om en ny version inte startar.
        if (args.Contains(RollbackGuard.WatchdogArg))
        {
            AppLog.Configure("watchdog");
            try
            {
                return RollbackGuard.RunWatchdog(args);
            }
            finally
            {
                Log.CloseAndFlush();
            }
        }

        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ =>
            {
                // Avinstallation: ta bort autostart och programmets lokala data (inte inställningarna i %APPDATA%).
                try { Autostart.Remove(); } catch { }
                try
                {
                    // FPS-mätaren och sensorläsaren ligger i %ProgramFiles% och tas bort med en administratörsfråga.
                    if (File.Exists(NightSight.Core.Monitoring.FpsHelper.InstalledExe) || File.Exists(NightSight.Core.Monitoring.SensorsHelper.InstalledExe))
                    {
                        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                            Path.Combine(AppContext.BaseDirectory, "NightSight.Elevated.exe"), $"remove-helpers {Guid.NewGuid():D}")
                        {
                            UseShellExecute = true,
                            Verb = "runas",
                            WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                        });
                        p?.WaitForExit(20_000);
                    }
                }
                catch { }
                try
                {
                    if (Directory.Exists(AppPaths.LocalDataDir)) Directory.Delete(AppPaths.LocalDataDir, true);
                }
                catch { }
            })
            .Run();

        using var mutex = new Mutex(true, MutexName, out var isFirst);
        if (!isFirst && args.Contains(RestartArg))
        {
            // Omstart efter språkbyte: vänta tills den gamla instansen har stängt.
            try
            {
                isFirst = mutex.WaitOne(TimeSpan.FromSeconds(15));
            }
            catch (AbandonedMutexException)
            {
                isFirst = true;
            }
        }
        if (!isFirst)
        {
            // NightSight körs redan – be den visa sitt fönster.
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
            }
            catch { }
            return 0;
        }

        AppLog.Configure("app");
        try
        {
            Stores.Initialize();
            NightSight.Core.L.Set(Stores.Settings.Load().Language);
            var app = new App(args);
            app.InitializeComponent();
            return app.Run();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "NightSight kunde inte starta");
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }
}
