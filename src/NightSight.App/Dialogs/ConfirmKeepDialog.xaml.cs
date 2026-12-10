using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace NightSight.App.Dialogs;

/// <summary>"Behåll ändringen?" med nedräkning. Ingen bekräftelse = återställ.</summary>
public partial class ConfirmKeepDialog : Window
{
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly int _seconds;

    public bool Keep { get; private set; }

    public ConfirmKeepDialog(string text, int seconds)
    {
        InitializeComponent();
        BodyText.Text = text;
        _seconds = seconds;
        Countdown.Text = seconds.ToString();
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, Tick, Dispatcher);
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void Tick(object? sender, EventArgs e)
    {
        var left = _seconds - _clock.Elapsed.TotalSeconds;
        if (left <= 0)
        {
            Keep = false;
            Close();
            return;
        }
        Countdown.Text = Math.Ceiling(left).ToString("0");
        Bar.Value = left / _seconds;
    }

    private void Keep_Click(object sender, RoutedEventArgs e)
    {
        Keep = true;
        Close();
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        Keep = false;
        Close();
    }
}
