using MessageProtocol.CodeGenerator.Graph;
using MessageProtocol.CodeGenerator.Metadata;
using Microsoft.CodeAnalysis;

namespace MessageProtocol.CodeGenerator.Generate
{
    internal static partial class MessageSerializeCodeEmitter
    {
        /// <summary>Per-member serialize/deserialize code emitter.</summary>
        internal static partial class Member
        {
            public static string EmitSerialize(
                MemberMetadata member,
                string instanceExpression,
                string indent,
                SerializationGraph graph,
                EmitState state)
            {
                // EscapedName keeps keyword identifiers verbatim (`@event`) — the symbol name alone would be `event`.
                string memberAccess = $"{instanceExpression}.{member.EscapedName}";
                Location location = member.Symbol.Locations.FirstOrDefault() ?? Location.None;

                // [VarInt] replaces the fixed-width write for exactly one member (ADR-0011). Member-level, so a nested
                // struct's payload helper inherits the encoding of its own members without a second code path.
                if (member.UsesVarInt)
                {
                    if (!MemberMetadata.SupportsVarInt(member.Type))
                    {
                        state.ReportVarIntNotSupported(location, GetTypeDisplayName(member.Type), member.Name);
                        return string.Empty;
                    }

                    return $"{indent}{GetVarIntWriteStatement(member.Type, memberAccess)}\n";
                }

                return EmitSerializeValue(member.Type, memberAccess, indent, graph, state, location, member.Name);
            }

            public static string EmitDeserialize(
                MemberMetadata member,
                string instanceExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                bool isRootType)
            {
                // EscapedName keeps keyword identifiers verbatim (`@event`) — the symbol name alone would be `event`.
                string memberAccess = $"{instanceExpression}.{member.EscapedName}";
                Location location = member.Symbol.Locations.FirstOrDefault() ?? Location.None;

                if (!IsDeserializableMember(member, isRootType))
                {
                    state.ReportNotAssignable(location, GetTypeDisplayName(member.Type), member.Name);
                    return string.Empty;
                }

                if (member.UsesVarInt)
                {
                    if (!MemberMetadata.SupportsVarInt(member.Type))
                    {
                        state.ReportVarIntNotSupported(location, GetTypeDisplayName(member.Type), member.Name);
                        return string.Empty;
                    }

                    return $"{indent}{memberAccess} = {GetVarIntReadExpression(member.Type)};\n";
                }

                return EmitDeserializeValue(member.Type, memberAccess, indent, graph, state, location, member.Name);
            }

            /// <summary>
            /// Generated code assigns via `result.Member = …` — read-only, init-only, and readonly fields cannot be filled.
            /// The root type is assigned inside its own partial, so any access level is allowed; nested payloads must be
            /// at least internal, i.e. accessible from the root class.
            /// </summary>
            static bool IsDeserializableMember(MemberMetadata member, bool isRootType)
            {
                if (member.Symbol is IFieldSymbol field)
                {
                    if (field.IsConst || field.IsReadOnly)
                    {
                        return false;
                    }

                    return isRootType || IsAtLeastInternal(field.DeclaredAccessibility);
                }

                if (member.Symbol is IPropertySymbol property)
                {
                    var setter = property.SetMethod;
                    if (setter == null || setter.IsInitOnly)
                    {
                        return false;
                    }

                    return isRootType || IsAtLeastInternal(setter.DeclaredAccessibility);
                }

                return false;
            }

            static bool IsAtLeastInternal(Accessibility accessibility)
            {
                return accessibility == Accessibility.Public || accessibility == Accessibility.Internal;
            }

            static string EmitSerializeValue(
                ITypeSymbol typeSymbol,
                string valueExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                // 1) primitive / string / enum fast path
                if (TryEmitPrimitiveWrite(typeSymbol, valueExpression, indent, out string primitiveWrite))
                {
                    return primitiveWrite;
                }

                // 1.2) Nullable<T> value members (ADR-0012): 1-byte tag, then the underlying payload.
                if (SerializationGraph.TryGetNullableUnderlying(typeSymbol, out var nullableUnderlyingType))
                {
                    return EmitNullableWrite(nullableUnderlyingType, valueExpression, indent, graph, state, diagnosticLocation, memberDisplayName);
                }

                // 1.5) Type parameters: runtime message dispatch (only registered message types can appear as T).
                if (typeSymbol is ITypeParameterSymbol)
                {
                    return EmitRuntimeDispatchWrite(valueExpression, indent, state);
                }

                // 2) Arrays (one-dimensional only)
                if (typeSymbol is IArrayTypeSymbol arrayType)
                {
                    if (arrayType.Rank != 1)
                    {
                        return ReportUnsupported(typeSymbol, state, diagnosticLocation, memberDisplayName);
                    }

                    return EmitArrayWrite(arrayType, valueExpression, indent, graph, state, diagnosticLocation, memberDisplayName);
                }

                // 3) Dictionary<TKey,TValue> / HashSet<T> (ADR-0012): count prefix, entries in sorted key order.
                if (SerializationGraph.TryGetDictionaryTypes(typeSymbol, out var dictionaryKeyType, out var dictionaryValueType))
                {
                    return EmitDictionaryWrite(dictionaryKeyType, dictionaryValueType, valueExpression, indent, graph, state, diagnosticLocation, memberDisplayName);
                }

                if (SerializationGraph.TryGetSetElementType(typeSymbol, out var setElementType))
                {
                    return EmitSetWrite(setElementType, valueExpression, indent, graph, state, diagnosticLocation, memberDisplayName);
                }

                // 4) List<T> / IList<T>
                if (SerializationGraph.TryGetCollectionElementType(typeSymbol, out var collectionElementType)
                    && typeSymbol is INamedTypeSymbol listType
                    && listType.IsGenericType)
                {
                    return EmitListWrite(typeSymbol, collectionElementType, valueExpression, indent, graph, state, diagnosticLocation, memberDisplayName);
                }

                // 5) In-graph types (messages and nested objects alike)
                if (graph.TryGetSerializableObjectType(typeSymbol, out var inGraphModel))
                {
                    return EmitInGraphMessageWrite(inGraphModel, valueExpression, indent, state);
                }

                // 6) Message types outside the graph (other assemblies etc.) — delegate to static Serialize.
                //    Except abstract message types (e.g. abstract [Message(MessageKind.Parent)]) get no static
                //    Serialize/Deserialize emitted (MSGPROT010 family — not instantiable), so delegation code would
                //    break the consumer build with CS0117. Instead, runtime message dispatch writes the *concrete*
                //    element with its header — polymorphism is restored without losing derived members.
                if (graph.IsMessageType(typeSymbol))
                {
                    return typeSymbol.IsAbstract
                        ? EmitRuntimeDispatchWrite(valueExpression, indent, state)
                        : EmitOutOfGraphMessageWrite(typeSymbol, valueExpression, indent, state);
                }

                return ReportUnsupported(typeSymbol, state, diagnosticLocation, memberDisplayName);
            }

