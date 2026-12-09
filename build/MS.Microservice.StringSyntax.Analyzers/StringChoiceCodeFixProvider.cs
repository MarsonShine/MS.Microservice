using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MS.Microservice.StringSyntax.Analyzers;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(StringChoiceCodeFixProvider)), Shared]
public sealed class StringChoiceCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(ChoiceSyntax.DiagnosticId);

    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var document = context.Document;
        var root = await document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root?.FindNode(context.Span, getInnermostNodeForTie: true) is not LiteralExpressionSyntax literal ||
            literal.Span != context.Span || literal.ContainsDiagnostics || !literal.Token.IsKind(SyntaxKind.StringLiteralToken))
        {
            return;
        }

        var model = await document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (model is null)
        {
            return;
        }

        var token = literal.Token;
        bool verbatim = token.Text.StartsWith("@", StringComparison.Ordinal);
        foreach (string choice in ChoiceSyntax.GetChoices(model, literal, context.CancellationToken))
        {
            context.RegisterCodeFix(CodeAction.Create($"改为“{ChoiceLiteral.Display(choice)}”", _ =>
            {
                string text = (verbatim ? "@\"" : "\"") + ChoiceLiteral.Content(choice, verbatim) + "\"";
                var replacement = SyntaxFactory.Literal(token.LeadingTrivia, text, choice, token.TrailingTrivia);
                return Task.FromResult(document.WithSyntaxRoot(root.ReplaceToken(token, replacement)));
            }, equivalenceKey: choice), context.Diagnostics);
        }
    }
}
