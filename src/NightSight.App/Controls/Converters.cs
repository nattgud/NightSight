using NightSight.Core;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using NightSight.Core.Models;

namespace NightSight.App.Controls;

public static class StatusStyle
{
    public static Brush Brush(CheckStatus s) => (Brush)Application.Current.Resources[s switch
    {
        CheckStatus.Problem => "MagentaBrush",
        CheckStatus.ImprovementPossible => "AmberBrush",
        CheckStatus.Ok => "GreenBrush",
        _ => "SlateBrush",
    }];

    public static string Text(CheckStatus s) => s switch
    {
        CheckStatus.Problem => "PROBLEM",
        CheckStatus.ImprovementPossible => L.T("FÖRBÄTTRING MÖJLIG", "IMPROVEMENT POSSIBLE"),
        CheckStatus.Ok => "OK",
        _ => L.T("KUNDE INTE AVGÖRAS", "UNDETERMINED"),
    };

    public static string Severity(Severity s) => s switch
    {
        Core.Models.Severity.High => L.T("HÖG", "HIGH"),
        Core.Models.Severity.Medium => L.T("MEDEL", "MEDIUM"),
        Core.Models.Severity.Low => L.T("LÅG", "LOW"),
        _ => "INFO",
    };

    public static Brush ChangeBrush(ChangeState s) => (Brush)Application.Current.Resources[s switch
    {
        ChangeState.Applied => "CyanBrush",
        ChangeState.Failed => "MagentaBrush",
        ChangeState.PendingConfirmation => "AmberBrush",
        _ => "MutedBrush",
    }];

    public static string ChangeText(ChangeState s) => s switch
    {
        ChangeState.Applied => L.T("AKTIV", "ACTIVE"),
        ChangeState.Undone => L.T("ÅNGRAD", "UNDONE"),
        ChangeState.Failed => L.T("MISSLYCKADES", "FAILED"),
        ChangeState.PendingConfirmation => L.T("VÄNTAR", "PENDING"),
        ChangeState.Expired => L.T("SLUTFÖRD", "COMPLETED"),
        _ => s.ToString().ToUpperInvariant(),
    };
}

public sealed class StatusBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            CheckStatus s => StatusStyle.Brush(s),
            ChangeState c => StatusStyle.ChangeBrush(c),
            _ => Brushes.Gray,
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class StatusTextConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            CheckStatus s => StatusStyle.Text(s),
            Severity v => StatusStyle.Severity(v),
            ChangeState c => StatusStyle.ChangeText(c),
            _ => "",
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Synlig om värdet är sant / inte null / inte tom text / större än noll. Parametern "invert" vänder på det.</summary>
public sealed class VisibleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value switch
        {
            null => false,
            bool b => b,
            string s => !string.IsNullOrWhiteSpace(s),
            int i => i > 0,
            System.Collections.ICollection c => c.Count > 0,
            _ => true,
        };
        if (parameter as string == "invert") visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Brush med låg genomskinlighet av statusfärgen (bakgrund för piller).</summary>
public sealed class StatusSoftBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var b = value switch
        {
            CheckStatus s => StatusStyle.Brush(s),
            ChangeState c => StatusStyle.ChangeBrush(c),
            _ => Brushes.Gray,
        } as SolidColorBrush;
        var c2 = b?.Color ?? Colors.Gray;
        var r = new SolidColorBrush(Color.FromArgb(0x1F, c2.R, c2.G, c2.B));
        r.Freeze();
        return r;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Sant när värdet är lika med parametern (för menyn).</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}
