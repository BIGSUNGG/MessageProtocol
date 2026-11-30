using MessageProtocol.CodeGenerator.Generate;
using MessageProtocol.CodeGenerator.Metadata;
using MessageProtocol.CodeGenerator.Reference;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Immutable;
using System.Text;

// Suppresses RS1024 (4.3-bundled-analyzer false positive): NamedTypeSymbolComparer purely delegates to
// SymbolEqualityComparer.Default, but older bundled analyzers do not recognize custom comparers. The 4.14
// bundled analyzers report no warning.
#pragma warning disable RS1024

namespace MessageProtocol.CodeGenerator
{
    /// <summary>
    /// Incremental source generator that finds partial types marked with the message attribute and generates
    /// Serialize/Deserialize/MessageId plus ModuleInitializer-based auto-registration code.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public class MessageCodeGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            // [Message] is the only attribute of this kind on a declaration; [GenericMessage] is the carrier attribute for construction declarations.
            var generic = CreateAttributeProvider(context, MetadataNames.GenericMessageAttribute);
            var message = CreateAttributeProvider(context, MetadataNames.MessageAttribute);

            var candidates = generic.Collect()
                .Combine(message.Collect())
                .Select(static (sources, _) =>
                {
                    var (genericTypes, messageTypes) = sources;
                    return genericTypes
                        .Concat(messageTypes)
                        .Distinct(NamedTypeSymbolComparer.Instance)
                        .ToImmutableArray();
                });

            var compilationAndCandidates = context.CompilationProvider.Combine(candidates);