            static string EmitDeserializeValue(
                ITypeSymbol typeSymbol,
                string targetExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                if (TryEmitPrimitiveRead(typeSymbol, targetExpression, indent, out string primitiveRead))
                {
                    return primitiveRead;
                }

                if (SerializationGraph.TryGetNullableUnderlying(typeSymbol, out var nullableUnderlyingType))
                {
                    return EmitNullableRead(nullableUnderlyingType, targetExpression, indent, graph, state, diagnosticLocation, memberDisplayName);
                }

                if (typeSymbol is ITypeParameterSymbol)
                {
                    return EmitRuntimeDispatchRead(typeSymbol, targetExpression, indent, state);
                }

                if (typeSymbol is IArrayTypeSymbol arrayType)
                {
                    if (arrayType.Rank != 1)
                    {
                        return ReportUnsupported(typeSymbol, state, diagnosticLocation, memberDisplayName);
                    }

                    return EmitArrayRead(arrayType, targetExpression, indent, graph, state, diagnosticLocation, memberDisplayName);
                }

                if (SerializationGraph.TryGetDictionaryTypes(typeSymbol, out var dictionaryKeyType, out var dictionaryValueType))
                {
                    return EmitDictionaryRead(dictionaryKeyType, dictionaryValueType, targetExpression, indent, graph, state, diagnosticLocation, memberDisplayName);
                }

                if (SerializationGraph.TryGetSetElementType(typeSymbol, out var setElementType))
                {
                    return EmitSetRead(setElementType, targetExpression, indent, graph, state, diagnosticLocation, memberDisplayName);
                }

                if (SerializationGraph.TryGetCollectionElementType(typeSymbol, out var collectionElementType)
                    && typeSymbol is INamedTypeSymbol listType
                    && listType.IsGenericType)
                {
                    return EmitListRead(collectionElementType, targetExpression, indent, graph, state, diagnosticLocation, memberDisplayName);
                }

                if (graph.TryGetSerializableObjectType(typeSymbol, out var inGraphModel))
                {
                    return EmitInGraphMessageRead(inGraphModel, targetExpression, indent, state);
                }

                // Abstract message types have no generated static Deserialize, so delegation would raise CS0117 — for
                // the same reason as the write path, read via runtime dispatch and cast to the declared (abstract root)
                // type (the actual instance is a registered concrete element).
                if (graph.IsMessageType(typeSymbol))
                {
                    return typeSymbol.IsAbstract
                        ? EmitRuntimeDispatchRead(typeSymbol, targetExpression, indent, state)
                        : EmitOutOfGraphMessageRead(typeSymbol, targetExpression, indent, state);
                }

                return ReportUnsupported(typeSymbol, state, diagnosticLocation, memberDisplayName);
            }

            static string ReportUnsupported(
                ITypeSymbol typeSymbol,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                state.ReportUnsupported(diagnosticLocation, GetTypeDisplayName(typeSymbol), memberDisplayName);
                return string.Empty;
            }

            // A zero-wire element type makes the length guard (KI-17/KI-48) unable to bound anything: the true lower bound is
            // 0, so the frame is unreadable and clamping the bound to 1 rejected every legal frame instead (MSGPROT021).
            static string ReportZeroWireElement(
                ITypeSymbol typeSymbol,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                state.ReportZeroWireElement(diagnosticLocation, GetTypeDisplayName(typeSymbol), memberDisplayName);
                return string.Empty;
            }

            // ------- In-graph objects (reference tracking) -------
            //
            // The write/read skeletons of all three reference-tracking paths (in-graph, out-of-graph delegation,
            // runtime dispatch) share the same Null/BackReference/NewObject wire protocol. The two helpers below
            // emit the skeleton and guidance messages (KI-34 back-reference mismatch, KI-36 unknown tag) from a
            // single source of truth; callers pass only the per-path differences (registration order, null
            // representation, frame call statement, tag local name) — six hand-copied sites already showed sentence
            // order drift (in-graph registers the object first, the rest write the tag first) (structural audit
            // FINDING 1, 2026-09-08). Emitted bytes are identical to before (verified by golden comparison).

            static string EmitTrackedReferenceWrite(string valueExpression, int uid, string indent, string newObjectBody)
            {
                return $@"{indent}if ({valueExpression} is null)
{indent}{{
{indent}    writer.WriteByte((byte)MessageSerializer.ReferenceKind.Null);
{indent}}}
{indent}else if (context.TryGetObjectId({valueExpression}, out int __backId{uid}))
{indent}{{
{indent}    writer.WriteByte((byte)MessageSerializer.ReferenceKind.BackReference);
{indent}    writer.WriteInt32(__backId{uid});
{indent}}}
{indent}else
{indent}{{
{newObjectBody}{indent}}}
";
            }

            static string EmitTrackedReferenceRead(string tagLocalName, string typeName, string targetExpression, int uid, string indent, string nullAssignment, string newObjectBody)
            {
                return $@"{indent}{{
{indent}    byte {tagLocalName}{uid} = reader.ReadByte();
{indent}    if ({tagLocalName}{uid} == (byte)MessageSerializer.ReferenceKind.Null)
{indent}    {{
{indent}        {nullAssignment}
{indent}    }}
{indent}    else if ({tagLocalName}{uid} == (byte)MessageSerializer.ReferenceKind.BackReference)
{indent}    {{
{indent}        int __objId{uid} = reader.ReadInt32();
{indent}        var __back{uid} = context.GetObject(__objId{uid});
{indent}        if (!(__back{uid} is {typeName}))
{indent}        {{
{indent}            throw new System.IO.InvalidDataException($""Back-reference {{__objId{uid}}} resolved to '{{__back{uid}.GetType().FullName}}' but member '{targetExpression}' requires '{{typeof({typeName}).FullName}}'. The same instance was first recorded through a member with a less derived static type, so only its base members were written; declare the member as the concrete type or make the base abstract so the concrete element is dispatched at runtime (Known-Issues KI-34)."");
{indent}        }}
{indent}        {targetExpression} = ({typeName})__back{uid};
{indent}    }}
{indent}    else if ({tagLocalName}{uid} != (byte)MessageSerializer.ReferenceKind.NewObject)
{indent}    {{
{indent}        throw new System.IO.InvalidDataException($""Unknown reference kind {{{tagLocalName}{uid}}}; expected Null(0), NewObject(1) or BackReference(2). The payload is corrupt or from an incompatible protocol version."");
{indent}    }}
{indent}    else
{indent}    {{
{newObjectBody}{indent}    }}
{indent}}}
";
            }

