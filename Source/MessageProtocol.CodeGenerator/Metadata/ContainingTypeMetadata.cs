using Microsoft.CodeAnalysis;

namespace MessageProtocol.CodeGenerator.Metadata
{
    /// <summary>Containing-type declaration info wrapping a nested message type (used to rebuild partial wrappers in generated code).</summary>
    internal readonly struct ContainingTypeMetadata
    {
        public TypeDeclarationKind DeclarationKind { get; }
        public string DeclarationKeyword => TypeDeclarationKindHelper.GetDeclarationKeyword(DeclarationKind);
        public string Name { get; }
        public string TypeParameters { get; }
        public string Constraints { get; }

        /// <summary>
        /// Whether the containing type declares its own type parameters. A generic containing type blocks automatic
        /// registration ([ModuleInitializer]) — generic constructions register through their carrier instead (ADR-0003).
        /// </summary>
        public bool HasTypeParameters { get; }

        /// <summary>
        /// Whether the containing type itself is accessible at the module level (internal or wider). One private or
        /// protected link in the nesting chain makes any [ModuleInitializer] inside it illegal (CS8814).
        /// </summary>
        public bool IsAccessibleAtModuleLevel { get; }

        public ContainingTypeMetadata(INamedTypeSymbol symbol)
        {
            DeclarationKind = TypeDeclarationKindHelper.GetDeclarationKind(symbol);
            Name = symbol.Name;
            TypeParameters = GetTypeParameters(symbol);
            Constraints = GetTypeConstraints(symbol);
            HasTypeParameters = symbol.TypeParameters.Length > 0;
            IsAccessibleAtModuleLevel = TypeMetadata.HasModuleLevelAccessibility(symbol.DeclaredAccessibility);
        }

        static string GetTypeParameters(INamedTypeSymbol symbol)
        {
            if (symbol.TypeParameters.Length == 0)
            {
                return string.Empty;
            }

            return "<" + string.Join(", ", symbol.TypeParameters.Select(tp => tp.Name)) + ">";
        }

        static string GetTypeConstraints(INamedTypeSymbol symbol)
        {
            if (symbol.TypeParameters.Length == 0)
            {
                return string.Empty;
            }

            var constraints = symbol.TypeParameters
                .Select(GetConstraintClause)
                .Where(clause => !string.IsNullOrEmpty(clause));

            return string.Concat(constraints);
        }

        static string GetConstraintClause(ITypeParameterSymbol typeParameter)
        {
            var parts = new List<string>();

            if (typeParameter.HasReferenceTypeConstraint)
            {
                parts.Add("class");
            }

            if (typeParameter.HasValueTypeConstraint)
            {
                parts.Add("struct");
            }

            foreach (var constraintType in typeParameter.ConstraintTypes)
            {
                parts.Add(constraintType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
            }

            if (typeParameter.HasConstructorConstraint)
            {
                parts.Add("new()");
            }

            if (parts.Count == 0)
            {
                return string.Empty;
            }

            return $" where {typeParameter.Name} : {string.Join(", ", parts)}";
        }
    }
}
