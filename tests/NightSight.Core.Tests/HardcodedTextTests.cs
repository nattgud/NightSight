using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace NightSight.Core.Tests;

/// <summary>
/// Läser källkoden och stoppar text som användaren kan se men som inte går att översätta:
/// text i C# ska gå genom L.T("sv", "en") och text i XAML genom {c:T Sv='…', En='…'}. Loggen är bara på svenska.
/// </summary>
public class HardcodedTextTests
{
    private static readonly Regex Swedish = new(
        @"[åäöÅÄÖ]|\b(och|inte|eller|som|med|till|kan|din|ditt|dina|av|senast|senaste|frisk|okänd|klar|datorn|spelet|skärm|fel|ingen|inget|alla|mappen|appen|klart|på|fynd|batteri|filer|dagar|timmar|sidan|kunde)\b",
        RegexOptions.IgnoreCase);

    /// <summary>Anrop som tar emot svensk text: översättning, genvägar med båda språken, och loggen.</summary>
    private static readonly Regex AllowedCalls = new(@"^(L\.T|Log\.\w+|log\.\w+|Finding|Page)$");

    private static readonly Regex Letters = new(@"\p{L}{2,}");

    /// <summary>Namn, enheter och ord som är likadana på båda språken.</summary>
    private static readonly HashSet<string> SameInBoth = new(StringComparer.Ordinal)
    {
        "NightSight", "NIGHTSIGHT", "// INFORMATION", "// GAMING DIAGNOSTICS", "OK", "PROBLEM", "INFO", "FPS", "CPU", "GPU", "RAM", "VRAM",
        "min", "MB", "GB", "MB/h", "°C", "ms", "Mbit/s",
    };

    private static string SourceDir([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "src"));

