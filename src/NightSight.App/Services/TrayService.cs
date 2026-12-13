using NightSight.Core;
using NightSight.Core.Storage;
using NightSight.Core.Monitoring;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Serilog;

namespace NightSight.App.Services;

/// <summary>Ikonen i meddelandefältet med meny och aviseringar.</summary>
public sealed class TrayService : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly MenuItem _monitorItem;
    private Action? _onNotificationClick;
    private readonly Func<MonitorSettings> _settings;

    public event Action? OpenRequested;
    public event Action? AnalyzeRequested;
    public event Action<bool>? MonitoringToggled;
    public event Action? CheckUpdatesRequested;
    public event Action? ExitRequested;

    public TrayService(Func<MonitorSettings> settings)
    {
        _settings = settings;
        var menu = new ContextMenu();
        menu.Items.Add(Item(L.T("Öppna NightSight", "Open NightSight"), () => OpenRequested?.Invoke()));
        menu.Items.Add(Item(L.T("Analysera datorn", "Analyze the PC"), () => AnalyzeRequested?.Invoke()));
        menu.Items.Add(new Separator());
        _monitorItem = new MenuItem { Header = L.T("Övervakning", "Monitoring"), IsCheckable = true };
        _monitorItem.Click += (_, _) => MonitoringToggled?.Invoke(_monitorItem.IsChecked);
        menu.Items.Add(_monitorItem);
        menu.Items.Add(Item(L.T("Sök efter uppdateringar", "Check for updates"), () => CheckUpdatesRequested?.Invoke()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(L.T("Avsluta", "Exit"), () => ExitRequested?.Invoke()));

        _icon = new TaskbarIcon
        {
            ToolTipText = "NightSight",
            IconSource = new BitmapImage(new Uri("pack://application:,,,/Assets/nightsight.ico")),
            ContextMenu = menu,
            NoLeftClickDelay = true,
        };
        _icon.TrayMouseDoubleClick += (_, _) => OpenRequested?.Invoke();
        _icon.TrayLeftMouseUp += (_, _) => OpenRequested?.Invoke();
        _icon.TrayBalloonTipClicked += (_, _) =>
        {
            var a = _onNotificationClick;
            _onNotificationClick = null;
            (a ?? (() => OpenRequested?.Invoke()))();
        };
        _icon.ForceCreate(false);
    }

    private static MenuItem Item(string header, Action onClick)
    {
        var m = new MenuItem { Header = header };
        m.Click += (_, _) => onClick();
        return m;
    }

    public void SetMonitoring(bool on)
    {
        _monitorItem.IsChecked = on;
        _icon.ToolTipText = on ? L.T("NightSight – övervakning på", "NightSight – monitoring on") : "NightSight";
    }

    /// <summary>En notis har sparats i historiken.</summary>
    public static event Action? Logged;

    /// <summary>
    /// Visar en avisering och sparar den i historiken. <paramref name="target"/> säger var mer information finns
    /// (en sida, "update", "findings" eller "url:" följt av en godkänd genväg). <paramref name="onClick"/> körs om
    /// användaren klickar på aviseringen. Har användaren stängt av <paramref name="type"/> sparas den bara; null visas alltid
    /// (svar på något användaren själv gjorde).
    /// </summary>
    public void Notify(string title, string message, string target, string? type, bool warning = false, Action? onClick = null, IEnumerable<string>? steps = null)
    {
        try
        {
            Stores.Notifications.Update(n =>
            {
                n.Items.Insert(0, new NotificationEntry { Time = DateTimeOffset.Now, Title = title, Message = message, Target = target, Steps = steps?.ToList() ?? new() });
                if (n.Items.Count > NotificationLog.Max) n.Items.RemoveRange(NotificationLog.Max, n.Items.Count - NotificationLog.Max);
            });
            Logged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Notisen kunde inte sparas");
        }
        if (type is not null && !_settings().Shows(type)) return;
        try
        {
            _onNotificationClick = onClick;
            _icon.ShowNotification(title, message, warning ? NotificationIcon.Warning : NotificationIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Avisering kunde inte visas");
        }
    }

    public void Dispose() => _icon.Dispose();
}
