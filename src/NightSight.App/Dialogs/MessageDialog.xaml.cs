using NightSight.Core;
using System.Windows;
using System.Windows.Media;

namespace NightSight.App.Dialogs;

public enum MessageKind
{
    Info,
    Success,
    Warning,
    Error,
}

public partial class MessageDialog : Window
{
    public MessageDialog(string title, string text, MessageKind kind, string primary = "OK", string? secondary = null)
    {
        InitializeComponent();
        TitleText.Text = title;
        BodyText.Text = text;
        PrimaryButton.Content = primary.ToUpperInvariant();
        if (secondary is not null)
        {
            SecondaryButton.Content = secondary.ToUpperInvariant();
            SecondaryButton.Visibility = Visibility.Visible;
            SecondaryButton.IsCancel = true;
        }
        else
        {
            PrimaryButton.IsCancel = true;
        }

        var (eyebrow, brush) = kind switch
        {
            MessageKind.Error => (L.T("// FEL", "// ERROR"), "MagentaBrush"),
            MessageKind.Warning => (L.T("// OBS", "// NOTE"), "AmberBrush"),
            MessageKind.Success => (L.T("// KLART", "// DONE"), "GreenBrush"),
            _ => ("// INFORMATION", "CyanBrush"),
        };
        Eyebrow.Text = eyebrow;
        var b = (Brush)FindResource(brush);
        Eyebrow.Foreground = b;
        if (kind != MessageKind.Info) AccentBar.Fill = b;
        if (kind == MessageKind.Error)
        {
            PrimaryButton.Foreground = b;
            PrimaryButton.BorderBrush = b;
        }
    }

    private void Primary_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Secondary_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
