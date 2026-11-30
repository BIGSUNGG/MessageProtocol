using MessageProtocol.CodeGenerator.Reference;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Threading;

namespace MessageProtocol.CodeGenerator
{
    /// <summary>
    /// Resolves the source location a diagnostic should point at, so the IDE highlights the argument or declaration the
    /// developer has to change instead of the whole type identifier. Every method falls back to the type identifier, so a
    /// diagnostic is never reported without a position (a missing attribute syntax is possible for metadata symbols).
    /// </summary>
    internal static class DiagnosticLocations
    {
        /// <summary>The whole <c>[Message]</c> attribute — used when the attribute usage as a whole is invalid (MSGPROT018).</summary>
        public static Location ForMessageAttribute(
            INamedTypeSymbol typeSymbol,
            AttributeReferences references,
            CancellationToken cancellationToken)
        {
            var attribute = typeSymbol.FindAttribute(references.MessageAttributeType);
            return attribute?.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation()
                ?? typeSymbol.Locations.FirstOrDefault()
                ?? Location.None;
        }

        /// <summary>The <c>id</c> constructor argument of <c>[Message]</c> (MSGPROT005).</summary>
        public static Location ForMessageIdArgument(
            INamedTypeSymbol typeSymbol,
            AttributeReferences references,
            CancellationToken cancellationToken)
        {
            return ForMessageArgument(
                typeSymbol,
                references,
                static parameter => parameter.Type.SpecialType == SpecialType.System_UInt32,
                cancellationToken);
        }

        /// <summary>The <c>category</c> constructor argument of <c>[Message]</c> (MSGPROT013).</summary>
        public static Location ForMessageCategoryArgument(
            INamedTypeSymbol typeSymbol,
            AttributeReferences references,
            CancellationToken cancellationToken)
        {
            return ForMessageArgument(
                typeSymbol,
                references,
                static parameter => parameter.Type.TypeKind == TypeKind.Enum && parameter.Type.Name != nameof(MessageKind),
                cancellationToken);
        }

        /// <summary>
        /// The innermost containing type that is not <see langword="partial"/> (MSGPROT002) — the declaration the
        /// developer has to change, not the nested message type the diagnostic used to point at.
        /// </summary>
        public static (Location Location, string ContainingTypeName) ForContainingTypeRequiringPartial(
            INamedTypeSymbol typeSymbol,
            Location fallback)
        {
            for (var containing = typeSymbol.ContainingType; containing != null; containing = containing.ContainingType)
            {
                if (!MessageCodeGenerator.IsPartial(containing))
                {
                    return (containing.Locations.FirstOrDefault() ?? fallback, containing.Name);
                }
            }

            return (fallback, typeSymbol.ContainingType?.Name ?? typeSymbol.Name);
        }

        static Location ForMessageArgument(
            INamedTypeSymbol typeSymbol,
            AttributeReferences references,
            Func<IParameterSymbol, bool> matches,
            CancellationToken cancellationToken)
        {
            var typeLocation = typeSymbol.Locations.FirstOrDefault() ?? Location.None;
            var attribute = typeSymbol.FindAttribute(references.MessageAttributeType);
            if (attribute?.AttributeConstructor is not { } constructor
                || attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) is not AttributeSyntax syntax
                || syntax.ArgumentList is null)
            {
                return typeLocation;
            }

            int argumentIndex = -1;
            for (int i = 0; i < constructor.Parameters.Length && i < attribute.ConstructorArguments.Length; i++)
            {
                if (matches(constructor.Parameters[i]))
                {
                    argumentIndex = i;
                    break;
                }
            }

            if (argumentIndex < 0)
            {
                return typeLocation;
            }

            var arguments = syntax.ArgumentList.Arguments;
            string parameterName = constructor.Parameters[argumentIndex].Name;
            bool anyNamed = false;
            foreach (var argument in arguments)
            {
                // `id: value` binds a constructor parameter by name (NameColon); `id = value` targets a
                // field/property (NameEquals). Either way the argument is not at the parameter's positional index.
                string? argumentName = argument.NameEquals?.Name.Identifier.ValueText
                    ?? argument.NameColon?.Name.Identifier.ValueText;
                if (argumentName is null)
                {
                    continue;
                }

                anyNamed = true;
                if (argumentName == parameterName)
                {
                    return argument.GetLocation();
                }
            }

            // Positional mapping is only meaningful when no argument was named.
            if (!anyNamed && argumentIndex < arguments.Count)
            {
                return arguments[argumentIndex].GetLocation();
            }

            return typeLocation;
        }
    }
}