            static string EmitInGraphMessageWrite(SerializableTypeModel model, string valueExpression, string indent, EmitState state)
            {
                if (!model.IsReferenceType)
                {
                    if (!model.RequiresNestingDepthGuard)
                    {
                        return $"{indent}{model.WritePayloadMethodName}(ref writer, {valueExpression}, ref context);\n";
                    }

                    // A struct cannot contain itself directly, but it can contain a collection of itself, so every element write
                    // re-enters this payload helper. The class path below is guarded by the NewObject branch; the value-type path
                    // needs its own pair on exactly those recursive structs (Known-Issues KI-14). Enter/Leave writes no bytes, so
                    // legal frames are unchanged, and a struct that cannot reach itself keeps the single call (no depth cost).
                    return $@"{indent}writer.EnterNestedObject();
{indent}{model.WritePayloadMethodName}(ref writer, {valueExpression}, ref context);
{indent}writer.LeaveNestedObject();
";
                }

                int uid = state.NextUniqueId();
                string newObjectBody = $@"{indent}    context.RegisterObject({valueExpression});
{indent}    writer.WriteByte((byte)MessageSerializer.ReferenceKind.NewObject);
{indent}    writer.EnterNestedObject();
{indent}    {model.WritePayloadMethodName}(ref writer, {valueExpression}, ref context);
{indent}    writer.LeaveNestedObject();
";
                return EmitTrackedReferenceWrite(valueExpression, uid, indent, newObjectBody);
            }

            static string EmitInGraphMessageRead(SerializableTypeModel model, string targetExpression, string indent, EmitState state)
            {
                if (!model.IsReferenceType)
                {
                    if (!model.RequiresNestingDepthGuard)
                    {
                        return $"{indent}{targetExpression} = {model.ReadPayloadMethodName}(ref reader, ref context);\n";
                    }

                    // Symmetric with the write side: without the pair, a hostile frame that nests a self-containing struct through
                    // its collection recurses until the stack overflows (uncatchable) instead of failing with InvalidDataException.
                    // As on the class path, the Leave is not wrapped in try/finally — an exception leaves the depth inflated, which
                    // fails in the safe direction (Known-Issues KI-14).
                    return $@"{indent}reader.EnterNestedObject();
{indent}{targetExpression} = {model.ReadPayloadMethodName}(ref reader, ref context);
{indent}reader.LeaveNestedObject();
";
                }

                int uid = state.NextUniqueId();
                string newObjectBody = $@"{indent}        reader.EnterNestedObject();
{indent}        var __tmp{uid} = {model.CreateInstanceMethodName}();
{indent}        context.RegisterNewObject(__tmp{uid});
{indent}        {model.PopulatePayloadMethodName}(ref reader, __tmp{uid}, ref context);
{indent}        reader.LeaveNestedObject();
{indent}        {targetExpression} = __tmp{uid};
";
                return EmitTrackedReferenceRead("__refKind", model.TypeName, targetExpression, uid, indent, $"{targetExpression} = null;", newObjectBody);
            }

            // ------- Out-of-graph messages (static Serialize/Deserialize delegation) -------

            static string EmitOutOfGraphMessageWrite(ITypeSymbol typeSymbol, string valueExpression, string indent, EmitState state)
            {
                string typeName = GetTypeDisplayName(typeSymbol);
                if (typeSymbol.IsReferenceType)
                {
                    int uid = state.NextUniqueId();
                    string newObjectBody = $@"{indent}    writer.WriteByte((byte)MessageSerializer.ReferenceKind.NewObject);
{indent}    context.RegisterObject({valueExpression});
{indent}    writer.EnterNestedObject();
{indent}    {typeName}.Serialize({valueExpression}, ref writer);
{indent}    writer.LeaveNestedObject();
";
                    return EmitTrackedReferenceWrite(valueExpression, uid, indent, newObjectBody);
                }

                return $"{indent}{typeName}.Serialize({valueExpression}, ref writer);\n";
            }

            static string EmitOutOfGraphMessageRead(ITypeSymbol typeSymbol, string targetExpression, string indent, EmitState state)
            {
                string typeName = GetTypeDisplayName(typeSymbol);
                int uid = state.NextUniqueId();
                if (typeSymbol.IsReferenceType)
                {
                    string newObjectBody = $@"{indent}        reader.EnterNestedObject();
{indent}        {targetExpression} = {typeName}.Deserialize(ref reader);
{indent}        reader.LeaveNestedObject();
{indent}        context.RegisterNewObject({targetExpression}!);
";
                    return EmitTrackedReferenceRead("__nk", typeName, targetExpression, uid, indent, $"{targetExpression} = null;", newObjectBody);
                }

                return $"{indent}{targetExpression} = {typeName}.Deserialize(ref reader);\n";
            }

            // ------- Runtime message dispatch (type parameters and abstract message members) -------

            /// <summary>
            /// Runtime type-dispatch write: writes the whole message (header included) via <c>SerializeToWriter</c>.
            /// Shared by type-parameter members and abstract message-typed members. Reuses the caller's
            /// SerializeContext object-id tracking — when the same instance appears twice, the second occurrence is
            /// written as a back-reference, restoring reference identity (audit ledger MEDIUM, 2026-09-05 pass, KI-9).
            /// Frame interiors still use their own context, so sharing across frame boundaries remains separate instances.
            /// </summary>
            static string EmitRuntimeDispatchWrite(string valueExpression, string indent, EmitState state)
            {
                int uid = state.NextUniqueId();
                string newObjectBody = $@"{indent}    writer.WriteByte((byte)MessageSerializer.ReferenceKind.NewObject);
{indent}    context.RegisterObject({valueExpression});
{indent}    MessageSerializer.SerializeToWriter({valueExpression}, ref writer);
";
                return EmitTrackedReferenceWrite(valueExpression, uid, indent, newObjectBody);
            }

