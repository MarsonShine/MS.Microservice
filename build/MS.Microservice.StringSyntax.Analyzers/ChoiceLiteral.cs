using Microsoft.CodeAnalysis.CSharp;

namespace MS.Microservice.StringSyntax.Analyzers;

internal static class ChoiceLiteral
{
    internal static string Display(string value) => DisplayEscaped(Content(value, verbatim: false));

    internal static string DisplayEscaped(string escaped) =>
        string.IsNullOrWhiteSpace(escaped) ? "\"" + escaped + "\"" : escaped;

    internal static string Content(string value, bool verbatim)
    {
        if (verbatim)
        {
            return value.Replace("\"", "\"\"");
        }

        string quoted = SymbolDisplay.FormatLiteral(value, quote: true);
        return quoted.Substring(1, quoted.Length - 2);
    }
}
