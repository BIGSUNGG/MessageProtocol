using MessageProtocol.CodeGenerator.Reference;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace MessageProtocol.CodeGenerator.Metadata
{
    /// <summary>Metadata for a single serializable member.</summary>
    internal class MemberMetadata
    {
        public ISymbol Symbol { get; }
        public string Name { get; }
        public ITypeSymbol Type { get; }
        public bool IsField { get; }
        public bool IsProperty { get; }
        public bool IsMessage { get; }

        /// <summary>
        /// The member name as it must appear in generated source. A member declared with a keyword identifier
        /// (<c>public int @event;</c>) is named <c>event</c> on the symbol, so emitting it bare yields
        /// <c>message.event</c> — a syntax error in code the user cannot edit. The verbatim prefix restores it.
        /// </summary>
        public string EscapedName => SyntaxFacts.GetKeywordKind(Name) == Microsoft.CodeAnalysis.CSharp.SyntaxKind.None
            ? Name
            : "@" + Name;

        public MemberMetadata(ISymbol symbol, AttributeReferences references)
        {
            Symbol = symbol;
            Name = symbol.Name;
            Type = symbol is IFieldSymbol field ? field.Type : ((IPropertySymbol)symbol).Type;
            IsField = symbol is IFieldSymbol;
            IsProperty = symbol is IPropertySymbol;
            IsMessage = IsMessageType(Type, references);
        }

        static bool IsMessageType(ITypeSymbol typeSymbol, AttributeReferences references)
        {
            if (typeSymbol is not INamedTypeSymbol namedType)
            {
                return false;
            }

            return namedType.ContainAttribute(references.MessageAttributeType);
        }
    }
}
