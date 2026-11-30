using MessageProtocol.CodeGenerator.Graph;
using MessageProtocol.CodeGenerator.Metadata;
using Microsoft.CodeAnalysis;

namespace MessageProtocol.CodeGenerator.Generate
{
    internal static partial class MessageSerializeCodeEmitter
    {
        /// <summary>
        /// 3.4.0 member types: <c>T?</c>, <c>Dictionary&lt;TKey,TValue&gt;</c> and <c>HashSet&lt;T&gt;</c> (ADR-0012).
        /// </summary>
        /// <remarks>
        /// Wire shapes:
        /// <list type="bullet">
        /// <item><c>T?</c> — one tag byte (0 = null, 1 = value) then the underlying payload.</item>
        /// <item><c>Dictionary&lt;K,V&gt;</c> — int32 count (-1 = null), then each key followed by its value, entries sorted ascending by key.</item>
        /// <item><c>HashSet&lt;T&gt;</c> — int32 count (-1 = null), then the elements sorted ascending.</item>
        /// </list>
        /// The sorted order is a contract, not an optimization: <c>Dictionary</c>/<c>HashSet</c> enumeration follows the hash
        /// bucket layout, which depends on insertion history and on the runtime (and on string hashing randomization per
        /// process). Two peers holding identical data would otherwise emit different bytes, so the frame-level tooling this
        /// library ships would report false drift on untouched data.
        /// <para>
        /// String keys/elements use <c>StringComparer.Ordinal</c>: <c>Comparer&lt;string&gt;.Default</c> is culture-sensitive, so
        /// the same data would sort differently on two machines with different cultures. Every other type uses
        /// <c>Comparer&lt;T&gt;.Default</c> — the type's own <c>IComparable</c>. That is culture-independent for numbers and
        /// enums; a user-defined struct's <c>CompareTo</c> may itself be culture-sensitive, so such a key type owes a
        /// culture-independent comparison if peers must agree.
        /// </para>
        /// <para>
        /// Two keys that compare equal (a user-defined <c>CompareTo</c> that collapses distinct values) have no defined
        /// order, so serialization fails fast with <see cref="System.InvalidOperationException"/> instead of producing bytes
        /// whose order depends on the hash layout. The generator rejects key types without <c>IComparable</c> up front
        /// (MSGPROT022).
        /// </para>
        /// </remarks>
        internal static partial class Member
        {
            /// <summary>Tag byte for a null <c>T?</c>.</summary>
            const int NullableNullTag = 0;

            /// <summary>Tag byte for a present <c>T?</c>.</summary>
            const int NullableValueTag = 1;

            static string EmitNullableWrite(
                ITypeSymbol underlyingType,
                string valueExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                int uid = state.NextUniqueId();
                // Snapshot the member expression once: a computed property would otherwise be evaluated for HasValue and
                // again for Value, and the two evaluations could disagree (KI-26, the same rule the collection paths follow).
                return $@"{indent}var __nullable{uid} = {valueExpression};
{indent}if (__nullable{uid}.HasValue)
{indent}{{
{indent}    writer.WriteByte({NullableValueTag});
{EmitSerializeValue(underlyingType, $"__nullable{uid}.Value", indent + "    ", graph, state, diagnosticLocation, memberDisplayName)}{indent}}}
{indent}else
{indent}{{
{indent}    writer.WriteByte({NullableNullTag});
{indent}}}
";
            }

            static string EmitNullableRead(
                ITypeSymbol underlyingType,
                string targetExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                string underlyingTypeName = GetTypeDisplayName(underlyingType);
                int uid = state.NextUniqueId();
                return $@"{indent}{{
{indent}    byte __tag{uid} = reader.ReadByte();
{indent}    if (__tag{uid} == {NullableNullTag})
{indent}    {{
{indent}        {targetExpression} = null;
{indent}    }}
{indent}    else if (__tag{uid} != {NullableValueTag})
{indent}    {{
{indent}        throw new System.IO.InvalidDataException(""Nullable tag "" + __tag{uid} + "" is not valid; expected 0 (null) or 1 (value). The payload is corrupt."");
{indent}    }}
{indent}    else
{indent}    {{
{indent}        {underlyingTypeName} __nullableValue{uid} = default({underlyingTypeName});
{EmitDeserializeValue(underlyingType, $"__nullableValue{uid}", indent + "        ", graph, state, diagnosticLocation, memberDisplayName)}{indent}        {targetExpression} = __nullableValue{uid};
{indent}    }}
{indent}}}
";
            }

