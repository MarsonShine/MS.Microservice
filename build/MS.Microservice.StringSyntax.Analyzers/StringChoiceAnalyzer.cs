using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace MS.Microservice.StringSyntax.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StringChoiceAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor InvalidChoice = new(
        ChoiceSyntax.DiagnosticId, "字符串选项拼写有误", "{0} 不在可用选项中，请使用 {1}",
        "StringSyntax", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
    {
        get;
    } =
        ImmutableArray.Create(InvalidChoice);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (start.Compilation.GetTypeByMetadataName(ChoiceSyntax.AttributeName) is { } attributeType)
            {
                start.RegisterOperationAction(ctx => CheckChoice(ctx, attributeType),
                    OperationKind.Argument, OperationKind.SimpleAssignment, OperationKind.FieldInitializer,
                    OperationKind.PropertyInitializer, OperationKind.ParameterInitializer);
            }
        });
    }

    private static void CheckChoice(OperationAnalysisContext context, INamedTypeSymbol attributeType)
    {
        var (target, expression) = ChoiceSyntax.GetUse(context.Operation);
        if (target is null || expression?.ConstantValue is not { HasValue: true, Value: string value })
        {
            return;
        }

        var arguments = ChoiceSyntax.GetChoiceArguments(target, attributeType);
        if (arguments.IsEmpty)
        {
            return;
        }

        // Most writes are valid. Only prepare a display list when a diagnostic needs one.
        foreach (var argument in arguments)
        {
            if (argument.Kind == TypedConstantKind.Primitive && argument.Value is string choice && choice == value)
            {
                return;
            }
        }

        var choices = ChoiceSyntax.GetDistinctChoices(arguments);
        if (!choices.IsEmpty)
        {
            var allowed = string.Join("、", choices.Select(choice => SymbolDisplay.FormatLiteral(choice, quote: true)));
            context.ReportDiagnostic(Diagnostic.Create(InvalidChoice, expression.Syntax.GetLocation(),
                SymbolDisplay.FormatLiteral(value, quote: true), allowed));
        }
    }
}
