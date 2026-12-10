using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace MS.Microservice.ValueObjects.Generator;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DirectConstructionAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Rule = new(
        "VO003", "Use the value object factory",
        "Use '{0}.Create' or '{0}.TryCreate' to construct this value object",
        "ValueObjects", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            // Every generated constructor requires this source method. Skip operation analysis in other assemblies.
            if (!start.Compilation.ContainsSymbolsWithName(ValueObjectGenerator.HookName, SymbolFilter.Member, start.CancellationToken))
            {
                return;
            }

            var valueObject = start.Compilation.Assembly.GetTypeByMetadataName(ValueObjectGenerator.AttributeName);
            var generatedCode = start.Compilation.GetTypeByMetadataName("System.CodeDom.Compiler.GeneratedCodeAttribute");
            if (valueObject is null || generatedCode is null)
            {
                return;
            }

            start.RegisterSymbolStartAction(scope =>
            {
                var type = (INamedTypeSymbol)scope.Symbol;
                // Nested types have distinct Roslyn scopes and can access the enclosing private constructor.
                while (type.ContainingType is { } enclosing)
                {
                    type = enclosing;
                }
                if (!type.IsSealed || !type.GetAttributes().Any(attribute =>
                    SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, valueObject)))
                {
                    return;
                }
                var constructor = FindGeneratedConstructor(type, generatedCode);
                if (constructor is null)
                {
                    return;
                }
                scope.RegisterOperationAction(operation =>
                {
                    var direct = operation.Operation switch
                    {
                        IObjectCreationOperation creation => SymbolEqualityComparer.Default.Equals(creation.Constructor, constructor),
                        IDynamicObjectCreationOperation creation => SymbolEqualityComparer.Default.Equals(creation.Type, type),
                        _ => false
                    };
                    if (direct)
                    {
                        operation.ReportDiagnostic(Diagnostic.Create(Rule, operation.Operation.Syntax.GetLocation(), type.Name));
                    }
                }, OperationKind.ObjectCreation, OperationKind.DynamicObjectCreation);
            }, SymbolKind.NamedType);
        });
    }

    private static IMethodSymbol? FindGeneratedConstructor(INamedTypeSymbol type, INamedTypeSymbol generatedCode)
    {
        foreach (var constructor in type.InstanceConstructors)
        {
            if (constructor.DeclaredAccessibility != Accessibility.Private)
            {
                continue;
            }
            foreach (var marker in constructor.GetAttributes())
            {
                if (SymbolEqualityComparer.Default.Equals(marker.AttributeClass, generatedCode)
                    && marker.ConstructorArguments.Length == 2
                    && marker.ConstructorArguments[0].Value is ValueObjectSource.ToolName)
                {
                    return constructor;
                }
            }
        }
        return null;
    }
}
