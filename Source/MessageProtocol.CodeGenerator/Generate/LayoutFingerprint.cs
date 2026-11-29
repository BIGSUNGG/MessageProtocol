using MessageProtocol.CodeGenerator.Graph;
using MessageProtocol.CodeGenerator.Metadata;
using Microsoft.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace MessageProtocol.CodeGenerator.Generate
{
    /// <summary>
    /// Wire-layout fingerprint emitted as <c>public const string LayoutFingerprint</c> on every message type
    /// (ADR-0010). The value is the first 16 hex characters of SHA-256 over a canonical string, so a machine
    /// can compare two builds of the same message contract without shipping the source.
    /// <para>
    /// Canonical string: one section per type, sections separated by <c>#</c>. A section is
    /// <c>종류|타입:컬렉션형:제네릭인자;…</c> — the declaration kind, then every wire member in payload order
    /// (base chain first, declaration order within a type). A generic declaration's root section also carries
    /// <c>|constructions:1:Ns.Envelope&lt;int&gt;,2:…</c> — each construction registered against it with its ClassId —
    /// because the ClassId half of the runtime routing key is not a payload byte but is still a contract, and the
    /// pairing matters: swapping the ClassIds of two constructions leaves the set unchanged while rerouting frames
    /// (MP-ARCH-012). The construction type is shown, so renaming it also changes the fingerprint. The root type's section comes first,
    /// followed by each reachable nested type in ascending type-name order, so a nested member change also changes the
    /// root fingerprint (nested payload bytes belong to the root frame).
    /// </para>
    /// </summary>
    internal static class LayoutFingerprint
    {
        /// <summary>
        /// Display format for member types: no <c>global::</c>, no nullable reference annotation (the wire carries no
        /// nullability), keyword identifiers escaped. Stability matters more than readability here — the string is an
        /// input to a hash that must be identical across compilations of the same contract.
        /// </summary>
        internal static readonly SymbolDisplayFormat TypeFormat = new(
            globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
                                  SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

        public static string Compute(TypeMetadata rootType, SerializationGraph graph, ConstructionConflicts? conflicts = null)
        {
            var canonical = new StringBuilder();
            AppendSection(canonical, rootType, isRoot: true, conflicts);

            foreach (var model in graph.ReachableTypes)
            {
                if (ReferenceEquals(model.Metadata, rootType))
                {
                    continue;
                }

                AppendSection(canonical, model.Metadata, isRoot: false);
            }

            using (var sha256 = SHA256.Create())
            {
                byte[] hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(canonical.ToString()));
                var hex = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                {
                    hex.Append(hash[i].ToString("x2"));
                }

                return hex.ToString();
            }
        }

        /// <summary>
        /// Human-readable description of a message's root payload layout, emitted as <c>public const string WireLayout</c>
        /// and surfaced at runtime by <c>MessageCatalog.GetWireLayout(uint)</c> (ADR-0011). <see cref="Compute"/> answers
        /// "did the contract change?" with a hash; this answers "how are the integer members encoded?" in words, which is
        /// what an operator needs when two peers disagree about a version.
        /// <para>
        /// Members appear in wire order as <c>Name:Type</c>. An <c>int</c>/<c>uint</c>/<c>long</c>/<c>ulong</c> member gets a
        /// third token — <c>:varint</c> or <c>:fixed</c> — because that is the only place a per-member encoding choice exists.
        /// Nested payloads are not expanded: the fingerprint already covers them, and a nested member's own encoding
        /// decisions change the root fingerprint through the nested section.
        /// </para>
        /// </summary>
        public static string ComputeWireLayout(TypeMetadata rootType)
        {
            var members = TypeMetadata.GetWireMembers(rootType);
            var parts = new string[members.Count];
            for (int i = 0; i < parts.Length; i++)
            {
                MemberMetadata member = members[i];
                string typeName = member.Type.ToDisplayString(TypeFormat);
                if (member.UsesVarInt)
                {
                    parts[i] = $"{member.Name}:{typeName}:varint";
                }
                else if (MemberMetadata.SupportsVarInt(member.Type))
                {
                    parts[i] = $"{member.Name}:{typeName}:fixed";
                }
                else
                {
                    parts[i] = $"{member.Name}:{typeName}";
                }
            }

            return string.Join(";", parts);
        }

        static void AppendSection(StringBuilder sb, TypeMetadata typeMeta, bool isRoot, ConstructionConflicts? conflicts = null)
        {
            if (!isRoot)
            {
                // The type name identifies which nested section changed; the root section is self-identifying.
                sb.Append('#').Append(typeMeta.Symbol.ToDisplayString(TypeFormat)).Append('|');
            }

            sb.Append(TypeDeclarationKindHelper.GetDeclarationKeyword(typeMeta.DeclarationKind));

            var constructions = conflicts?.GetConstructions(typeMeta.Symbol);
            if (constructions != null && constructions.Count > 0)
            {
                // ClassId is the second half of the (MessageId, ClassId) routing key: renumbering a construction keeps
                // every payload byte identical yet stops the peer's frames from being delivered (MP-ARCH-008). The pair
                // carries the construction too, so a ClassId swap between two constructions is drift as well (MP-ARCH-012).
                sb.Append("|constructions:");
                for (int i = 0; i < constructions.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }
                    sb.Append(constructions[i].ClassId).Append(':');
                    sb.Append(constructions[i].Construction.ToDisplayString(TypeFormat));
                }
            }

            bool first = true;
            foreach (var member in TypeMetadata.GetWireMembers(typeMeta))
            {
                sb.Append(first ? '|' : ';');
                first = false;
                AppendMember(sb, member);
            }
        }

        static void AppendMember(StringBuilder sb, MemberMetadata member)
        {
            // The member name is deliberately absent: renaming a field or property does not change a single wire
            // byte, so it must not trip the drift gate (ADR-0010). Position, type and shape carry the layout.
            sb.Append(member.Type.ToDisplayString(TypeFormat)).Append(':');
            sb.Append(GetCollectionToken(member.Type)).Append(':');
            sb.Append(GetGenericArgumentsToken(member.Type));
            // The encoding choice is part of the contract: the same int member is 4 fixed bytes or 1–5 varint bytes, so a
            // peer that disagrees cannot parse the frame. Only opted-in members gain a token — every fingerprint written
            // before [VarInt] existed stays byte-identical (ADR-0011).
            if (member.UsesVarInt)
            {
                sb.Append(":varint");
            }
        }

        static string GetCollectionToken(ITypeSymbol typeSymbol)
        {
            if (typeSymbol is IArrayTypeSymbol)
            {
                return "array";
            }

            if (SerializationGraph.TryGetCollectionElementType(typeSymbol, out _) && typeSymbol is INamedTypeSymbol named)
            {
                return named.OriginalDefinition.Name == "IList" ? "IList" : "List";
            }

            // New in 3.4.0 (ADR-0012): the declared type is part of the shape, and these tokens cannot collide with a
            // pre-existing fingerprint because such members were unsupported (MSGPROT006) and never reach a fingerprint.
            if (typeSymbol is INamedTypeSymbol namedType && namedType.IsGenericType)
            {
                switch (namedType.OriginalDefinition.ToDisplayString())
                {
                    case "System.Collections.Generic.Dictionary<TKey, TValue>":
                        return "dictionary";
                    case "System.Collections.Generic.HashSet<T>":
                        return "set";
                    case "System.Nullable<T>":
                        return "nullable";
                }
            }

            return "none";
        }

        /// <summary>
        /// Generic arguments of the member type — for a collection, the element type's own arguments — joined with
        /// <c>+</c>. <c>-</c> when there is nothing generic to record.
        /// </summary>
        static string GetGenericArgumentsToken(ITypeSymbol typeSymbol)
        {
            if (SerializationGraph.TryGetCollectionElementType(typeSymbol, out ITypeSymbol elementType) &&
                elementType is INamedTypeSymbol genericElement)
            {
                return JoinTypeArguments(genericElement);
            }

            return typeSymbol is INamedTypeSymbol named ? JoinTypeArguments(named) : "-";
        }

        static string JoinTypeArguments(INamedTypeSymbol named)
        {
            if (!named.IsGenericType || named.TypeArguments.Length == 0)
            {
                return "-";
            }

            var parts = new string[named.TypeArguments.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = named.TypeArguments[i].ToDisplayString(TypeFormat);
            }

            return string.Join("+", parts);
        }
    }
}