    private static IEnumerable<string> Files(string pattern) =>
        Directory.EnumerateFiles(SourceDir(), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));

    internal static IReadOnlyList<string> CheckCode(string code)
    {
        var found = new List<string>();
        var root = CSharpSyntaxTree.ParseText(code).GetRoot();
        foreach (var node in root.DescendantNodes().Where(n => n.IsKind(SyntaxKind.StringLiteralExpression) || n is InterpolatedStringTextSyntax))
        {
            var text = node is LiteralExpressionSyntax l ? l.Token.ValueText : ((InterpolatedStringTextSyntax)node).TextToken.ValueText;
            // Små rubriker ("// KLART") är alltid synliga.
            var isEyebrow = text.StartsWith("// ", StringComparison.Ordinal) && !SameInBoth.Contains(text);
            if (!Swedish.IsMatch(text) && !(isEyebrow && !node.Ancestors().OfType<InvocationExpressionSyntax>().Any(i => AllowedCalls.IsMatch(i.Expression.ToString())))) continue;
            var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

            // Närmaste tillåtna anrop, och vilket argument texten står i.
            var arg = node.Ancestors().OfType<ArgumentSyntax>()
                .FirstOrDefault(a => a.Parent?.Parent is InvocationExpressionSyntax i && AllowedCalls.IsMatch(i.Expression.ToString()));
            if (arg is null)
            {
                // Svenska halvor som byggs i förväg och sedan skickas till L.T: variabeln heter då "...Sv".
                if (node.Ancestors().OfType<VariableDeclaratorSyntax>().FirstOrDefault()?.Identifier.Text.EndsWith("Sv", StringComparison.Ordinal) == true) continue;
                found.Add($"{line}: \"{text.Trim()}\" går inte genom L.T");
                continue;
            }
            var call = (InvocationExpressionSyntax)arg.Parent!.Parent!;
            if (call.Expression.ToString() != "L.T" || call.ArgumentList.Arguments.IndexOf(arg) != 1) continue;
            found.Add($"{line}: svenska i den engelska texten: \"{text.Trim()}\"");
        }
        return found;
    }

    internal static IReadOnlyList<string> CheckXaml(string xaml)
    {
        var found = new List<string>();
        string[] textAttributes = ["Text", "Content", "Header", "ToolTip", "Title", "PlaceholderText", "Value", "Description", "Name"];
        foreach (var e in XDocument.Parse(xaml, LoadOptions.SetLineInfo).Descendants())
        {
            var line = ((System.Xml.IXmlLineInfo)e).LineNumber;
            foreach (var t in e.Nodes().OfType<XText>().Select(t => t.Value.Trim()))
            {
                if (Letters.IsMatch(t) && !SameInBoth.Contains(t) && e.Name.LocalName is "TextBlock" or "Run" or "Button" or "Label") found.Add($"{line}: \"{t}\"");
            }
            foreach (var a in e.Attributes())
            {
                var v = a.Value;
                var name = a.Name.LocalName.Split('.')[^1];
                if (Regex.Match(v, @"^\{c:T\b.*\}$", RegexOptions.Singleline).Success)
                {
                    var en = Regex.Match(v, @"En='((?:[^'\\]|\\.)*)'");
                    if (!v.Contains("Sv=") || !en.Success) found.Add($"{line}: ett av språken saknas i {v}");
                    continue;
                }
                if (v.StartsWith('{'))
                {
                    // Text i ett bindningsformat översätts inte: StringFormat='Senast: {0}'.
                    var format = Regex.Match(v, @"(StringFormat|FallbackValue|TargetNullValue)=(?!\{c:T )('[^']*'|[^,}]*(\{[^}]*\}[^,}]*)*)");
                    var words = Regex.Replace(format.Groups[2].Value, @"\{[^}]*\}", " ").Trim('\'', ' ', '}');
                    if (format.Success && Letters.IsMatch(words) && !words.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => !Letters.IsMatch(w) || SameInBoth.Contains(w))) found.Add($"{line}: \"{words}\" i {v}");
                    continue;
                }
                if (Swedish.IsMatch(v)) found.Add($"{line}: {name}=\"{v}\"");
                else if (textAttributes.Contains(name) && a.Name.Namespace == XNamespace.None && !IsSetterForOther(e, name) && name != "Name" && Letters.IsMatch(v) && !SameInBoth.Contains(v.Trim())) found.Add($"{line}: {name}=\"{v}\"");
            }
        }
        return found;
    }

    /// <summary>Value="..." är bara text när den sätter en textegenskap (annars färger, storlekar, True/False).</summary>
    private static bool IsSetterForOther(XElement e, string attribute) =>
        attribute == "Value" && !(e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value is "Text" or "Content" or "ToolTip" or "Header" or "Title");

    private static void AssertNone(string pattern, Func<string, IReadOnlyList<string>> check)
    {
        var files = Files(pattern).ToList();
        Assert.NotEmpty(files);
        var found = files.SelectMany(f => check(File.ReadAllText(f)).Select(x => Path.GetFileName(f) + ":" + x)).ToList();
        Assert.True(found.Count == 0, "Text som inte översätts:\n" + string.Join("\n", found));
    }

    [Fact]
    public void Code_has_no_untranslated_text() => AssertNone("*.cs", CheckCode);

    [Fact]
    public void Xaml_has_no_untranslated_text() => AssertNone("*.xaml", CheckXaml);

    [Theory]
    [InlineData("class A { string a = \"Läser in…\"; }", 1)]
    [InlineData("class A { string a = $\"{1} och mer\"; }", 1)]
    [InlineData("class A { string a = L.T(\"Läser in…\", \"Läser in…\"); }", 1)]
    [InlineData("class A { string a = L.T(\"Läser in…\", \"Loading…\"); }", 0)]
    [InlineData("class A { void B() { Log.Warning(\"Kunde inte läsa\"); } }", 0)]
    public void Code_check_finds_what_it_should(string code, int expected) => Assert.Equal(expected, CheckCode(code).Count);

    [Theory]
    [InlineData("<TextBlock Text=\"Not translated\" />", 1)]
    [InlineData("<Setter Property=\"Text\" Value=\"Analysen\" />", 1)]
    [InlineData("<Setter Property=\"Fill\" Value=\"Red\" />", 0)]
    [InlineData("<TextBlock Text=\"{Binding X, StringFormat='Senast: {0:HH:mm}'}\" />", 1)]
    [InlineData("<TextBlock Text=\"{Binding X, StringFormat='{}{0:0} MB'}\" />", 0)]
    [InlineData("<TextBlock Text=\"{c:T Sv='Hej', En='Hi'}\" />", 0)]
    [InlineData("<TextBlock Text=\"{c:T Sv='Hej'}\" />", 1)]
    public void Xaml_check_finds_what_it_should(string xaml, int expected) => Assert.Equal(expected, CheckXaml(xaml).Count);
}
