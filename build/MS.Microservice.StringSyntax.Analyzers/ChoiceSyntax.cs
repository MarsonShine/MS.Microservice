using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace MS.Microservice.StringSyntax.Analyzers;

internal static class ChoiceSyntax
{
    internal const string DiagnosticId = "MSSTR001";
    internal const string AttributeName = "System.Diagnostics.CodeAnalysis.StringSyntaxAttribute";

    internal static ImmutableArray<string> GetChoices(
        SemanticModel model, LiteralExpressionSyntax literal, CancellationToken cancellationToken)
    {
        var value = model.GetOperation(literal, cancellationToken);
        while (value?.Parent is IParenthesizedOperation or IConversionOperation { IsImplicit: true })
        {
            value = value.Parent;
        }

        var (target, assignedValue) = GetUse(value?.Parent);
        if (target is null || value != assignedValue ||
            model.Compilation.GetTypeByMetadataName(AttributeName) is not { } attributeType)
        {
            return ImmutableArray<string>.Empty;
        }

        return GetDistinctChoices(GetChoiceArguments(target, attributeType));
    }

    internal static (ISymbol? Target, IOperation? Value) GetUse(IOperation? operation) => operation switch
    {
        IArgumentOperation { ArgumentKind: ArgumentKind.Explicit } argument => (argument.Parameter, argument.Value),
        ISimpleAssignmentOperation { Target: IFieldReferenceOperation field } assignment =>
            (field.Field, assignment.Value),
        ISimpleAssignmentOperation { Target: IPropertyReferenceOperation property } assignment =>
            (property.Property, assignment.Value),
        IFieldInitializerOperation { InitializedFields.Length: 1 } initializer =>
            (initializer.InitializedFields[0], initializer.Value),
        IPropertyInitializerOperation { InitializedProperties.Length: 1 } initializer =>
            (initializer.InitializedProperties[0], initializer.Value),
        IParameterInitializerOperation initializer => (initializer.Parameter, initializer.Value),
        _ => default
    };

    internal static ImmutableArray<TypedConstant> GetChoiceArguments(ISymbol target, INamedTypeSymbol attributeType)
    {
        var type = target switch
        {
            IParameterSymbol parameter => parameter.Type,
            IFieldSymbol field => field.Type,
            IPropertySymbol property => property.Type,
            _ => null
        };
        if (type?.SpecialType != SpecialType.System_String)
        {
            return ImmutableArray<TypedConstant>.Empty;
        }

        foreach (var attribute in target.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
            {
                continue;
            }

            var arguments = attribute.ConstructorArguments;
            if (arguments.Length == 2 &&
                arguments[0] is { Kind: TypedConstantKind.Primitive, Value: "MS.Choice" } &&
                arguments[1] is { Kind: TypedConstantKind.Array, IsNull: false } choices)
            {
                return choices.Values;
            }
        }

        return ImmutableArray<TypedConstant>.Empty;
    }

    internal static ImmutableArray<string> GetDistinctChoices(ImmutableArray<TypedConstant> arguments) =>
        arguments.IsEmpty ? ImmutableArray<string>.Empty : arguments
            .Where(item => item.Kind == TypedConstantKind.Primitive)
            .Select(item => item.Value).OfType<string>()
            .Distinct(StringComparer.Ordinal).ToImmutableArray();
}
