using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using MS.Microservice.StringSyntax.Analyzers;
using Xunit;

namespace MS.Microservice.StringSyntax.Analyzers.Tests;

public class StringChoiceEditorTests
{
    private const string Source = """
        using System.Diagnostics.CodeAnalysis;
        class Choices : System.Collections.IEnumerable
        {
            public System.Collections.IEnumerator GetEnumerator() => throw new System.NotImplementedException();
            public void Add([StringSyntax("MS.Choice", "element")] string value) {}
            public void Add([StringSyntax("MS.Choice", "left")] string key, [StringSyntax("MS.Choice", "right")] string value) {}
        }
        static class Extensions
        {
            public static void Select([StringSyntax("MS.Choice", "receiver")] this string value) {}
        }
        record Options
        {
            [StringSyntax("MS.Choice", "\r\n", "\n", "\r")]
            public string LineEnding { get; set; }
            [StringSyntax("MS.Choice", "field")]
            public string Field = "field-init";
            [StringSyntax("MS.Choice", "property")]
            public string Property { get; init; } = "prop-init";
            public string this[[StringSyntax("MS.Choice", "key")] string key] => key;
            static void Default([StringSyntax("MS.Choice", "default")] string value = "param-init") { }
            static void Pick(string note, [StringSyntax("MS.Choice", "a\"b\\c", "\t")] string value) { }
            static void Run()
            {
                _ = new Options { LineEnding = /* before */ "xx" /* after */ };
                Pick(value: @"bad", note: "ordinary");
                Pick(value: (/* manual */ @"wrapped"), note: "note");
                _ = new Options()["index"];
                _ = new Options() with { LineEnding = "with" };
                string local = "local-init";
                _ = new Choices { "single", { "pair-key", "pair-value" } };
                "extension".Select();
            }
        }
        """;

    [Fact]
    public void AutomaticTriggerUsesTheOpeningQuoteAndABoundedLookbehind()
    {
        using var workspace = new AdhocWorkspace();
        var provider = new StringChoiceCompletionProvider();
        bool Triggers(string text) => provider.ShouldTriggerCompletion(SourceText.From(text), text.Length,
            CompletionTrigger.CreateInsertionTrigger(text[^1]), workspace.Options);

        foreach (var source in new[] { "Pick(\"", "Pick(\"f", "Pick(name: @\"a", "Set(1, \"", "this[\"",
            "new Choices { \"", "x = \n \"" })
        {
            Assert.True(Triggers(source), source);
        }

        foreach (var source in new[] { "var x = \"yes\"", "// quote \"", "/* quote \"", "x;", "Pick(\"ab",
            "Pick(" + new string(' ', 64) + "\"" })
        {
            Assert.False(Triggers(source), source);
        }
    }

    [Fact]
    public async Task ProjectAnalyzerOffersReadableChoicesAndCommitsTheirExactValues()
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace);
        var service = CompletionService.GetService(document)!;
        var original = await document.GetTextAsync();
        int position = Source.IndexOf("\"xx\"", StringComparison.Ordinal) + 2;

        // Project completion extensions are discovered asynchronously by the Roslyn host.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        CompletionList choices;
        while (true)
        {
            choices = await service.GetCompletionsAsync(document, position, cancellationToken: timeout.Token);
            if (choices.ItemsList.Any(item => item.DisplayText == @"\r\n"))
            {
                break;
            }
            await Task.Delay(100, timeout.Token);
        }

        Assert.Equal(new[] { @"\n", @"\r", @"\r\n" }, choices.ItemsList.Select(item => item.DisplayText).Order(StringComparer.Ordinal));
        var crlf = Assert.Single(choices.ItemsList, item => item.DisplayText == @"\r\n");
        var edit = await service.GetChangeAsync(document, crlf);
        Assert.Equal(Source.Replace("\"xx\"", "\"\\r\\n\""), original.WithChanges(edit.TextChange).ToString());

        position = Source.IndexOf("@\"bad\"", StringComparison.Ordinal) + 3;
        var verbatimChoices = await service.GetCompletionsAsync(document, position);
        var escaped = Assert.Single(verbatimChoices.ItemsList, item => item.DisplayText == "a\\\"b\\\\c");
        edit = await service.GetChangeAsync(document, escaped);
        Assert.Equal(Source.Replace("@\"bad\"", "@\"a\"\"b\\c\""), original.WithChanges(edit.TextChange).ToString());

        position = Source.IndexOf("\"ordinary\"", StringComparison.Ordinal) + 1;
        var ordinary = await service.GetCompletionsAsync(document, position);
        Assert.DoesNotContain(ordinary.ItemsList, item => item.DisplayText == @"\t");

        foreach (var (marker, expected) in new[] {
            ("field-init", "field"), ("prop-init", "property"), ("param-init", "default"),
            ("index", "key"), ("with", @"\r\n"), ("wrapped", @"\t"), ("single", "element"),
            ("pair-key", "left"), ("pair-value", "right"), ("extension", "receiver") })
        {
            position = Source.IndexOf($"\"{marker}\"", StringComparison.Ordinal) + 1;
            var manual = await service.GetCompletionsAsync(document, position);
            Assert.Contains(manual.ItemsList, item => item.DisplayText == expected);
        }

        position = Source.IndexOf("\"local-init\"", StringComparison.Ordinal) + 1;
        var local = await service.GetCompletionsAsync(document, position);
        Assert.DoesNotContain(local.ItemsList, item => item.DisplayText is "field" or "property" or "default" or "key");
    }

    [Theory]
    [InlineData("\"xx\"", @"\n", "\"\\n\"")]
    [InlineData("@\"bad\"", "a\\\"b\\\\c", "@\"a\"\"b\\c\"")]
    public async Task CodeFixReplacesOnlyTheSelectedLiteral(string original, string display, string expected)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace);
        var compilation = (await document.Project.GetCompilationAsync())!;
        var diagnostics = await compilation.WithAnalyzers([new StringChoiceAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        int start = Source.IndexOf(original, StringComparison.Ordinal);
        var diagnostic = Assert.Single(diagnostics, d => d.Location.SourceSpan == new TextSpan(start, original.Length));
        var fixes = new List<CodeAction>();
        await new StringChoiceCodeFixProvider().RegisterCodeFixesAsync(new CodeFixContext(
            document, diagnostic, (fix, _) => fixes.Add(fix), CancellationToken.None));
        var chosen = Assert.Single(fixes, fix => fix.Title == $"改为“{display}”");
        var operations = await chosen.GetOperationsAsync(CancellationToken.None);
        var changed = Assert.Single(operations.OfType<ApplyChangesOperation>()).ChangedSolution.GetDocument(document.Id)!;
        Assert.Equal(Source.Replace(original, expected), (await changed.GetTextAsync()).ToString());
    }

    private static Document CreateDocument(AdhocWorkspace workspace)
    {
        var project = workspace.AddProject("Consumer", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(object).Assembly.Location))
            .AddAnalyzerReference(new AnalyzerFileReference(typeof(StringChoiceAnalyzer).Assembly.Location, new AnalyzerLoader()));
        return project.AddDocument("Options.cs", SourceText.From(Source));
    }

    private sealed class AnalyzerLoader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath)
        {
        }
        public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
    }
}
