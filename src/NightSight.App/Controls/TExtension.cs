using System.Windows.Markup;
using NightSight.Core;

namespace NightSight.App.Controls;

/// <summary>
/// Text på valt språk i XAML: <c>{l:T Sv='Svenska', En='English'}</c>.
/// Språket byts vid omstart, så värdet räknas ut en gång när vyn laddas.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public string Sv { get; set; } = "";
    public string En { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Sv, En);
}
