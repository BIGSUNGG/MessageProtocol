using Microsoft.CodeAnalysis;

namespace MessageProtocol.CodeGenerator.Generate
{
    /// <summary>Emit progress state: CollectionsMarshal capabilities, unsupported-member collection, generated local-name numbering.</summary>
    internal sealed class EmitState
    {
        readonly HashSet<string> _reportedKeys = new();
        int _uniqueId;

        public EmitState(bool hasAsSpan, bool hasSetCount, string? protocolScopeId = null)
        {
            HasAsSpan = hasAsSpan;
            HasSetCount = hasSetCount;
            ProtocolScopeId = protocolScopeId;
        }

        /// <summary>
        /// Protocol id this assembly declared through <c>[assembly: MessageProtocolScope]</c>, or <see langword="null"/> for the
        /// default scope. Generated registrations name their scope inline instead of relying on a scope-creating module
        /// initializer, because initializers within an assembly run in an unspecified order — a registration that ran first would
        /// silently land in the default scope (ADR-0013).
        /// </summary>
        public string? ProtocolScopeId { get; }

        /// <summary>
        /// Unique number for generated local names (`__item3`, `__coll1`, etc.). State is **per emit**, so the same
        /// input always gets the same numbers. When this was a process-global static counter, generated code depended
        /// on the compiler process's earlier compilation history and was nondeterministic (same input → different
        /// text), which kept breaking Roslyn's generated-output comparison — unrelated edits caused generated trees to
        /// be replaced and recompiled (Known-Issues KI-3). Each emit runs on a single thread per type, so no lock is
        /// needed (the reason the global counter needed `Interlocked` is gone entirely).
        /// </summary>
        public int NextUniqueId() => ++_uniqueId;

        /// <summary>
        /// `CollectionsMarshal.AsSpan` is available (.NET 5+, i.e. every profile that has the CollectionsMarshal type at all).
        /// Gates only the write fast path of `List&lt;T&gt;` members.
        /// </summary>
        public bool HasAsSpan { get; }

        /// <summary>
        /// `CollectionsMarshal.SetCount` is available — **.NET 8+ only**, three releases after AsSpan. The single type-existence
        /// check used to gate both halves, so a net6.0/net7.0 consumer (Core ships a net6.0 asset) was handed a read path calling
        /// the missing SetCount and its build failed with CS0117 while no MSGPROT diagnostic fired (Known-Issues KI-50).
        /// Without it the read takes the indexer Add loop, which visits the same elements in the same order — the wire is unchanged.
        /// </summary>
        public bool HasSetCount { get; }

        public List<UnsupportedMemberInfo> UnsupportedMembers { get; } = new();

        public void ReportUnsupported(Location location, string typeName, string memberOrTypeName)
        {
            Report(location, typeName, memberOrTypeName, UnsupportedMemberKind.UnsupportedType);
        }

        public void ReportNotAssignable(Location location, string typeName, string memberOrTypeName)
        {
            Report(location, typeName, memberOrTypeName, UnsupportedMemberKind.NotAssignable);
        }

        public void ReportZeroWireElement(Location location, string typeName, string memberOrTypeName)
        {
            Report(location, typeName, memberOrTypeName, UnsupportedMemberKind.ZeroWireElement);
        }

        public void ReportKeyNotOrdered(Location location, string typeName, string memberOrTypeName)
        {
            Report(location, typeName, memberOrTypeName, UnsupportedMemberKind.KeyNotOrdered);
        }

        public void ReportVarIntNotSupported(Location location, string typeName, string memberOrTypeName)
        {
            Report(location, typeName, memberOrTypeName, UnsupportedMemberKind.VarIntNotSupported);
        }

        void Report(Location location, string typeName, string memberOrTypeName, UnsupportedMemberKind kind)
        {
            // The dedup key includes the reason (kind) and location — it merges only double reports of the same member
            // under the same rule from the write and read emits. With a name+type-only key, a member that was both an
            // unsupported type (MSGPROT006) and not assignable (MSGPROT011) silently lost the second rule, and
            // same-named/same-typed members in different nested types lost the second location (audit ledger LOW, 2026-09-08).
            string key = kind + "\0" + memberOrTypeName + "\0" + typeName + "\0" + location.ToString();
            if (!_reportedKeys.Add(key))
            {
                return;
            }

            UnsupportedMembers.Add(new UnsupportedMemberInfo(location, typeName, memberOrTypeName, kind));
        }
    }

    /// <summary>Why a member is unsupported: the type itself, assignability (no setter), a zero-wire collection element, an unorderable collection key, or [VarInt] on the wrong type.</summary>
    internal enum UnsupportedMemberKind
    {
        UnsupportedType,
        NotAssignable,
        ZeroWireElement,
        KeyNotOrdered,
        VarIntNotSupported,
    }

    internal readonly struct UnsupportedMemberInfo
    {
        public UnsupportedMemberInfo(Location location, string typeName, string memberOrTypeName, UnsupportedMemberKind kind)
        {
            Location = location;
            TypeName = typeName;
            MemberOrTypeName = memberOrTypeName;
            Kind = kind;
        }

        public Location Location { get; }
        public string TypeName { get; }
        public string MemberOrTypeName { get; }
        public UnsupportedMemberKind Kind { get; }
    }
}