            context.RegisterSourceOutput(compilationAndCandidates, static (spc, source) =>
            {
                var (compilation, types) = source;
                var attributeReferences = new AttributeReferences(compilation, CollectMessageDescendantBases(compilation, types));
                // Scan all construction declarations in the compilation first and promote duplicates (a module-load crash cause) to compile-time diagnostics.
                var conflicts = GenericConstruction.CollectConstructionConflicts(types, attributeReferences);
                // Concrete message bases that have derived message types — using such a type as a member's static type
                // serializes by the declared type, silently dropping derived members (MSGPROT012, Known-Issues KI-29).
                var polymorphicBases = CollectPolymorphicMessageBases(types, attributeReferences);
                // Uniqueness state for carrier registration class names — disambiguates on identical-suffix collisions.
                var usedCarrierSuffixes = new HashSet<string>();
                // The protocol this assembly declares for its messages; null keeps the default scope and the unchanged generated output.
                string? protocolScopeId = CollectProtocolScopeId(compilation, spc);
                foreach (var typeSymbol in types)
                {
                    Generate(typeSymbol, compilation, spc, conflicts, usedCarrierSuffixes, attributeReferences, polymorphicBases, protocolScopeId);
                }
            });
        }

        /// <summary>
        /// Reads <c>[assembly: MessageProtocolScope("id")]</c> and reports MSGPROT024 when its argument cannot be used.
        /// One id per compilation: a second assembly-level attribute is CS0579 at the consumer's build. An invalid id returns
        /// <see langword="null"/> so the emitted registration stays in the default scope instead of throwing inside a module
        /// initializer while the assembly loads — the error is reported, so that fallback never reaches a working build.
        /// </summary>
        static string? CollectProtocolScopeId(Compilation compilation, SourceProductionContext context)
        {
            foreach (var attribute in compilation.Assembly.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() != MetadataNames.MessageProtocolScopeAttribute)
                {
                    continue;
                }

                string? protocolId = attribute.ConstructorArguments.Length == 1 ? attribute.ConstructorArguments[0].Value as string : null;
                if (!string.IsNullOrWhiteSpace(protocolId))
                {
                    return protocolId;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.InvalidProtocolScopeId,
                    attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? Location.None,
                    protocolId ?? "null"));
                return null;
            }

            return null;
        }

        static IncrementalValuesProvider<INamedTypeSymbol> CreateAttributeProvider(
            IncrementalGeneratorInitializationContext context,
            string metadataName)
        {
            // Per-attribute syntax provider + Collect: filters to type declarations to keep the incremental pipeline.
            return context.SyntaxProvider.ForAttributeWithMetadataName(
                metadataName,
                predicate: static (node, _) => node is TypeDeclarationSyntax,
                transform: static (ctx, _) => (INamedTypeSymbol)ctx.TargetSymbol);
        }

        internal static void Generate(
            INamedTypeSymbol typeSymbol,
            Compilation compilation,
            SourceProductionContext context,
            ConstructionConflicts conflicts,
            HashSet<string> usedCarrierSuffixes,
            AttributeReferences? cachedReferences = null,
            ImmutableHashSet<INamedTypeSymbol>? polymorphicBases = null,
            string? protocolScopeId = null)
        {
            var location = typeSymbol.Locations.FirstOrDefault() ?? Location.None;
            var attributeReferences = cachedReferences ?? new AttributeReferences(compilation);
            var cancellationToken = context.CancellationToken;

            // Construction declarations: a type carrying [GenericMessage(typeof(construction), ClassId)]
            // emits a registration class, with no declaration/carrier distinction.
            var constructionEntries = GenericConstruction.ParseConstructionEntries(typeSymbol, attributeReferences);
            if (constructionEntries.Count > 0)
            {
                if (GenericConstruction.ValidateConstructionEntries(typeSymbol, constructionEntries, attributeReferences, conflicts, context, location))
                {
                    GenericConstruction.EmitConstructionRegistration(typeSymbol, constructionEntries, context, usedCarrierSuffixes, protocolScopeId);
                }
            }

            // Pure carriers without the message attribute end here.
            if (!HasMessageAttribute(typeSymbol, attributeReferences))
            {
                return;
            }

            if (!IsPartial(typeSymbol))
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.MustBePartial, location, typeSymbol.Name));
                return;
            }

            if (typeSymbol.ContainingType != null && !IsNestedContainingTypesPartial(typeSymbol))
            {
                var (containingTypeLocation, containingTypeName) = DiagnosticLocations.ForContainingTypeRequiringPartial(typeSymbol, location);
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.NestedContainingTypesMustBePartial,
                    containingTypeLocation,
                    typeSymbol.Name,
                    containingTypeName));
                return;
            }

            if (!TypeMetadataValidator.TryValidateMessageIdRange(typeSymbol, attributeReferences, out string invalidAttributeName, out string invalidAttributeValue))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.MessageAttributeValueOutOfRange,
                    DiagnosticLocations.ForMessageIdArgument(typeSymbol, attributeReferences, cancellationToken),
                    typeSymbol.Name,
                    invalidAttributeName,
                    invalidAttributeValue));
                return;
            }

            if (!TypeMetadataValidator.TryValidateCategoryRange(typeSymbol, attributeReferences, out string invalidCategoryValue))
            {
                // Left unvalidated, the emitter masks with 0x0F and produces a **different wire MessageId** — if it
                // collides with another message of the same ID, assembly load fails on a module-initializer
                // registration conflict, and the error message does not point at the cause (KI-8).
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.MessageCategoryOutOfRange,
                    DiagnosticLocations.ForMessageCategoryArgument(typeSymbol, attributeReferences, cancellationToken),
                    typeSymbol.Name,
                    invalidCategoryValue));
                return;
            }

            if (!TypeMetadataValidator.TryValidateMessageAttributeConsistency(typeSymbol, attributeReferences, out string argumentMismatch))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.MessageArgumentMismatch,
                    DiagnosticLocations.ForMessageAttribute(typeSymbol, attributeReferences, cancellationToken),
                    typeSymbol.Name,
                    argumentMismatch));
                return;
            }

            var typeMeta = new TypeMetadata(typeSymbol, attributeReferences);

            if (!ValidateRootHierarchy(typeSymbol, typeMeta, attributeReferences, context, location))
            {
                return;
            }

            // Abstract group roots are inheritance-only, so no code is generated for them.
            if (typeMeta.IsGroupRootMessage && typeSymbol.IsAbstract)
            {
                return;
            }

            // If the [Message] hash assembles 0 in a Child position (probability 1/2^24), 0 is forbidden just like
            // for manual ids. No automatic rehash: it would corrupt the wire by changing existing IDs when a later
            // message is added — instead, guide the user to rename the type or switch to an explicit ID attribute.
            if (typeMeta.IsHashZeroGroupElement)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.GroupElementHashZero,
                    location,
                    typeSymbol.Name));
                return;
            }

            // C# 9 requires a module initializer method to be accessible at the module level. A message declared with
            // private/protected accessibility, or nested in such a type, makes the generated [ModuleInitializer] a
            // CS8814 error inside code the user cannot edit — reject with MSGPROT019 instead. Generic declarations keep
            // the carrier registration path (ADR-0003), so only non-generic declarations are affected.
            if (typeMeta.IsModuleInitializerBlockedByAccessibility)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.MessageTypeNotAccessibleAtModuleLevel,
                    location,
                    typeSymbol.Name));
                return;
            }

            // Message types must be instantiable via a parameterless constructor (rejects abstract classes, positional records and ref structs).
            if (!IsConstructibleMessageType(typeSymbol))
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.UnconstructibleMessageType, location, typeSymbol.Name));
                return;
            }

            // A user member whose name the generator also declares on the same partial is CS0102/CS0111 in generated
            // code — reject with MSGPROT020 rather than emitting a partial that cannot compile.
            if (GeneratedMemberNameCollisions.TryFindCollision(
                    typeSymbol,
                    typeMeta.CanUseModuleInitializer,
                    out ISymbol collidingMember,
                    out string generatedMemberName))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.MemberNameCollidesWithGeneratedMember,
                    collidingMember.Locations.FirstOrDefault() ?? location,
                    typeSymbol.Name,
                    collidingMember.Name,
                    generatedMemberName));
                return;
            }

            // Two messages assembling the same wire MessageId fail **assembly load** at module load with a
            // `_registeredMessageIds` registration conflict (TypeInitializationException) — reject here rather than
            // waiting for runtime, and name the peer type so the cause can be found (Known-Issues KI-31).
            uint wireMessageId = typeMeta.GetMessageId();
            if (conflicts.TryGetMessageIdPeers(wireMessageId, typeSymbol, out string messageIdPeers))
            {
                // [Message] hash ID collisions have a dedicated resolution path — rename or switch to an explicit
                // attribute — so a separate diagnostic guides the user.
                var descriptor = typeMeta.IsHashIdMessage
                    ? DiagnosticDescriptors.HashMessageIdCollision
                    : DiagnosticDescriptors.DuplicateWireMessageId;
                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor,
                    location,
                    typeSymbol.Name,
                    wireMessageId.ToString("X8"),
                    messageIdPeers));
                return;
            }

            // CollectionsMarshal capability split (Known-Issues KI-50): the type appeared in .NET 5 with AsSpan, but SetCount only
            // in .NET 8, while Core ships a net6.0 asset. One type-existence check handed net6.0/net7.0 consumers a read path calling
            // the absent SetCount — CS0117 in their build and no MSGPROT diagnostic. The two capabilities are now probed separately:
            // the write fast path needs AsSpan only, the read fast path needs SetCount (otherwise the indexer Add loop).
            var collectionsMarshalType = compilation.GetTypeByMetadataName("System.Runtime.InteropServices.CollectionsMarshal");
            bool hasAsSpan = collectionsMarshalType != null;
            bool hasSetCount = collectionsMarshalType?.GetMembers("SetCount").Length > 0;
            if (!MessageSerializeCodeEmitter.TryEmit(typeMeta, attributeReferences, hasAsSpan, hasSetCount, compilation.Assembly, out string? serializeCode, out var unsupportedMembers, conflicts, protocolScopeId))
            {
                foreach (var unsupported in unsupportedMembers)
                {
                    var descriptor = unsupported.Kind switch
                    {
                        UnsupportedMemberKind.NotAssignable => DiagnosticDescriptors.NotAssignableMember,
                        UnsupportedMemberKind.ZeroWireElement => DiagnosticDescriptors.ZeroWireElementType,
                        UnsupportedMemberKind.KeyNotOrdered => DiagnosticDescriptors.CollectionKeyNotOrdered,
                        UnsupportedMemberKind.VarIntNotSupported => DiagnosticDescriptors.VarIntTypeNotSupported,
                        _ => DiagnosticDescriptors.UnsupportedMemberType,
                    };
                    context.ReportDiagnostic(Diagnostic.Create(
                        descriptor,
                        unsupported.Location,
                        unsupported.TypeName,
                        unsupported.MemberOrTypeName));
                }
                return;
            }

            // Non-blocking warning — emitting only base fields can be a valid design, so the judgment is left to the consumer.
            ReportPolymorphicMembers(typeMeta, polymorphicBases, context);

            context.AddSource($"{GetGeneratedFileName(typeMeta.Symbol)}.g.cs", SourceText.From(serializeCode!, Encoding.UTF8));
        }

        /// <summary>
        /// The set of bases inherited by [Message] types **declared in this compilation**. Used as the grounds for
        /// auto-promoting [Message] bases to GroupRoot. Bases from referenced assemblies are excluded — their wire
        /// flags were already fixed in the declaring assembly, so reinterpreting them as Root in the consuming
        /// compilation would create cross-assembly flag mismatches (cross-assembly derivation is supported via
        /// loose root validation, which accepts any [Message] ancestor as a root).
        /// </summary>
        static ImmutableHashSet<INamedTypeSymbol> CollectMessageDescendantBases(Compilation compilation, ImmutableArray<INamedTypeSymbol> types)
        {
            var messageAttributeType = compilation.GetTypeByMetadataName(MetadataNames.MessageAttribute);
            if (messageAttributeType == null)
            {
                return ImmutableHashSet.Create<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            }

            var builder = ImmutableHashSet.CreateBuilder<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var typeSymbol in types)
            {
                if (typeSymbol.FindAttribute(messageAttributeType) == null)
                {
                    continue;
                }

                for (var baseType = typeSymbol.BaseType;
                     baseType != null && baseType.SpecialType != SpecialType.System_Object;
                     baseType = baseType.BaseType)
                {
                    // Only bases with source in this compilation — reference-assembly bases have empty DeclaringSyntaxReferences.
                    if (baseType.DeclaringSyntaxReferences.Length > 0)
                    {
                        builder.Add(baseType);
                    }
                }
            }

            return builder.ToImmutable();
        }

        /// <summary>
        /// The set of **concrete message types that have derived message types** in this compilation.
        /// Using such a type as a member's static type serializes by the declared type and silently drops derived members.
        /// Abstract bases are excluded — abstract message-typed members dispatch at runtime and the concrete element is
        /// written with its header, so nothing is lost (KI-24).
        /// </summary>
        static ImmutableHashSet<INamedTypeSymbol> CollectPolymorphicMessageBases(
            ImmutableArray<INamedTypeSymbol> types,
            AttributeReferences attributeReferences)
        {
            var builder = ImmutableHashSet.CreateBuilder<INamedTypeSymbol>(SymbolEqualityComparer.Default);

            foreach (var typeSymbol in types)
            {
                // The derived side must be a message to have a wire identity (MessageId) and be dispatchable.
                if (!HasMessageAttribute(typeSymbol, attributeReferences))
                {
                    continue;
                }

                for (var baseType = typeSymbol.BaseType;
                     baseType != null && baseType.SpecialType != SpecialType.System_Object;
                     baseType = baseType.BaseType)
                {
                    if (!baseType.IsAbstract && HasMessageAttribute(baseType, attributeReferences))
                    {
                        builder.Add(baseType);
                    }
                }
            }

            return builder.ToImmutable();
        }

        /// <summary>
        /// Reports <see cref="DiagnosticDescriptors.PolymorphicMemberSerializesByDeclaredType"/> warnings on wire
        /// members (inherited included) whose static type is a concrete message type with derived message types.
        /// Collection members are judged by their element type. Bases whose only derived types live in other
        /// assemblies are unknown to this compilation and therefore not reported.
        /// </summary>
        static void ReportPolymorphicMembers(
            TypeMetadata typeMeta,
            ImmutableHashSet<INamedTypeSymbol>? polymorphicBases,
            SourceProductionContext context)
        {
            if (polymorphicBases is null || polymorphicBases.IsEmpty)
            {
                return;
            }

            foreach (var member in TypeMetadata.GetWireMembers(typeMeta))
            {
                ITypeSymbol memberType = Graph.SerializationGraph.TryGetCollectionElementType(member.Type, out var elementType)
                    ? elementType
                    : member.Type;

                if (memberType is INamedTypeSymbol named && polymorphicBases.Contains(named))
                {
                    // The `?` (nullable annotation) is noise in a diagnostic sentence — "declare 'EventBase?' abstract" does not read.
                    string declaredType = named.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();

                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.PolymorphicMemberSerializesByDeclaredType,
                        member.Symbol.Locations.FirstOrDefault() ?? Location.None,
                        declaredType,
                        member.Name));
                }
            }
        }

        /// <summary>
        /// Checks the type is a concrete, non-ref type constructible via a parameterless constructor. Generated partials
        /// may call private constructors within the type.
        /// </summary>
        internal static bool IsConstructibleMessageType(INamedTypeSymbol typeSymbol)
        {
            if (typeSymbol.IsAbstract)
            {
                return false;
            }

            if (typeSymbol.TypeKind == TypeKind.Struct)
            {
                // A ref struct cannot implement the generated serialization interfaces or be used as a generic type
                // argument, so the generated partial cannot compile — reject with MSGPROT010.
                return !typeSymbol.IsRefLikeType;
            }

            return typeSymbol.InstanceConstructors.Any(constructor => constructor.Parameters.Length == 0);
        }

        internal static bool HasMessageAttribute(INamedTypeSymbol typeSymbol, AttributeReferences attributeReferences)
        {
            // [Message] is the only attribute of this kind on a declaration — AllowMultiple = false, so duplicate attachment is itself a compile error.
            return typeSymbol.ContainAttribute(attributeReferences.MessageAttributeType);
        }

        /// <summary>Whether any of the type's own declarations is partial. Used by the MSGPROT001 diagnostic and the conflict-detection gate (KI-31, KI-43).</summary>
        internal static bool IsPartial(INamedTypeSymbol typeSymbol)
        {
            return typeSymbol.DeclaringSyntaxReferences
                .Select(static reference => reference.GetSyntax())
                .Any(static syntax => syntax is TypeDeclarationSyntax declarationSyntax
                    && declarationSyntax.Modifiers.Any(static modifier => modifier.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.PartialKeyword)));
        }

        /// <summary>Whether all containing types of a nested declaration are partial. The MSGPROT002 diagnostic and the conflict-detection gate share this judgment (KI-43).</summary>
        internal static bool IsNestedContainingTypesPartial(INamedTypeSymbol typeSymbol)
        {
            var containingType = typeSymbol.ContainingType;
            while (containingType != null)
            {
                if (!IsPartial(containingType))
                {
                    return false;
                }

                containingType = containingType.ContainingType;
            }

            return true;
        }

        static string GetGeneratedFileName(INamedTypeSymbol typeSymbol)
        {
            // Hint names must be unique, including namespace + nesting + generic arity.
            // Using the simple name alone would collide same-named types from different namespaces, throwing
            // out of AddSource and losing the entire generated source for the compilation.
            var typeNames = new Stack<string>();
            for (var current = typeSymbol; current != null; current = current.ContainingType)
            {
                typeNames.Push(current.MetadataName);
            }

            string typeName = string.Join("+", typeNames); // nesting separator: avoids confusion with namespace dots (metadata convention '+')
            string prefix = typeSymbol.ContainingNamespace == null || typeSymbol.ContainingNamespace.IsGlobalNamespace
                ? string.Empty
                : typeSymbol.ContainingNamespace.ToDisplayString() + ".";

            return SanitizeHintName(prefix + typeName);
        }

        internal static string SanitizeHintName(string name)
        {
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                // Allow `+` on the whitelist (KI-40): identifiers can never contain `+`, so it is injective as a
                // nesting separator. Previously `+` was replaced with `_`, so `Ns.A+B` (nested) produced the same
                // hint name as a real `Ns.A_B` type; if both were messages, AddSource threw ArgumentException
                // (duplicate hint) as AD0001 and the compilation lost all of its generated source.
                bool allowed = char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-' || c == '(' || c == ')' || c == '`' || c == '+';
                sb.Append(allowed ? c : '_');
            }
            return sb.ToString();
        }

        /// <summary>Element messages must have a root in their inheritance hierarchy, and a root message's ancestors must not be roots (MSGPROT003/004).
        /// GenericConstruction's conflict-detection gate (KI-43) reuses this judgment.</summary>
        internal static bool ValidateRootHierarchy(INamedTypeSymbol typeSymbol, TypeMetadata typeMeta, AttributeReferences attributeReferences)
        {
            // Element messages must have a root in their inheritance hierarchy.
            if (typeMeta.IsGroupElementMessage)
            {
                bool hasRoot = false;
                var current = typeMeta;
                while (current != null)
                {
                    if (current.IsGroupRootMessage)
                    {
                        hasRoot = true;
                        break;
                    }
                    current = current.BaseTypeMetadata;
                }

                // A [Message] ancestor acts as the group's root itself — if that ancestor lives in a referenced
                // assembly, this compilation resolves it as Standalone (the declaring assembly fixes the wire
                // flags), but the loose check still satisfies the root requirement of cross-assembly derived elements.
                if (!hasRoot)
                {
                    for (var baseType = typeSymbol.BaseType;
                         baseType != null && baseType.SpecialType != SpecialType.System_Object;
                         baseType = baseType.BaseType)
                    {
                        if (baseType.FindAttribute(attributeReferences.MessageAttributeType) != null)
                        {
                            hasRoot = true;
                            break;
                        }
                    }
                }

                if (!hasRoot)
                {
                    return false;
                }
            }

            // A root message's ancestor cannot be a root — checked via the metadata chain so inferred roots are caught too.
            if (typeMeta.IsGroupRootMessage)
            {
                for (var baseMeta = typeMeta.BaseTypeMetadata; baseMeta != null; baseMeta = baseMeta.BaseTypeMetadata)
                {
                    if (baseMeta.IsGroupRootMessage)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        static bool ValidateRootHierarchy(
            INamedTypeSymbol typeSymbol,
            TypeMetadata typeMeta,
            AttributeReferences attributeReferences,
            SourceProductionContext context,
            Location location)
        {
            if (ValidateRootHierarchy(typeSymbol, typeMeta, attributeReferences))
            {
                return true;
            }

            if (typeMeta.IsGroupElementMessage)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.ElementMessageMustHaveRoot,
                    location,
                    typeSymbol.Name));
                return false;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.RootMessageCannotHaveRootParent,
                location,
                typeSymbol.Name));
            return false;
        }

        sealed class NamedTypeSymbolComparer : IEqualityComparer<INamedTypeSymbol>
        {
            public static readonly NamedTypeSymbolComparer Instance = new();

            public bool Equals(INamedTypeSymbol? x, INamedTypeSymbol? y)
            {
                return SymbolEqualityComparer.Default.Equals(x, y);
            }

            public int GetHashCode(INamedTypeSymbol obj)
            {
                return SymbolEqualityComparer.Default.GetHashCode(obj);
            }
        }
    }
}