            /// <summary>
            /// Runtime type-dispatch read: restores the registered concrete type from the header's MessageId and casts
            /// it to the declared type. Symmetric with the write path: dereferences back-references and registers the
            /// restored instance with the caller's context — the write registers before the frame and the read after
            /// it, but no external context registration happens in between, so the id order matches on both sides
            /// (KI-9 resolved).
            /// </summary>
            static string EmitRuntimeDispatchRead(ITypeSymbol typeSymbol, string targetExpression, string indent, EmitState state)
            {
                int uid = state.NextUniqueId();
                string typeName = GetTypeDisplayName(typeSymbol);
                // Do not blind-cast the dispatched object to the declared type (KI-41, found by the fuzzer 2026-09-08):
                // an untrusted header routing to a different registered type used to explode with an
                // InvalidCastException with no explanation — corrected with a guiding check of the same family as
                // the back-reference branch (KI-34).
                string newObjectBody = $@"{indent}        var __dispatched{uid} = MessageSerializer.DeserializeFromReader(ref reader);
{indent}        if (!(__dispatched{uid} is {typeName}))
{indent}        {{
{indent}            throw new System.IO.InvalidDataException($""Dispatched wire element resolved to '{{__dispatched{uid}.GetType().FullName}}' but member '{targetExpression}' requires '{{typeof({typeName}).FullName}}'. The payload is corrupt or from an incompatible peer."");
{indent}        }}
{indent}        {targetExpression} = ({typeName})__dispatched{uid};
{indent}        context.RegisterNewObject({targetExpression}!);
";
                return EmitTrackedReferenceRead("__pk", typeName, targetExpression, uid, indent, $"{targetExpression} = default;", newObjectBody);
            }

            // ------- Arrays -------
            //
            // Collection writes evaluate the member expression **exactly once** and snapshot it into a local
            // (`__arr`/`__coll`/`__list` → `__span`/`__count`); the null check uses the snapshot local too. Two
            // reasons (Known-Issues KI-26):
            //  (1) Consistency — taking the length prefix and the elements from different evaluations makes the frame
            //      contradict itself. On a computed property (`public IList<int> Codes => Build();`) the length comes
            //      from one collection and, if the second evaluation returns null, an NRE hits inside the else
            //      branch (TOCTOU).
            //  (2) Cost — the previous code ran the getter 2N+2 times: `Count` for the length prefix + `Count` in the
            //      loop condition (N+1) + indexer (N member accesses). This matches the contract the
            //      `CollectionsMarshal` path already had (snapshot as a span) — most visible on `List<T>`/`IList<T>`
            //      under Unity/netstandard2.1 where `CollectionsMarshal` is unavailable.

            static string EmitArrayWrite(
                IArrayTypeSymbol arrayType,
                string valueExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                var elementType = arrayType.ElementType;
                string elementTypeName = GetTypeDisplayName(elementType);
                int uid = state.NextUniqueId();

                if (IsBulkCopyable(elementType))
                {
                    return $@"{indent}var __arr{uid} = {valueExpression};
{indent}if (__arr{uid} is null)
{indent}{{
{indent}    writer.WriteInt32(-1);
{indent}}}
{indent}else
{indent}{{
{indent}    writer.WriteInt32(__arr{uid}.Length);
{indent}    if (__arr{uid}.Length > 0)
{indent}    {{
{indent}        writer.WriteBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes<{elementTypeName}>(__arr{uid}.AsSpan()));
{indent}    }}
{indent}}}
";
                }