            static string EmitDictionaryWrite(
                ITypeSymbol keyType,
                ITypeSymbol valueType,
                string valueExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                if (!SerializationGraph.IsOrderableKey(keyType))
                {
                    state.ReportKeyNotOrdered(diagnosticLocation, GetTypeDisplayName(keyType), memberDisplayName);
                    return string.Empty;
                }

                string keyTypeName = GetTypeDisplayName(keyType);
                string valueTypeName = GetTypeDisplayName(valueType);
                string comparerExpression = GetOrderComparerExpression(keyType);
                string tieMessage = GetDictionaryTieMessage(memberDisplayName);
                int uid = state.NextUniqueId();

                return $@"{indent}var __dict{uid} = {valueExpression};
{indent}if (__dict{uid} is null)
{indent}{{
{indent}    writer.WriteInt32(-1);
{indent}}}
{indent}else
{indent}{{
{indent}    int __count{uid} = __dict{uid}.Count;
{indent}    writer.WriteInt32(__count{uid});
{indent}    if (__count{uid} > 0)
{indent}    {{
{indent}        var __entries{uid} = new System.Collections.Generic.KeyValuePair<{keyTypeName}, {valueTypeName}>[__count{uid}];
{indent}        int __fill{uid} = 0;
{indent}        foreach (var __pair{uid} in __dict{uid})
{indent}        {{
{indent}            __entries{uid}[__fill{uid}++] = __pair{uid};
{indent}        }}
{indent}        var __cmp{uid} = {comparerExpression};
{indent}        System.Array.Sort(__entries{uid}, (__left, __right) => __cmp{uid}.Compare(__left.Key, __right.Key));
{indent}        for (int __k{uid} = 1; __k{uid} < __count{uid}; __k{uid}++)
{indent}        {{
{indent}            if (__cmp{uid}.Compare(__entries{uid}[__k{uid} - 1].Key, __entries{uid}[__k{uid}].Key) == 0)
{indent}            {{
{indent}                throw new System.InvalidOperationException(""{tieMessage}"");
{indent}            }}
{indent}        }}
{indent}        for (int __i{uid} = 0; __i{uid} < __count{uid}; __i{uid}++)
{indent}        {{
{indent}            var __entry{uid} = __entries{uid}[__i{uid}];
{EmitSerializeValue(keyType, $"__entry{uid}.Key", indent + "            ", graph, state, diagnosticLocation, memberDisplayName)}{EmitSerializeValue(valueType, $"__entry{uid}.Value", indent + "            ", graph, state, diagnosticLocation, memberDisplayName)}{indent}        }}
{indent}    }}
{indent}}}
";
            }

