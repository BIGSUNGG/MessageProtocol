using MessageProtocol.CodeGenerator.Graph;
using MessageProtocol.CodeGenerator.Metadata;
using MessageProtocol.CodeGenerator.Reference;
using Microsoft.CodeAnalysis;
using System.Text;

namespace MessageProtocol.CodeGenerator.Generate
{
    internal static partial class MessageSerializeCodeEmitter
    {
        /// <summary>Partial type declaration + base types/interfaces + static member placement.</summary>
        internal static class Define
        {
            public static string Emit(TypeMetadata typeMeta, SerializationGraph serializationGraph, AttributeReferences attributeReferences, EmitState state, IAssemblySymbol? consumerAssembly, ConstructionConflicts? conflicts)
            {
                var sb = new StringBuilder();
                string indent = GetTypeIndent(typeMeta);
                string declarationIndent = GetNamespaceIndent(typeMeta);

                sb.AppendLine();

                // Open the containing-type partial wrappers first.
                foreach (var containingType in typeMeta.ContainingTypes)
                {
                    sb.AppendLine($"{declarationIndent}partial {containingType.DeclarationKeyword} {containingType.Name}{containingType.TypeParameters}{containingType.Constraints}");
                    sb.AppendLine($"{declarationIndent}{{");
                    declarationIndent += "    ";
                }

            string baseAndInterfaces = GetBaseAndInterfaces(typeMeta, attributeReferences);
            string staticHidingModifier = GetStaticHidingModifier(typeMeta);
            sb.AppendLine($"{declarationIndent}{typeMeta.AccessibilityKeyword} partial {typeMeta.DeclarationKeyword} {typeMeta.DeclarationName}{baseAndInterfaces}");
            sb.AppendLine($"{declarationIndent}{{");
            sb.AppendLine($"{declarationIndent}    public {staticHidingModifier}static uint MessageId => {typeMeta.GetMessageId()};");
            // Wire-layout fingerprint (ADR-0010): a build-time constant the runtime catalog can compare without the source.
            // Shares the derived-type `new` rule with MessageId — a base message type emits the same const, and hiding it
            // without `new` is CS0108 inside generated code.
            sb.AppendLine($"{declarationIndent}    public {staticHidingModifier}const string LayoutFingerprint = \"{LayoutFingerprint.Compute(typeMeta, serializationGraph, conflicts)}\";");
            // Per-member integer encoding in words (ADR-0011) — the runtime catalog exposes it via GetWireLayout; the
            // fingerprint already covers it, but a hash cannot tell an operator *which* member diverged.
            sb.AppendLine($"{declarationIndent}    public {staticHidingModifier}const string WireLayout = \"{LayoutFingerprint.ComputeWireLayout(typeMeta)}\";");
            if (typeMeta.CanUseModuleInitializer)
            {
                sb.AppendLine($"{declarationIndent}    {Method.EmitOnModuleInitialize(typeMeta, indent + "     ", consumerAssembly, serializationGraph, state)}");
                sb.AppendLine($"{declarationIndent}");
            }
            sb.AppendLine($"{declarationIndent}    {Method.EmitSerialize(typeMeta, indent + "    ", serializationGraph, state)}");
                sb.AppendLine($"{declarationIndent}");
                sb.AppendLine($"{declarationIndent}    {Method.EmitDeserialize(typeMeta, indent + "    ", serializationGraph, state)}");
                sb.AppendLine($"{declarationIndent}");
                sb.AppendLine($"{declarationIndent}    {Method.EmitHelperMethods(indent + "    ", serializationGraph, state)}");
                sb.AppendLine($"{declarationIndent}}}");

            for (int i = typeMeta.ContainingTypes.Length - 1; i >= 0; i--)
            {
                declarationIndent = declarationIndent.Substring(0, declarationIndent.Length - 4);
                sb.AppendLine($"{declarationIndent}}}");
            }

            return sb.ToString();
        }

            static string GetNamespaceIndent(TypeMetadata typeMeta)
            {
                string namespaceName = typeMeta.Symbol.ContainingNamespace.ToDisplayString();
                bool hasNamespace = !string.IsNullOrEmpty(namespaceName) && namespaceName != "<global namespace>";
                return hasNamespace ? "    " : "";
            }

            static string GetTypeIndent(TypeMetadata typeMeta)
            {
                return GetNamespaceIndent(typeMeta) + new string(' ', typeMeta.ContainingTypes.Length * 4);
            }

            static string GetBaseAndInterfaces(TypeMetadata typeMeta, AttributeReferences attributeReferences)
            {
                var parts = new List<string>();

                var baseType = typeMeta.Symbol.BaseType;
                bool canHaveBaseType = typeMeta.DeclarationKind == TypeDeclarationKind.Class ||
                                       typeMeta.DeclarationKind == TypeDeclarationKind.RecordClass;
                if (canHaveBaseType &&
                    baseType != null &&
                    baseType.SpecialType != SpecialType.System_Object &&
                    baseType.SpecialType != SpecialType.System_ValueType)
                {
                    // global:: so a consumer type named like the base type's namespace cannot capture the reference
                    // in the generated partial (CS0426 with no MSGPROT diagnostic).
                    parts.Add(baseType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                }

                // Group / Standalone use MessageId as their protocol identifier, so IHasIdMessageSerializable.
                bool hasIdInProtocol = typeMeta.IsGroupMessage || typeMeta.IsStandaloneMessage;
                parts.Add(hasIdInProtocol
                    ? $"IHasIdMessageSerializable<{typeMeta.DeclarationName}>"
                    : $"IMessageSerializable<{typeMeta.DeclarationName}>");

                // Keep the original declaration's interfaces, removing only duplicates of the generated serialization interfaces.
                foreach (var interfaceType in typeMeta.Symbol.Interfaces)
                {
                    if (IsGeneratedSerializationInterface(interfaceType, attributeReferences.MessageSerializableInterfaceType, typeMeta.Symbol) ||
                        IsGeneratedSerializationInterface(interfaceType, attributeReferences.HasIdMessageSerializableInterfaceType, typeMeta.Symbol))
                    {
                        continue;
                    }

                    parts.Add(interfaceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                }

                if (parts.Count == 0)
                {
                    return "";
                }

                return " : " + string.Join(", ", parts);
            }

            static bool IsGeneratedSerializationInterface(
                INamedTypeSymbol interfaceType,
                INamedTypeSymbol? expectedDefinition,
                INamedTypeSymbol messageType)
            {
                return expectedDefinition != null &&
                    interfaceType.IsGenericType &&
                    interfaceType.TypeArguments.Length == 1 &&
                    SymbolEqualityComparer.Default.Equals(interfaceType.OriginalDefinition, expectedDefinition) &&
                    SymbolEqualityComparer.Default.Equals(interfaceType.TypeArguments[0], messageType);
            }
        }
    }
}