                var itemName = $"__item{uid}";
                return $@"{indent}var __arr{uid} = {valueExpression};
{indent}if (__arr{uid} is null)
{indent}{{
{indent}    writer.WriteInt32(-1);
{indent}}}
{indent}else
{indent}{{
{indent}    int __count{uid} = __arr{uid}.Length;
{indent}    writer.WriteInt32(__count{uid});
{indent}    for (int __i{uid} = 0; __i{uid} < __count{uid}; __i{uid}++)
{indent}    {{
{indent}        var {itemName} = __arr{uid}[__i{uid}];
{EmitSerializeValue(elementType, itemName, indent + "        ", graph, state, diagnosticLocation, memberDisplayName)}{indent}    }}
{indent}}}
";
            }

            // Length prefixes are read through ReadCollectionLength(): -1 is null, any other negative value is corrupt
            // (KI-6 / RG-02), and a count above the reader's MaxCollectionLength is rejected before allocating
            // (MP-SEC-002 — the cap used to cover Dictionary/HashSet only). A one-byte element (byte/sbyte) reads through
            // ReadFrameBoundedCollectionLength instead: its allocation is already bounded by the remaining frame bytes, and
            // the cap there rejected legal multi-megabyte binary payloads (3.6.4 regression fix). The writer emits -1 or a
            // non-negative count, so legal frames are unaffected.
            static string EmitArrayRead(
                IArrayTypeSymbol arrayType,
                string targetExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                var elementType = arrayType.ElementType;
                string elementTypeName = GetTypeDisplayName(elementType);
                int uid = state.NextUniqueId();

                if (IsBulkCopyable(elementType))
                {
                    int size = GetBulkElementSize(elementType);
                    string lengthCall = IsFrameBoundedElement(elementType) ? "ReadFrameBoundedCollectionLength" : "ReadCollectionLength";
                    return $@"{indent}{{
{indent}    int __len{uid} = reader.{lengthCall}();
{indent}    if (__len{uid} == MessageProtocol.MessageWireFormat.NullSizedPayloadLength)
{indent}    {{
{indent}        {targetExpression} = null;
{indent}    }}
{indent}    else
{indent}    {{
{indent}        if ((long)__len{uid} * {size} > reader.Remaining) throw new System.IO.EndOfStreamException(""Collection length prefix exceeds the remaining buffer."");
{indent}        var __arr{uid} = new {elementTypeName}[__len{uid}];
{indent}        if (__len{uid} > 0)
{indent}        {{
{indent}            reader.ReadBytes(__len{uid} * {size}).CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes<{elementTypeName}>(__arr{uid}.AsSpan()));
{indent}        }}
{indent}        {targetExpression} = __arr{uid};
{indent}    }}
{indent}}}
";
                }

                var itemName = $"__item{uid}";
                int minSize = GetMinimumElementWireSize(elementType, graph);
                if (minSize == 0)
                {
                    return ReportZeroWireElement(elementType, state, diagnosticLocation, memberDisplayName);
                }

                // A jagged element is itself an array, so the outer array is created from the *innermost* element type with the
                // length on the outermost rank only (`int[][]` → `new int[len][]`); see GetArrayCreation (Known-Issues KI-49).
                string arrayCreation = GetArrayCreation(elementTypeName, elementType, $"__len{uid}");
                return $@"{indent}{{
{indent}    int __len{uid} = reader.ReadCollectionLength();
{indent}    if (__len{uid} == MessageProtocol.MessageWireFormat.NullSizedPayloadLength)
{indent}    {{
{indent}        {targetExpression} = null;
{indent}    }}
{indent}    else
{indent}    {{
{indent}        if ((long)__len{uid} * {minSize} > reader.Remaining) throw new System.IO.EndOfStreamException(""Collection length prefix exceeds the remaining buffer."");
{indent}        var __arr{uid} = {arrayCreation};
{indent}        for (int __i{uid} = 0; __i{uid} < __len{uid}; __i{uid}++)
{indent}        {{
{indent}            {elementTypeName} {itemName} = default({elementTypeName});
{EmitDeserializeValue(elementType, itemName, indent + "            ", graph, state, diagnosticLocation, memberDisplayName)}{indent}            __arr{uid}[__i{uid}] = {itemName};
{indent}        }}
{indent}        {targetExpression} = __arr{uid};
{indent}    }}
{indent}}}
";
            }

            /// <summary>
            /// Array creation expression for the read of an `elementType[]` member. C# accepts a length only on the **outermost**
            /// rank, so a jagged element must be built inner type first: `int[]` → `new int[len][]`, `int[][]` →
            /// `new int[len][][]`, `Payload[]` → `new Payload[len][]`. Keeping the element type name as-is emitted
            /// `new int[][len]` — CS0178 (wrong rank specifier) in the consumer build, with no MSGPROT diagnostic, while the
            /// write path and `List&lt;int[]&gt;` already worked (Known-Issues KI-49). One-dimensional elements keep `new T[len]`,
            /// so for every type that compiled before the emitted text is byte-identical.
            /// </summary>
            static string GetArrayCreation(string elementTypeName, ITypeSymbol elementType, string lengthExpression)
            {
                if (elementType is not IArrayTypeSymbol arrayElement)
                {
                    return $"new {elementTypeName}[{lengthExpression}]";
                }

                // Walk the element's own ranks: each level contributes one empty bracket group (`[]` for a jagged rank, `[,]`
                // for a rectangular one) after the length, and the type that is left at the end is the array's element type.
                string rankSuffix = string.Empty;
                var current = arrayElement;
                while (true)
                {
                    rankSuffix += "[" + new string(',', current.Rank - 1) + "]";
                    if (current.ElementType is not IArrayTypeSymbol nextArrayElement)
                    {
                        return $"new {GetTypeDisplayName(current.ElementType)}[{lengthExpression}]{rankSuffix}";
                    }

                    current = nextArrayElement;
                }
            }

            // ------- List<T> / IList<T> -------

            /// <summary>
            /// The `CollectionsMarshal.AsSpan` fast path is used only when the declared type is exactly List&lt;T&gt;
            /// (IList&lt;T&gt; members take the indexer loop) **and** the consumer profile has AsSpan. The write side needs AsSpan
            /// alone; SetCount is a read-side capability only (HasSetCount, .NET 8+).
            /// </summary>
            static bool UseCollectionsMarshalAsSpan(ITypeSymbol containerType, EmitState state)
            {
                return state.HasAsSpan
                    && containerType is INamedTypeSymbol namedContainer
                    && namedContainer.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.List<T>";
            }

            static string EmitListWrite(
                ITypeSymbol containerType,
                ITypeSymbol elementType,
                string valueExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                int uid = state.NextUniqueId();
                bool useCollectionsMarshal = UseCollectionsMarshalAsSpan(containerType, state);

                if (IsBulkCopyable(elementType))
                {
                    if (useCollectionsMarshal)
                    {
                        return $@"{indent}var __list{uid} = {valueExpression};
{indent}if (__list{uid} is null)
{indent}{{
{indent}    writer.WriteInt32(-1);
{indent}}}
{indent}else
{indent}{{
{indent}    var __span{uid} = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(__list{uid});
{indent}    writer.WriteInt32(__span{uid}.Length);
{indent}    if (__span{uid}.Length > 0)
{indent}    {{
{indent}        writer.WriteBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(__span{uid}));
{indent}    }}
{indent}}}
";
                    }

                    var bulkItemName = $"__item{uid}";
                    return $@"{indent}var __coll{uid} = {valueExpression};
{indent}if (__coll{uid} is null)
{indent}{{
{indent}    writer.WriteInt32(-1);
{indent}}}
{indent}else
{indent}{{
{indent}    int __count{uid} = __coll{uid}.Count;
{indent}    writer.WriteInt32(__count{uid});
{indent}    for (int __i{uid} = 0; __i{uid} < __count{uid}; __i{uid}++)
{indent}    {{
{indent}        var {bulkItemName} = __coll{uid}[__i{uid}];
{EmitSerializeValue(elementType, bulkItemName, indent + "        ", graph, state, diagnosticLocation, memberDisplayName)}{indent}    }}
{indent}}}
";
                }

                var itemName = $"__item{uid}";
                if (useCollectionsMarshal)
                {
                    return $@"{indent}var __list{uid} = {valueExpression};
{indent}if (__list{uid} is null)
{indent}{{
{indent}    writer.WriteInt32(-1);
{indent}}}
{indent}else
{indent}{{
{indent}    var __span{uid} = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(__list{uid});
{indent}    writer.WriteInt32(__span{uid}.Length);
{indent}    for (int __i{uid} = 0; __i{uid} < __span{uid}.Length; __i{uid}++)
{indent}    {{
{indent}        var {itemName} = __span{uid}[__i{uid}];
{EmitSerializeValue(elementType, itemName, indent + "        ", graph, state, diagnosticLocation, memberDisplayName)}{indent}    }}
{indent}}}
";
                }

                return $@"{indent}var __coll{uid} = {valueExpression};
{indent}if (__coll{uid} is null)
{indent}{{
{indent}    writer.WriteInt32(-1);
{indent}}}
{indent}else
{indent}{{
{indent}    int __count{uid} = __coll{uid}.Count;
{indent}    writer.WriteInt32(__count{uid});
{indent}    for (int __i{uid} = 0; __i{uid} < __count{uid}; __i{uid}++)
{indent}    {{
{indent}        var {itemName} = __coll{uid}[__i{uid}];
{EmitSerializeValue(elementType, itemName, indent + "        ", graph, state, diagnosticLocation, memberDisplayName)}{indent}    }}
{indent}}}
";
            }

            // Length prefixes are read through ReadCollectionLength(): -1 is null, any other negative value is corrupt
            // (KI-6 / RG-02), and a count above the reader's MaxCollectionLength is rejected before allocating
            // (MP-SEC-002 — the cap used to cover Dictionary/HashSet only). A one-byte element (byte/sbyte) reads through
            // ReadFrameBoundedCollectionLength instead (3.6.4), so a large binary payload is not capped at 1,000,000 elements.
            static string EmitListRead(
                ITypeSymbol elementType,
                string targetExpression,
                string indent,
                SerializationGraph graph,
                EmitState state,
                Location diagnosticLocation,
                string memberDisplayName)
            {
                string elementTypeName = GetTypeDisplayName(elementType);
                int uid = state.NextUniqueId();

                if (IsBulkCopyable(elementType))
                {
                    int size = GetBulkElementSize(elementType);
                    string readCall = IsFrameBoundedElement(elementType) ? "ReadFrameBoundedCollectionLength()" : "ReadCollectionLength()";
                    // SetCount is .NET 8+ while AsSpan (the write fast path) is .NET 5+, and the write/read halves are chosen
                    // independently: on a net6.0/net7.0 consumer the write keeps the span copy while the read follows the indexer
                    // Add loop below. Both visit the elements in the same order and the wire is little-endian on every supported
                    // runtime — the same assumption the CollectionsMarshal-free profile (Unity/netstandard2.1) already relies on to
                    // interoperate with the fast profile — so the frame stays byte-identical (Known-Issues KI-50).
                    if (state.HasSetCount)
                    {
                        return $@"{indent}{{
{indent}    int __c{uid} = reader.{readCall};
{indent}    if (__c{uid} == MessageProtocol.MessageWireFormat.NullSizedPayloadLength)
{indent}    {{
{indent}        {targetExpression} = null;
{indent}    }}
{indent}    else
{indent}    {{
{indent}        if ((long)__c{uid} * {size} > reader.Remaining) throw new System.IO.EndOfStreamException(""Collection length prefix exceeds the remaining buffer."");
{indent}        var __list{uid} = {targetExpression} as System.Collections.Generic.List<{elementTypeName}>;
{indent}        if (__list{uid} is null)
{indent}        {{
{indent}            __list{uid} = new System.Collections.Generic.List<{elementTypeName}>(__c{uid});
{indent}        }}
{indent}        else
{indent}        {{
{indent}            __list{uid}.Clear();
{indent}        }}
{indent}        if (__c{uid} > 0)
{indent}        {{
{indent}            System.Runtime.InteropServices.CollectionsMarshal.SetCount(__list{uid}, __c{uid});
{indent}            reader.ReadBytes(__c{uid} * {size}).CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(__list{uid})));
{indent}        }}
{indent}        {targetExpression} = __list{uid};
{indent}    }}
{indent}}}
";
                    }

                    var bulkItemName = $"__item{uid}";
                    return $@"{indent}{{
{indent}    int __c{uid} = reader.{readCall};
{indent}    if (__c{uid} == MessageProtocol.MessageWireFormat.NullSizedPayloadLength)
{indent}    {{
{indent}        {targetExpression} = null;
{indent}    }}
{indent}    else
{indent}    {{
{indent}        if ((long)__c{uid} * {size} > reader.Remaining) throw new System.IO.EndOfStreamException(""Collection length prefix exceeds the remaining buffer."");
{indent}        var __list{uid} = {targetExpression} as System.Collections.Generic.List<{elementTypeName}>;
{indent}        if (__list{uid} is null)
{indent}        {{
{indent}            __list{uid} = new System.Collections.Generic.List<{elementTypeName}>(__c{uid});
{indent}        }}
{indent}        else
{indent}        {{
{indent}            __list{uid}.Clear();
{indent}        }}
{indent}        for (int __i{uid} = 0; __i{uid} < __c{uid}; __i{uid}++)
{indent}        {{
{indent}            {elementTypeName} {bulkItemName} = default({elementTypeName});
{EmitDeserializeValue(elementType, bulkItemName, indent + "            ", graph, state, diagnosticLocation, memberDisplayName)}{indent}            __list{uid}.Add({bulkItemName});
{indent}        }}
{indent}        {targetExpression} = __list{uid};
{indent}    }}
{indent}}}
";
                }

                var itemName = $"__item{uid}";
                int minSize = GetMinimumElementWireSize(elementType, graph);
                if (minSize == 0)
                {
                    return ReportZeroWireElement(elementType, state, diagnosticLocation, memberDisplayName);
                }

                return $@"{indent}{{
{indent}    int __c{uid} = reader.ReadCollectionLength();
{indent}    if (__c{uid} == MessageProtocol.MessageWireFormat.NullSizedPayloadLength)
{indent}    {{
{indent}        {targetExpression} = null;
{indent}    }}
{indent}    else
{indent}    {{
{indent}        if ((long)__c{uid} * {minSize} > reader.Remaining) throw new System.IO.EndOfStreamException(""Collection length prefix exceeds the remaining buffer."");
{indent}        var __list{uid} = {targetExpression} as System.Collections.Generic.List<{elementTypeName}>;
{indent}        if (__list{uid} is null)
{indent}        {{
{indent}            __list{uid} = new System.Collections.Generic.List<{elementTypeName}>(__c{uid});
{indent}        }}
{indent}        else
{indent}        {{
{indent}            __list{uid}.Clear();
{indent}        }}
{indent}        for (int __i{uid} = 0; __i{uid} < __c{uid}; __i{uid}++)
{indent}        {{
{indent}            {elementTypeName} {itemName} = default({elementTypeName});
{EmitDeserializeValue(elementType, itemName, indent + "            ", graph, state, diagnosticLocation, memberDisplayName)}{indent}            __list{uid}.Add({itemName});
{indent}        }}
{indent}        {targetExpression} = __list{uid};
{indent}    }}
{indent}}}
";
            }

            // ------- Primitives / enum / string -------

            static bool TryEmitPrimitiveWrite(ITypeSymbol typeSymbol, string valueExpression, string indent, out string code)
            {
                if (typeSymbol.TypeKind == TypeKind.Enum && typeSymbol is INamedTypeSymbol enumType)
                {
                    var underlying = enumType.EnumUnderlyingType;
                    if (underlying != null && TryGetPrimitiveWriteCall(underlying, $"({GetTypeDisplayName(underlying)}){valueExpression}", out string call))
                    {
                        code = $"{indent}{call};\n";
                        return true;
                    }
                }

                if (TryGetPrimitiveWriteCall(typeSymbol, valueExpression, out string writeCall))
                {
                    code = $"{indent}{writeCall};\n";
                    return true;
                }

                code = string.Empty;
                return false;
            }

            /// <summary>
            /// Single source of truth for primitives — read expression, write call format, fixed wire size, and bulk
            /// copy size in one place. The previous four independent switches (read/write/fixed size/bulk size) had to
            /// be updated in four places per primitive, and a single mismatch was a wire-drift bug class where reads and
            /// writes silently disagreed (structural audit FINDING 2, 2026-09-08). String is variable length, so both
            /// fixed and bulk are -1; boolean (not packable) and decimal (representable as 20 bytes — unsafe, differing
            /// from the runtime's fixed 16-byte GetBits) have a fixed size only.
            /// </summary>
            static readonly System.Collections.Generic.Dictionary<SpecialType, (string Read, string WriteFormat, int FixedSize, int BulkSize)> PrimitiveWireTable =
                new System.Collections.Generic.Dictionary<SpecialType, (string, string, int, int)>
            {
                [SpecialType.System_Boolean]  = ("reader.ReadBoolean()",  "writer.WriteBoolean({0})",  1, -1),
                [SpecialType.System_Byte]     = ("reader.ReadByte()",     "writer.WriteByte({0})",     1,  1),
                [SpecialType.System_SByte]    = ("reader.ReadSByte()",    "writer.WriteSByte({0})",    1,  1),
                [SpecialType.System_Int16]    = ("reader.ReadInt16()",    "writer.WriteInt16({0})",    2,  2),
                [SpecialType.System_UInt16]   = ("reader.ReadUInt16()",   "writer.WriteUInt16({0})",   2,  2),
                [SpecialType.System_Char]     = ("reader.ReadChar()",     "writer.WriteChar({0})",     2,  2),
                [SpecialType.System_Int32]    = ("reader.ReadInt32()",    "writer.WriteInt32({0})",    4,  4),
                [SpecialType.System_UInt32]   = ("reader.ReadUInt32()",   "writer.WriteUInt32({0})",   4,  4),
                [SpecialType.System_Single]   = ("reader.ReadSingle()",   "writer.WriteSingle({0})",   4,  4),
                [SpecialType.System_Int64]    = ("reader.ReadInt64()",    "writer.WriteInt64({0})",    8,  8),
                [SpecialType.System_UInt64]   = ("reader.ReadUInt64()",   "writer.WriteUInt64({0})",   8,  8),
                [SpecialType.System_Double]   = ("reader.ReadDouble()",   "writer.WriteDouble({0})",   8,  8),
                [SpecialType.System_Decimal]  = ("reader.ReadDecimal()",  "writer.WriteDecimal({0})", 16, -1),
                [SpecialType.System_String]   = ("reader.ReadString()",   "writer.WriteString({0})",  -1, -1),
            };

            static bool TryGetPrimitiveWriteCall(ITypeSymbol typeSymbol, string expression, out string call)
            {
                if (PrimitiveWireTable.TryGetValue(typeSymbol.SpecialType, out var info))
                {
                    call = string.Format(info.WriteFormat, expression);
                    return true;
                }
                call = string.Empty;
                return false;
            }

            static bool TryEmitPrimitiveRead(ITypeSymbol typeSymbol, string targetExpression, string indent, out string code)
            {
                if (typeSymbol.TypeKind == TypeKind.Enum && typeSymbol is INamedTypeSymbol enumType)
                {
                    var underlying = enumType.EnumUnderlyingType;
                    if (underlying != null && TryGetPrimitiveReadExpression(underlying, out string underlyingRead))
                    {
                        code = $"{indent}{targetExpression} = ({GetTypeDisplayName(typeSymbol)})({underlyingRead});\n";
                        return true;
                    }
                }

                if (TryGetPrimitiveReadExpression(typeSymbol, out string readExpr))
                {
                    code = $"{indent}{targetExpression} = {readExpr};\n";
                    return true;
                }

                code = string.Empty;
                return false;
            }

            static bool TryGetPrimitiveReadExpression(ITypeSymbol typeSymbol, out string expression)
            {
                if (PrimitiveWireTable.TryGetValue(typeSymbol.SpecialType, out var info))
                {
                    expression = info.Read;
                    return true;
                }
                expression = string.Empty;
                return false;
            }

            /// <summary>Fixed-wire-size primitives (and enums). Used for the EnsureCapacity bulk sum.</summary>
            public static bool TryGetFixedPrimitiveWireSize(ITypeSymbol typeSymbol, out int size)
            {
                if (typeSymbol.TypeKind == TypeKind.Enum && typeSymbol is INamedTypeSymbol enumType)
                {
                    var underlying = enumType.EnumUnderlyingType;
                    if (underlying != null)
                    {
                        return TryGetFixedPrimitiveWireSize(underlying, out size);
                    }
                    size = 0;
                    return false;
                }

                if (PrimitiveWireTable.TryGetValue(typeSymbol.SpecialType, out var info) && info.FixedSize > 0)
                {
                    size = info.FixedSize;
                    return true;
                }
                size = 0;
                return false;
            }

            /// <summary>Whether the element type is a memory-block copy candidate (excludes boolean, string, and variable-size formats).</summary>
            static bool IsBulkCopyable(ITypeSymbol typeSymbol)
            {
                if (typeSymbol.TypeKind == TypeKind.Enum && typeSymbol is INamedTypeSymbol enumType)
                {
                    var underlying = enumType.EnumUnderlyingType;
                    return underlying != null && GetBulkElementSize(underlying) > 0;
                }
                return GetBulkElementSize(typeSymbol) > 0;
            }

            /// <summary>
            /// Whether the collection count is bounded by the frame itself, so the reader's count cap is skipped: an element of
            /// one fixed wire byte (<c>byte</c>/<c>sbyte</c>) makes the read allocation proportional to the frame bytes the
            /// receiver already holds. Only the two byte primitives qualify — a <c>byte</c>-backed enum is one wire byte too, but
            /// the exemption is about the element type alone, so enums keep the cap (MP-SEC-002 intent, 3.6.4).
            /// </summary>
            static bool IsFrameBoundedElement(ITypeSymbol typeSymbol) =>
                typeSymbol.SpecialType == SpecialType.System_Byte || typeSymbol.SpecialType == SpecialType.System_SByte;

            static int GetBulkElementSize(ITypeSymbol typeSymbol)
            {
                if (typeSymbol.TypeKind == TypeKind.Enum && typeSymbol is INamedTypeSymbol enumType && enumType.EnumUnderlyingType != null)
                {
                    return GetBulkElementSize(enumType.EnumUnderlyingType);
                }

                return PrimitiveWireTable.TryGetValue(typeSymbol.SpecialType, out var info) ? info.BulkSize : -1;
            }

            /// <summary>
            /// Lower bound of wire bytes one element occupies; the variable-size read paths multiply the length prefix by
            /// this before allocating (KI-17 family — decimal is 16 bytes but not bulk-copyable). MUST be a true lower
            /// bound: over-estimating would reject legal frames, so an unknown type reports 1.
            /// </summary>
            static int GetMinimumElementWireSize(
                ITypeSymbol typeSymbol,
                SerializationGraph graph,
                System.Collections.Generic.HashSet<ITypeSymbol>? inProgress = null,
                System.Collections.Generic.Dictionary<ITypeSymbol, int>? memo = null)
            {
                memo ??= new System.Collections.Generic.Dictionary<ITypeSymbol, int>(SymbolEqualityComparer.Default);

                // Memoized for the duration of one member's subtree: a diamond-shaped struct graph would otherwise re-walk
                // the same nodes once per branch. (The dictionary is per top-level call, not per compilation.)
                if (memo.TryGetValue(typeSymbol, out int cached))
                {
                    return cached;
                }

                int computed = ComputeMinimumElementWireSize(typeSymbol, graph, inProgress, memo);
                memo[typeSymbol] = computed;
                return computed;
            }

            static int ComputeMinimumElementWireSize(
                ITypeSymbol typeSymbol,
                SerializationGraph graph,
                System.Collections.Generic.HashSet<ITypeSymbol>? inProgress,
                System.Collections.Generic.Dictionary<ITypeSymbol, int> memo)
            {
                // 1) An enum occupies exactly its underlying primitive.
                if (typeSymbol.TypeKind == TypeKind.Enum && typeSymbol is INamedTypeSymbol enumType && enumType.EnumUnderlyingType != null)
                {
                    return GetMinimumElementWireSize(enumType.EnumUnderlyingType, graph, inProgress, memo);
                }

                // 2) Fixed-size primitives, including boolean (1) and decimal (16) — they lack bulk copy only because they
                //    are not memory-block copyable, not because they are variable length.
                if (PrimitiveWireTable.TryGetValue(typeSymbol.SpecialType, out var primitive) && primitive.FixedSize > 0)
                {
                    return primitive.FixedSize;
                }

                // 3) A string is an int32 length prefix plus UTF-8 bytes; the null encoding is the same int32 with -1.
                if (typeSymbol.SpecialType == SpecialType.System_String)
                {
                    return 4;
                }

                // 4) A nested collection costs its int32 length prefix; an empty or null collection is only the prefix.
                if (SerializationGraph.TryGetCollectionElementType(typeSymbol, out _))
                {
                    return 4;
                }

                // 4.2) Dictionary/HashSet (ADR-0012) are the same length-prefixed shape.
                if (SerializationGraph.TryGetDictionaryTypes(typeSymbol, out _, out _) ||
                    SerializationGraph.TryGetSetElementType(typeSymbol, out _))
                {
                    return 4;
                }

                // 4.5) T? (ADR-0012) is a 1-byte tag plus the underlying payload (which may itself be 0 bytes).
                if (SerializationGraph.TryGetNullableUnderlying(typeSymbol, out var nullableUnderlyingType))
                {
                    return 1 + GetMinimumElementWireSize(nullableUnderlyingType, graph, inProgress, memo);
                }

                // 5) In-graph payloads.
                if (graph.TryGetSerializableObjectType(typeSymbol, out var model))
                {
                    // Reference-type elements always start with a 1-byte reference tag (Null / NewObject / BackReference).
                    if (model.IsReferenceType)
                    {
                        return 1;
                    }

                    inProgress ??= new System.Collections.Generic.HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
                    if (!inProgress.Add(typeSymbol))
                    {
                        // A struct that reaches itself (through a collection of itself) contributes no finite lower bound
                        // for the recursive arm — dropping it keeps the total a true lower bound.
                        return 0;
                    }

                    int sum = 0;
                    foreach (var member in TypeMetadata.GetWireMembers(model.Metadata))
                    {
                        // A [VarInt] member can occupy a single byte, so its fixed width would over-estimate the bound and
                        // the callers reject legal frames with it (ADR-0011).
                        sum += member.UsesVarInt ? 1 : GetMinimumElementWireSize(member.Type, graph, inProgress, memo);
                    }

                    inProgress.Remove(typeSymbol);

                    // True lower bound: 0 for a struct with no wire bytes. The old Math.Max(1, sum) clamp over-estimated and
                    // rejected every legal frame of such a collection (MP-ARCH-001); the callers now reject that element
                    // type at generation time instead (MSGPROT021).
                    return sum;
                }

                // 6) Anything else: assume the smallest possible footprint instead of rejecting legal frames.
                return 1;
            }
        }
    }
}
