using MessageProtocol.CodeGenerator.Reference;
using Microsoft.CodeAnalysis;

namespace MessageProtocol.CodeGenerator.Metadata
{
    /// <summary>
    /// Detects user members that occupy a name the generator also declares on the same partial (MSGPROT020).
    /// The generator adds its members to the message's own partial, so a user field/property named <c>MessageId</c>
    /// is CS0102 and a user <c>Initialize()</c> is CS0111 — errors inside code the user cannot edit, with no
    /// MSGPROT diagnostic pointing at the declaration that caused them.
    /// </summary>
    /// <remarks>
    /// The reserved set mirrors what the emitter actually declares (<c>Generate/MessageSerializeCodeEmitter.Define.cs</c>
    /// and <c>…Method.cs</c>): <c>MessageId</c>, <c>LayoutFingerprint</c>, <c>WireLayout</c>, <c>Initialize</c> (only
    /// when a module initializer is emitted), <c>Serialize</c>/<c>Deserialize</c>, and the payload helpers
    /// <c>__WritePayload_…</c>, <c>__PopulatePayload_…</c>, <c>__PopulatePayloadExisting_…</c>, <c>__ReadPayloadHeader_…</c>,
    /// <c>__ReadPayload_…</c> and <c>__CreateInstance_…</c>. <c>WireLayout</c> is new in
    /// 3.4.0, so a user member of that name compiled in 3.3.x — a source-compat break recorded in ADR-0011.
    /// <c>Serialize</c>/<c>Deserialize</c> are only rejected when the user signature duplicates a generated overload,
    /// because any other shape is a legal overload.
    /// </remarks>
    internal static class GeneratedMemberNameCollisions
    {
        public const string MessageIdName = "MessageId";
        public const string LayoutFingerprintName = "LayoutFingerprint";
        public const string WireLayoutName = "WireLayout";
        public const string InitializeName = "Initialize";
        public const string SerializeName = "Serialize";
        public const string DeserializeName = "Deserialize";

        /// <summary>
        /// The exact payload-helper prefixes the emitter produces. Reserving only these keeps source compatibility:
        /// an unrelated user member such as <c>__version</c> never collides with generated code, so rejecting every
        /// <c>__</c>-prefixed name would break declarations that compiled before (review round 2 on the hardening diff).
        /// </summary>
        /// <remarks>
        /// Every emitted helper name starts with one of these prefixes, and a longer variant does not start with its
        /// shorter sibling: <c>__ReadPayloadHeader_X</c> is not a <c>__ReadPayload_</c> name and
        /// <c>__PopulatePayloadExisting_X</c> is not a <c>__PopulatePayload_</c> name, so both are listed explicitly
        /// (MP-ARCH-015).
        /// </remarks>
        public static readonly string[] HelperPrefixes =
        {
            "__WritePayload_",
            "__PopulatePayloadExisting_",
            "__PopulatePayload_",
            "__ReadPayloadHeader_",
            "__ReadPayload_",
            "__CreateInstance_",
        };

        /// <summary>Description of the reserved-name collision passed to MSGPROT020 when a helper name is used.</summary>
        const string HelperMemberDescription = "__WritePayload_…/__PopulatePayload_… (payload helpers)";

