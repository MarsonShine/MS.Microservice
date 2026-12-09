using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using MS.Microservice.StringSyntax.Analyzers;
using Xunit;

namespace MS.Microservice.StringSyntax.Analyzers.Tests;

public sealed class StringChoiceAnalyzerTests
{
    [Fact]
    public async Task ChecksExplicitConstantWritesAndIgnoresOtherStringContracts()
    {
        const string source = """
            using System.Diagnostics.CodeAnalysis;
            class Settings
            {
                [StringSyntax("MS.Choice", "lf", "crlf")]
                public string Field = "wrong field";
                [StringSyntax("MS.Choice", "on", "off")]
                public string Mode { get; set; } = "wrong property";
                [StringSyntax("MS.Choice", 1, null)]
                public string Unrestricted = "any";
                static void Choose(string note, [StringSyntax("MS.Choice", "first", "first", 1, null, "second")] string value = "wrong default") { }
                static void Json([StringSyntax(StringSyntaxAttribute.Json)] string value) { }
                static void Custom([StringSyntax("Other.Choice", "one")] string value) { }
                void Run(string fromUser)
                {
                    const string typo = "Second";
                    Choose(note: "anything", value: typo);
                    Choose(value: "sec" + "ond", note: "anything");
                    Choose("implicit default");
                    Field = "LF";
                    _ = new Settings { Mode = "bad mode" };
                    Mode = fromUser;
                    Mode = null;
                    Json("anything");
                    Custom("anything");
                }
            }
            """;

        var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var diagnostics = await compilation.WithAnalyzers([new StringChoiceAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        var typo = Assert.Single(diagnostics, diagnostic =>
            diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan) == "typo");
        Assert.Equal("\"Second\" 不在可用选项中，请使用 \"first\"、\"second\"", typo.GetMessage());
        var expressions = diagnostics.OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start).Select(diagnostic =>
        {
            Assert.Equal("MSSTR001", diagnostic.Id);
            var span = diagnostic.Location.SourceSpan;
            return source.Substring(span.Start, span.Length);
        });
        Assert.Equal(["\"wrong field\"", "\"wrong property\"", "\"wrong default\"", "typo", "\"LF\"", "\"bad mode\""], expressions);
    }
}