            static string EmitDictionaryRead(
                ITypeSymbol keyType,
                ITypeSymbol valueType,
                string targetExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                string keyTypeName = GetTypeDisplayName(keyType);
                string valueTypeName = GetTypeDisplayName(valueType);
                string comparerExpression = GetOrderComparerExpression(keyType);
                int minimumEntrySize = GetMinimumElementWireSize(keyType, graph) + GetMinimumElementWireSize(valueType, graph);
                if (minimumEntrySize == 0)
                {
                    // Zero-wire entries make the remaining-buffer guard a no-op, so a 4-byte frame could claim millions of
                    // entries and force the allocation — the same dead end MSGPROT021 rejects for arrays and List<T>.
                    state.ReportZeroWireElement(diagnosticLocation, $"{keyTypeName} key and {valueTypeName} value", memberDisplayName);
                    return string.Empty;
                }

                int uid = state.NextUniqueId();
                string keyNullCheck = GetDictionaryKeyNullCheck(keyType, uid, indent + "            ");
                // The writer sorts keys ascending and rejects comparer ties, so the wire order is a contract the reader can
                // verify without knowing the frame's producer (ADR-0012, MP-ARCH-016). One compare per entry; the check
                // rejects both a duplicate key (Compare == 0, which used to silently keep the last value) and a
                // non-ascending entry (Compare > 0) before anything is inserted.
                string keyOrderCheck =
                    $@"{indent}            if (__i{uid} > 0 && __cmp{uid}.Compare(__prevKey{uid}, __key{uid}) >= 0) throw new System.IO.InvalidDataException(""Dictionary keys are not in strictly ascending wire order. Duplicate or out-of-order keys cannot come from this writer, so the payload is corrupt or was not produced by MessageProtocol (ADR-0012)."");
{indent}            __prevKey{uid} = __key{uid};
";
                return $@"{indent}{{
{indent}    int __c{uid} = reader.ReadCollectionLength();
{indent}    if (__c{uid} == MessageProtocol.MessageWireFormat.NullSizedPayloadLength)
{indent}    {{
{indent}        {targetExpression} = null;
{indent}    }}
{indent}    else
{indent}    {{
{indent}        if ((long)__c{uid} * {minimumEntrySize} > reader.Remaining) throw new System.IO.EndOfStreamException(""Collection length prefix exceeds the remaining buffer."");
{indent}        var __dict{uid} = new System.Collections.Generic.Dictionary<{keyTypeName}, {valueTypeName}>(__c{uid});
{indent}        var __cmp{uid} = {comparerExpression};
{indent}        {keyTypeName} __prevKey{uid} = default({keyTypeName});
{indent}        for (int __i{uid} = 0; __i{uid} < __c{uid}; __i{uid}++)
{indent}        {{
{indent}            {keyTypeName} __key{uid} = default({keyTypeName});
{EmitDeserializeValue(keyType, $"__key{uid}", indent + "            ", graph, state, diagnosticLocation, memberDisplayName)}{keyNullCheck}{indent}            {valueTypeName} __value{uid} = default({valueTypeName});
{EmitDeserializeValue(valueType, $"__value{uid}", indent + "            ", graph, state, diagnosticLocation, memberDisplayName)}{keyOrderCheck}{indent}            __dict{uid}[__key{uid}] = __value{uid};
{indent}        }}
{indent}        {targetExpression} = __dict{uid};
{indent}    }}
{indent}}}
";
            }

            static string EmitSetWrite(
                ITypeSymbol elementType,
                string valueExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                if (!SerializationGraph.IsOrderableKey(elementType))
                {
                    state.ReportKeyNotOrdered(diagnosticLocation, GetTypeDisplayName(elementType), memberDisplayName);
                    return string.Empty;
                }

                string elementTypeName = GetTypeDisplayName(elementType);
                string comparerExpression = GetOrderComparerExpression(elementType);
                string tieMessage = GetSetTieMessage(memberDisplayName);
                int uid = state.NextUniqueId();

                return $@"{indent}var __set{uid} = {valueExpression};
{indent}if (__set{uid} is null)
{indent}{{
{indent}    writer.WriteInt32(-1);
{indent}}}
{indent}else
{indent}{{
{indent}    int __count{uid} = __set{uid}.Count;
{indent}    writer.WriteInt32(__count{uid});
{indent}    if (__count{uid} > 0)
{indent}    {{
{indent}        var __items{uid} = new {elementTypeName}[__count{uid}];
{indent}        __set{uid}.CopyTo(__items{uid}, 0);
{indent}        var __cmp{uid} = {comparerExpression};
{indent}        System.Array.Sort(__items{uid}, __cmp{uid});
{indent}        for (int __k{uid} = 1; __k{uid} < __count{uid}; __k{uid}++)
{indent}        {{
{indent}            if (__cmp{uid}.Compare(__items{uid}[__k{uid} - 1], __items{uid}[__k{uid}]) == 0)
{indent}            {{
{indent}                throw new System.InvalidOperationException(""{tieMessage}"");
{indent}            }}
{indent}        }}
{indent}        for (int __i{uid} = 0; __i{uid} < __count{uid}; __i{uid}++)
{indent}        {{
{indent}            var __item{uid} = __items{uid}[__i{uid}];
{EmitSerializeValue(elementType, $"__item{uid}", indent + "            ", graph, state, diagnosticLocation, memberDisplayName)}{indent}        }}
{indent}    }}
{indent}}}
";
            }

            static string EmitSetRead(
                ITypeSymbol elementType,
                string targetExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                string elementTypeName = GetTypeDisplayName(elementType);
                int minimumElementSize = GetMinimumElementWireSize(elementType, graph);
                if (minimumElementSize == 0)
                {
                    state.ReportZeroWireElement(diagnosticLocation, elementTypeName, memberDisplayName);
                    return string.Empty;
                }

                int uid = state.NextUniqueId();

                // The writer sorts elements ascending and rejects comparer ties, so the reader verifies the same contract
                // (ADR-0012, MP-ARCH-016): a duplicate element used to collapse silently through Add, an out-of-order
                // element is equally impossible from this writer.
                string elementOrderCheck =
                    $@"{indent}            if (__i{uid} > 0 && __cmp{uid}.Compare(__prevItem{uid}, __item{uid}) >= 0) throw new System.IO.InvalidDataException(""Set elements are not in strictly ascending wire order. Duplicate or out-of-order elements cannot come from this writer, so the payload is corrupt or was not produced by MessageProtocol (ADR-0012)."");
{indent}            __prevItem{uid} = __item{uid};
";
                string elementComparerExpression = GetOrderComparerExpression(elementType);

                return $@"{indent}{{
{indent}    int __c{uid} = reader.ReadCollectionLength();
{indent}    if (__c{uid} == MessageProtocol.MessageWireFormat.NullSizedPayloadLength)
{indent}    {{
{indent}        {targetExpression} = null;
{indent}    }}
{indent}    else
{indent}    {{
{indent}        if ((long)__c{uid} * {minimumElementSize} > reader.Remaining) throw new System.IO.EndOfStreamException(""Collection length prefix exceeds the remaining buffer."");
{indent}        var __set{uid} = new System.Collections.Generic.HashSet<{elementTypeName}>(__c{uid});
{indent}        var __cmp{uid} = {elementComparerExpression};
{indent}        {elementTypeName} __prevItem{uid} = default({elementTypeName});
{indent}        for (int __i{uid} = 0; __i{uid} < __c{uid}; __i{uid}++)
{indent}        {{
{indent}            {elementTypeName} __item{uid} = default({elementTypeName});
{EmitDeserializeValue(elementType, $"__item{uid}", indent + "            ", graph, state, diagnosticLocation, memberDisplayName)}{elementOrderCheck}{indent}            __set{uid}.Add(__item{uid});
{indent}        }}
{indent}        {targetExpression} = __set{uid};
{indent}    }}
{indent}}}
";
            }

            /// <summary>
            /// The comparer that defines the wire order of dictionary keys / set elements. Strings must use the ordinal
            /// comparer: the default string comparer is culture-sensitive, so the same entries would sort differently under
            /// two cultures and the frame would no longer be reproducible.
            /// </summary>
            static string GetOrderComparerExpression(ITypeSymbol elementType)
            {
                return elementType.SpecialType == SpecialType.System_String
                    ? "System.StringComparer.Ordinal"
                    : $"System.Collections.Generic.Comparer<{GetTypeDisplayName(elementType)}>.Default";
            }

            /// <summary>The write statement for a <c>[VarInt]</c> member (ADR-0011). Signed values are ZigZag-encoded by the writer.</summary>
            static string GetVarIntWriteStatement(ITypeSymbol typeSymbol, string valueExpression)
            {
                switch (typeSymbol.SpecialType)
                {
                    case SpecialType.System_Int32:
                        return $"writer.WriteVarInt({valueExpression});";
                    case SpecialType.System_UInt32:
                        return $"writer.WriteVarUInt({valueExpression});";
                    case SpecialType.System_Int64:
                        return $"writer.WriteVarLong({valueExpression});";
                    default:
                        return $"writer.WriteVarULong({valueExpression});";
                }
            }

            /// <summary>The read expression for a <c>[VarInt]</c> member — assigned to the member at the call site.</summary>
            static string GetVarIntReadExpression(ITypeSymbol typeSymbol)
            {
                switch (typeSymbol.SpecialType)
                {
                    case SpecialType.System_Int32:
                        return "reader.ReadVarInt()";
                    case SpecialType.System_UInt32:
                        return "reader.ReadVarUInt()";
                    case SpecialType.System_Int64:
                        return "reader.ReadVarLong()";
                    default:
                        return "reader.ReadVarULong()";
                }
            }

            static string GetDictionaryTieMessage(string memberDisplayName)
            {
                return $"Dictionary '{memberDisplayName}' has two keys that compare equal under the wire ordering comparer, so the entry order is not deterministic. Make distinct keys compare as distinct.";
            }

            static string GetSetTieMessage(string memberDisplayName)
            {
                return $"HashSet '{memberDisplayName}' has two elements that compare equal under the wire ordering comparer, so the element order is not deterministic. Make distinct elements compare as distinct.";
            }

            /// <summary>
            /// A null key would make the read side's indexer assignment throw ArgumentNullException (a programming-error
            /// exception type) out of payload data, so both null representations are rejected as corrupt wire content. The
            /// uid must match the enclosing read block's uid so the check reads the local that was just filled.
            /// </summary>
            static string GetDictionaryKeyNullCheck(ITypeSymbol keyType, int uid, string indent)
            {
                if (keyType.IsReferenceType)
                {
                    return $"{indent}if (__key{uid} is null) throw new System.IO.InvalidDataException(\"Dictionary key is null. The payload is corrupt.\");\n";
                }

                if (SerializationGraph.TryGetNullableUnderlying(keyType, out _))
                {
                    return $"{indent}if (!__key{uid}.HasValue) throw new System.IO.InvalidDataException(\"Dictionary key is null. The payload is corrupt.\");\n";
                }

                return string.Empty;
            }
        }
    }
}