        static bool StartsWithHelperPrefix(string name)
        {
            foreach (string prefix in HelperPrefixes)
            {
                if (name.StartsWith(prefix, System.StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Finds the first declared member whose name collides with a generated member.
        /// <paramref name="emitsModuleInitializer"/> must be the type's auto-registration capability — <c>Initialize</c>
        /// is only generated when a module initializer is emitted (generic declarations never emit one).
        /// </summary>
        public static bool TryFindCollision(
            INamedTypeSymbol typeSymbol,
            bool emitsModuleInitializer,
            out ISymbol collidingMember,
            out string generatedMemberName)
        {
            foreach (var member in typeSymbol.GetMembers())
            {
                // Explicit interface implementations live in their own name slot (`void IFoo.Serialize()` cannot
                // collide with the generated `Serialize`), and their symbol name carries the interface prefix.
                if (member is IMethodSymbol { ExplicitInterfaceImplementations.Length: > 0 })
                {
                    continue;
                }

                string name = member.Name;

                // The emitted helper *prefixes* are reserved as a namespace (not matched against the exact helper
                // names of this graph): the per-type suffix depends on the reachable types, so an exact comparison would
                // either miss real collisions or require replicating the graph. A plain `__` name is not reserved, which
                // keeps user members such as `__version` compiling.
                if (StartsWithHelperPrefix(name))
                {
                    collidingMember = member;
                    generatedMemberName = HelperMemberDescription;
                    return true;
                }

                // MessageId is always emitted as a static property and Initialize as a parameterless static method:
                // any user member with that name is a duplicate definition, whatever its kind.
                if (name == MessageIdName || name == LayoutFingerprintName || name == WireLayoutName)
                {
                    collidingMember = member;
                    generatedMemberName = name;
                    return true;
                }

                if (emitsModuleInitializer && name == InitializeName && IsCollidingWithModuleInitializer(member))
                {
                    collidingMember = member;
                    generatedMemberName = InitializeName;
                    return true;
                }

                // Serialize/Deserialize: a non-method member (field/property/event/nested type) always collides, while a
                // method only collides when its parameter list duplicates a generated overload.
                if (name == SerializeName)
                {
                    bool collides = member is IMethodSymbol serializeMethod
                        ? CollidesWithGeneratedSerialize(serializeMethod, typeSymbol)
                        : true;
                    if (collides)
                    {
                        collidingMember = member;
                        generatedMemberName = SerializeName;
                        return true;
                    }
                }
                else if (name == DeserializeName)
                {
                    bool collides = member is IMethodSymbol deserializeMethod
                        ? CollidesWithGeneratedDeserialize(deserializeMethod)
                        : true;
                    if (collides)
                    {
                        collidingMember = member;
                        generatedMemberName = DeserializeName;
                        return true;
                    }
                }
            }

            collidingMember = null!;
            generatedMemberName = string.Empty;
            return false;
        }

        /// <summary>
        /// The generated method is <c>internal static void Initialize()</c>: a parameterless user method (static or
        /// instance) is CS0111, and any other member kind is CS0102. A method with parameters is a legal overload.
        /// </summary>
        static bool IsCollidingWithModuleInitializer(ISymbol member)
        {
            // Arity is part of a C# signature: `Initialize<T>()` is a legal overload of the generated `Initialize()`.
            return member is not IMethodSymbol method || (method.Arity == 0 && method.Parameters.Length == 0);
        }

        /// <summary>Generated overloads: <c>Serialize(T)</c> and <c>Serialize(T, ref MessageBufferWriter)</c>.</summary>
        static bool CollidesWithGeneratedSerialize(IMethodSymbol method, INamedTypeSymbol messageType)
        {
            var parameters = method.Parameters;

            // Arity is part of a C# signature, so `Serialize<T>(T message)` does not collide with `Serialize(T message)`.
            if (method.Arity != 0)
            {
                return false;
            }

            if (parameters.Length == 1)
            {
                // The generated overload takes the message by value, and C# only rejects overloads that differ solely in
                // ref-kind, so `Serialize(ref T message)` / `Serialize(in T message)` are legal overloads, not collisions.
                return parameters[0].RefKind == RefKind.None
                    && SymbolEqualityComparer.Default.Equals(parameters[0].Type, messageType);
            }

            return parameters.Length == 2
                && SymbolEqualityComparer.Default.Equals(parameters[0].Type, messageType)
                && parameters[1].RefKind == RefKind.Ref
                && IsNamedType(parameters[1].Type, MetadataNames.MessageBufferWriter);
        }

        /// <summary>Generated overloads: <c>Deserialize(ref MessageBufferReader)</c> and <c>Deserialize(byte[])</c>.</summary>
        static bool CollidesWithGeneratedDeserialize(IMethodSymbol method)
        {
            var parameters = method.Parameters;
            if (method.Arity != 0)
            {
                return false;
            }

            if (parameters.Length != 1)
            {
                return false;
            }

            // The generated overload is `Deserialize(ref MessageBufferReader)`. `ref`, `in` and `out` cannot be overloaded
            // against one another (CS0663), so every by-ref kind collides there — a single `RefKind.Ref` test would let
            // `Deserialize(in MessageBufferReader)` through to a compile error inside generated code.
            if ((parameters[0].RefKind == RefKind.Ref
                 || parameters[0].RefKind == RefKind.In
                 || parameters[0].RefKind == RefKind.Out)
                && IsNamedType(parameters[0].Type, MetadataNames.MessageBufferReader))
            {
                return true;
            }

            // byte[] is compared structurally: an array of anything else (byte[][], byte?[]) occupies the same
            // parameter position with a different signature and is a legal overload.
            return parameters[0].RefKind == RefKind.None
                && parameters[0].Type is IArrayTypeSymbol arrayType
                && arrayType.Rank == 1
                && arrayType.ElementType.SpecialType == SpecialType.System_Byte;
        }

        /// <summary>Compares by fully qualified display name — a mismatch simply means "not a collision" (conservative).</summary>
        static bool IsNamedType(ITypeSymbol typeSymbol, string metadataName)
        {
            return typeSymbol is INamedTypeSymbol namedType
                && !namedType.IsGenericType
                && namedType.ToDisplayString() == metadataName;
        }
    }
}
