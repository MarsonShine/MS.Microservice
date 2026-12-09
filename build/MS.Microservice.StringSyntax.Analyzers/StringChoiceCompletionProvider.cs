using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Options;
using Microsoft.CodeAnalysis.Text;

namespace MS.Microservice.StringSyntax.Analyzers;

[ExportCompletionProvider(nameof(StringChoiceCompletionProvider), LanguageNames.CSharp), Shared]
public sealed class StringChoiceCompletionProvider : CompletionProvider
{
    public override bool ShouldTriggerCompletion(SourceText text, int caretPosition,
        CompletionTrigger trigger, OptionSet options)
    {
        if (trigger.Kind != CompletionTriggerKind.Insertion)
        {
            return false;
        }

        int quote = caretPosition - 1;
        if (trigger.Character != '"')
        {
            if (!char.IsLetterOrDigit(trigger.Character) && trigger.Character != '_')
            {
                return false;
            }

            quote--;
        }

        if (quote < 0 || text[quote] != '"')
        {
            return false;
        }

        int previous = quote - 1;
        if (previous >= 0 && text[previous] == '@')
        {
            previous--;
        }

        // Keep the per-keystroke scan bounded. Explicit completion also works across longer gaps or comments.
        int limit = Math.Max(0, quote - 64);
        while (previous >= limit && char.IsWhiteSpace(text[previous]))
        {
            previous--;
        }

        return previous >= limit && text[previous] is '(' or '[' or '{' or ',' or ':' or '=';
    }

    public override async Task ProvideCompletionsAsync(CompletionContext context)
    {
        int position = context.Position;
        if (position == 0)
        {
            return;
        }

        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var token = root.FindToken(position - 1);
        if (!token.IsKind(SyntaxKind.StringLiteralToken) || token.Parent is not LiteralExpressionSyntax literal)
        {
            return;
        }

        // Collection initializers and extension receivers can bind to parameters without argument syntax.
        if (literal.Parent is ReturnStatementSyntax or ArrowExpressionClauseSyntax or
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent.Parent: LocalDeclarationStatementSyntax } })
        {
            return;
        }

        bool verbatim = token.Text.StartsWith("@", StringComparison.Ordinal);
        int start = token.SpanStart + (verbatim ? 2 : 1);
        bool unterminated = token.ContainsDiagnostics && token.GetDiagnostics().Any(d => d.Id is "CS1010" or "CS1039");
        // A missing closing quote can pull surrounding code into the token. Only replace up to the caret.
        int end = unterminated ? position : token.Span.End - 1;
        if (position < start || position > end || position > token.Span.End)
        {
            return;
        }

        var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (model is null)
        {
            return;
        }

        var choices = ChoiceSyntax.GetChoices(model, literal, context.CancellationToken);
        if (choices.IsEmpty)
        {
            return;
        }

        context.CompletionListSpan = TextSpan.FromBounds(start, end);
        context.IsExclusive = true;
        foreach (string choice in choices)
        {
            string content = ChoiceLiteral.Content(choice, verbatim);
            var display = verbatim ? ChoiceLiteral.Display(choice) : ChoiceLiteral.DisplayEscaped(content);
            var item = CompletionItem.Create(display)
                .AddProperty("Content", unterminated ? content + "\"" : content);
            context.AddItem(item);
        }
    }

    public override Task<CompletionChange> GetChangeAsync(Document document, CompletionItem item,
        char? commitKey, CancellationToken cancellationToken) =>
        Task.FromResult(CompletionChange.Create(new TextChange(item.Span, item.Properties["Content"])));
}
