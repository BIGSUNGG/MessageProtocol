using MessageProtocol.CodeGenerator.Graph;
using MessageProtocol.CodeGenerator.Metadata;
using MessageProtocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text;

namespace MessageProtocol.CodeGenerator.Generate
{
    internal static partial class MessageSerializeCodeEmitter
    {
        /// <summary>Emitter for Serialize / Deserialize / ModuleInitializer / graph helper methods.</summary>
        internal static class Method
        {
            public static string EmitOnModuleInitialize(TypeMetadata typeMeta, string indent, IAssemblySymbol? consumerAssembly, SerializationGraph graph, EmitState state)
            {
                // Initialize is internal, so by default only same-assembly bases can be hideable targets — omit `new`
                // for out-of-assembly bases, except when the base assembly opens access via InternalsVisibleTo.
                string staticHidingModifier = GetStaticHidingModifier(typeMeta, isModuleInitializer: true, consumerAssembly);
                string typeName = typeMeta.Symbol.Name;
                bool hasId = typeMeta.IsStandaloneMessage || typeMeta.IsGroupMessage;
                // Default scope emits MessageSerializer.* exactly as before; a scoped assembly names its scope at the call site.
                string registrationTarget = RegistrationTarget(state.ProtocolScopeId);

                var sb = new StringBuilder();
                sb.AppendLine($@"
{indent}[ModuleInitializer]
{indent}internal {staticHidingModifier}static void Initialize()
{indent}{{");
                if (hasId)
                {
                    // Delegate + MessageId passed directly → skips SerializerCache reflection.
                    sb.AppendLine($@"{indent}    {registrationTarget}.RegisterHasIdMessage<{typeName}>({typeName}.Serialize, {typeName}.Deserialize, {typeName}.MessageId);");
                }
                else
                {
                    sb.AppendLine($@"{indent}    {registrationTarget}.RegisterNonIdMessage<{typeName}>({typeName}.Serialize, {typeName}.Deserialize);");
                }
                if (graph.RootType.IsReferenceType)
                {
                    // Same cache table, second entry: the reuse path (MessageSerializer.DeserializeInto) reads it back.
                    // Value-type roots need no entry — they cannot be reused, only replaced.
                    sb.AppendLine($@"{indent}    MessageSerializer.RegisterPopulate<{typeName}>({typeName}.__PopulatePayloadExisting_{graph.RootType.HelperSuffix});");
                }
                sb.AppendLine($@"{indent}}}");
                return sb.ToString();
            }

            /// <summary>
            /// Decomposes the 4-byte (big-endian) wire MessageId — the value EmitSerialize writes and EmitDeserialize
            /// verifies must come from the same decomposition. Decomposing in two places meant that an id-layout change
            /// fixed on one side only produced a self-contradicting bug: the reader rejects the bytes the writer writes
            /// (structural audit FINDING 5, 2026-09-08).
            /// </summary>
            static (byte Header, byte B1, byte B2, byte B3) DecomposeWireId(uint messageId)
            {
                return ((byte)(messageId >> 24), (byte)(messageId >> 16), (byte)(messageId >> 8), (byte)messageId);
            }

            public static string EmitSerialize(TypeMetadata typeMeta, string indent, SerializationGraph graph, EmitState state)
            {
                string registrationTarget = RegistrationTarget(state.ProtocolScopeId);
                var rootModel = graph.RootType;
                uint id = typeMeta.GetMessageId();
                var (headerByte, idB1, idB2, idB3) = DecomposeWireId(id);
                bool hasEmbeddedId = typeMeta.IsStandaloneMessage || typeMeta.IsGroupMessage;

                var sb = new StringBuilder();

                // Hot path: writer-based
                sb.AppendLine($@"public static void Serialize({typeMeta.DeclarationName} message, ref MessageBufferWriter writer)");
                sb.AppendLine($@"{indent}{{");
                if (rootModel.IsReferenceType)
                {
                    sb.AppendLine($@"{indent}    if (message is null) throw new ArgumentNullException(nameof(message));");
                }
                sb.AppendLine($@"{indent}    writer.WriteByte(0x{headerByte:X2});");
                if (hasEmbeddedId)
                {
                    sb.AppendLine($@"{indent}    writer.WriteByte(0x{idB1:X2});");
                    sb.AppendLine($@"{indent}    writer.WriteByte(0x{idB2:X2});");
                    sb.AppendLine($@"{indent}    writer.WriteByte(0x{idB3:X2});");
                }
                if (typeMeta.IsGenericWireMessage)
                {
                    // 3 bytes of construction class ID after the header — the class ID is looked up in the runtime registry of the scope this assembly registered into (throws when no construction is declared there).
                    sb.AppendLine($@"{indent}    uint __classId = {registrationTarget}.GetGenericClassId<{typeMeta.DeclarationName}>();");
                    string notRegisteredMessage = $"This generic construction is not registered for serialization; declare it with [GenericMessage(typeof({typeMeta.DeclarationName}), ClassId = n)] on the declaration or any carrier type, or call {registrationTarget}.RegisterGenericConstruction at startup.";
                    sb.AppendLine($@"{indent}    if (__classId == 0) throw new InvalidOperationException({SymbolDisplay.FormatLiteral(notRegisteredMessage, quote: true)});");
                    sb.AppendLine($@"{indent}    writer.WriteByte((byte)(__classId >> 16));");
                    sb.AppendLine($@"{indent}    writer.WriteByte((byte)(__classId >> 8));");
                    sb.AppendLine($@"{indent}    writer.WriteByte((byte)__classId);");
                }
                sb.AppendLine($@"{indent}    var __context = default(MessageSerializer.SerializeContext);");
                if (rootModel.IsReferenceType)
                {
                    sb.AppendLine($@"{indent}    __context.RegisterObject(message);");
                }
                sb.AppendLine($@"{indent}    {rootModel.WritePayloadMethodName}(ref writer, message, ref __context);");
                sb.AppendLine($@"{indent}}}");
                sb.AppendLine();

                // Compat: returns byte[]
                sb.AppendLine($@"{indent}public static byte[] Serialize({typeMeta.DeclarationName} message)");
                sb.AppendLine($@"{indent}{{");
                if (rootModel.IsReferenceType)
                {
                    sb.AppendLine($@"{indent}    if (message is null) throw new ArgumentNullException(nameof(message));");
                }
                sb.AppendLine($@"{indent}    var __writer = MessageBufferWriter.Create();");
                sb.AppendLine($@"{indent}    try");
                sb.AppendLine($@"{indent}    {{");
                sb.AppendLine($@"{indent}        Serialize(message, ref __writer);");
                sb.AppendLine($@"{indent}        return __writer.ToArray();");
                sb.AppendLine($@"{indent}    }}");
                sb.AppendLine($@"{indent}    finally");
                sb.AppendLine($@"{indent}    {{");
                sb.AppendLine($@"{indent}        __writer.Dispose();");
                sb.AppendLine($@"{indent}    }}");
                sb.AppendLine($@"{indent}}}");
                sb.AppendLine();

                // Streaming: same emitted body, caller-owned destination (F03). Delegates so the wire logic stays in one place.
                sb.AppendLine($@"{indent}public static void Serialize({typeMeta.DeclarationName} message, global::System.Buffers.IBufferWriter<byte> bufferWriter)");
                sb.AppendLine($@"{indent}{{");
                sb.AppendLine($@"{indent}    MessageSerializer.Serialize<{typeMeta.DeclarationName}>(message, bufferWriter);");
                sb.AppendLine($@"{indent}}}");

                return sb.ToString();
            }

            public static string EmitDeserialize(TypeMetadata typeMeta, string indent, SerializationGraph graph, EmitState state)
            {
                string registrationTarget = RegistrationTarget(state.ProtocolScopeId);
                var rootModel = graph.RootType;
                string staticHidingModifier = GetStaticHidingModifier(typeMeta);

                // Verification constants — the same 4 big-endian MessageId bytes EmitSerialize writes.
                // Feeding another type's bytes used to silently reinterpret the payload (defect KI-5); blocked at frame entry.
                uint expectedId = typeMeta.GetMessageId();
                var (expectedHeader, expectedB1, expectedB2, expectedB3) = DecomposeWireId(expectedId);
                string typeName = typeMeta.DeclarationName;

                var sb = new StringBuilder();

                // Header validation is emitted as its own helper so Deserialize and the reuse path (DeserializeInto) run
                // the identical rule: a rejected header must never reach an existing instance's members (F02).
                // Both names are reserved prefixes in GeneratedMemberNameCollisions (`__ReadPayloadHeader_` and
                // `__PopulatePayloadExisting_` are listed separately from their shorter siblings, which they do not
                // start with — MP-ARCH-015), so a user member of either name is MSGPROT020, not CS0102.
                string headerMethodName = $"__ReadPayloadHeader_{rootModel.HelperSuffix}";
                string populateExistingMethodName = $"__PopulatePayloadExisting_{rootModel.HelperSuffix}";

                // Hot path: reader-based
                sb.AppendLine($@"public {staticHidingModifier}static {typeMeta.DeclarationName} Deserialize(ref MessageBufferReader reader)");
                sb.AppendLine($@"{indent}{{");
                sb.AppendLine($@"{indent}    {headerMethodName}(ref reader);");
                sb.AppendLine($@"{indent}    var __context = default(MessageSerializer.DeserializeContext);");
                if (rootModel.IsReferenceType)
                {
                    sb.AppendLine($@"{indent}    var result = {rootModel.CreateInstanceMethodName}();");
                    sb.AppendLine($@"{indent}    __context.RegisterNewObject(result);");
                    sb.AppendLine($@"{indent}    {rootModel.PopulatePayloadMethodName}(ref reader, result, ref __context);");
                    sb.AppendLine($@"{indent}    return result;");
                }
                else
                {
                    sb.AppendLine($@"{indent}    return {rootModel.ReadPayloadMethodName}(ref reader, ref __context);");
                }
                sb.AppendLine($@"{indent}}}");
                sb.AppendLine();

                // Compat: takes byte[]
                sb.AppendLine($@"{indent}public {staticHidingModifier}static {typeMeta.DeclarationName} Deserialize(byte[] data)");
                sb.AppendLine($@"{indent}{{");
                sb.AppendLine($@"{indent}    if (data is null) throw new ArgumentNullException(nameof(data));");
                // Same entry contract as MessageSerializer.Deserialize<T>(byte[]): empty input is an argument error,
                // not a truncated-frame error. Without this the direct generated entry threw EndOfStreamException and
                // a server's exception classifier would mistake a caller bug for a bad peer frame.
                sb.AppendLine($@"{indent}    if (data.Length == 0) throw new ArgumentException(""Message data is empty."", nameof(data));");
                sb.AppendLine($@"{indent}    var __reader = new MessageBufferReader(data);");
                if (typeMeta.IsNonIdMessage)
                {
                    // A NonId frame carries no type identity (audit MP-SEC-001): with a shorter-typed payload the remaining bytes
                    // were silently dropped and the frame reinterpreted. The array IS the frame, so any remainder is a mismatch.
                    sb.AppendLine($@"{indent}    var __result = Deserialize(ref __reader);");
                    sb.AppendLine($@"{indent}    if (__reader.Position != data.Length)");
                    sb.AppendLine($@"{indent}    {{");
                    sb.AppendLine($@"{indent}        throw new System.IO.InvalidDataException($""NonId frame consumed {{__reader.Position}} of {{data.Length}} bytes; {{data.Length - __reader.Position}} trailing byte(s) remain but {typeName} does not use them. A NonId message has no type identity on the wire, so trailing bytes mean the frame was written by a different NonId type or is corrupt. Only frames of exactly the declared length are unambiguous (Known-Issues KI-5)."");");
                    sb.AppendLine($@"{indent}    }}");
                    sb.AppendLine($@"{indent}    return __result;");
                }
                else
                {
                    sb.AppendLine($@"{indent}    return Deserialize(ref __reader);");
                }
                sb.AppendLine($@"{indent}}}");
                sb.AppendLine();

                // Streaming: segmented frame input, same header/payload rules as the byte[] overload (F03).
                // `new` follows the base contract because this signature is identical in a generated base (CS0108 otherwise).
                sb.AppendLine($@"{indent}public {staticHidingModifier}static {typeMeta.DeclarationName} Deserialize(global::System.Buffers.ReadOnlySequence<byte> data)");
                sb.AppendLine($@"{indent}{{");
                sb.AppendLine($@"{indent}    return MessageSerializer.Deserialize<{typeMeta.DeclarationName}>(data);");
                sb.AppendLine($@"{indent}}}");

                // F02: the header rule as a shared helper, plus the populate-existing root path used by DeserializeInto.
                sb.AppendLine();
                sb.AppendLine($@"{indent}private static void {headerMethodName}(ref MessageBufferReader reader)");
                sb.AppendLine($@"{indent}{{");
                sb.AppendLine($@"{indent}    byte __headerByte = reader.ReadByte();");
                // The header rule calls the shared single source of truth — structurally making it impossible for an
                // inlined bit re-implementation to drift from the wire rule (audit ledger LOW, 2026-09-08). The branch
                // judges on the **frame byte (runtime)**: if untrusted bytes claim the NonId flag, the 4-byte read is
                // skipped and the bytes are rejected by the comparison below.
                sb.AppendLine($@"{indent}    if (MessageProtocol.MessageWireFormat.HasEmbeddedMessageId(__headerByte))");
                sb.AppendLine($@"{indent}    {{");
                sb.AppendLine($@"{indent}        byte __idB1 = reader.ReadByte();");
                sb.AppendLine($@"{indent}        byte __idB2 = reader.ReadByte();");
                sb.AppendLine($@"{indent}        byte __idB3 = reader.ReadByte();");
                sb.AppendLine($@"{indent}        if (__headerByte != 0x{expectedHeader:X2} || __idB1 != 0x{expectedB1:X2} || __idB2 != 0x{expectedB2:X2} || __idB3 != 0x{expectedB3:X2})");
                sb.AppendLine($@"{indent}        {{");
                sb.AppendLine($@"{indent}            throw new System.IO.InvalidDataException($""Wire header {{__headerByte:X2}} {{__idB1:X2}} {{__idB2:X2}} {{__idB3:X2}} does not match {typeName} (expected MessageId 0x{expectedId:X8}); the bytes belong to a different message type or are corrupt."");");
                sb.AppendLine($@"{indent}        }}");
                sb.AppendLine($@"{indent}    }}");
                sb.AppendLine($@"{indent}    else if (__headerByte != 0x{expectedHeader:X2})");
                sb.AppendLine($@"{indent}    {{");
                sb.AppendLine($@"{indent}        throw new System.IO.InvalidDataException($""Wire header {{__headerByte:X2}} does not match {typeName} (expected 0x{expectedHeader:X2}); the bytes belong to a different message type or are corrupt."");");
                sb.AppendLine($@"{indent}    }}");
                if (typeMeta.IsGenericWireMessage)
                {
                    // KI-5 stopped at the 4-byte MessageId: the 3 construction ClassId bytes were read and thrown away because
                    // "routing already used it". That holds only for the object-dispatch entry, which routed on (MessageId, ClassId);
                    // the direct generic entry (`Deserialize<Env<int>>(bytes)`) and a delegated read from outside the graph never
                    // route, so a frame of a *different* construction of the same declaration (same MessageId, different ClassId)
                    // was silently reinterpreted as this construction - the defect class KI-5 closed for message types.
                    // The ClassId is therefore verified against the construction registered for this closed type. An unregistered
                    // construction (0) keeps the previous behaviour, so no wire byte and no valid frame changes meaning.
                    sb.AppendLine($@"{indent}    byte __classIdB1 = reader.ReadByte();");
                    sb.AppendLine($@"{indent}    byte __classIdB2 = reader.ReadByte();");
                    sb.AppendLine($@"{indent}    byte __classIdB3 = reader.ReadByte();");
                    sb.AppendLine($@"{indent}    uint __classId = ((uint)__classIdB1 << 16) | ((uint)__classIdB2 << 8) | __classIdB3;");
                    sb.AppendLine($@"{indent}    uint __expectedClassId = {registrationTarget}.GetGenericClassId<{typeMeta.DeclarationName}>();");
                    sb.AppendLine($@"{indent}    if (__expectedClassId != 0 && __classId != __expectedClassId)");
                    sb.AppendLine($@"{indent}    {{");
                    sb.AppendLine($@"{indent}        throw new System.IO.InvalidDataException($""Wire construction ClassId 0x{{__classId:X6}} (bytes {{__classIdB1:X2}} {{__classIdB2:X2}} {{__classIdB3:X2}}) does not match the construction registered for {typeName} (expected ClassId 0x{{__expectedClassId:X6}}); the bytes belong to a different construction of the same generic declaration (same MessageId) or are corrupt."");");
                    sb.AppendLine($@"{indent}    }}");
                }
                sb.AppendLine($@"{indent}}}");
                if (rootModel.IsReferenceType)
                {
                    // Full overwrite is __PopulatePayload_'s existing contract: it assigns every member it reads, so a
                    // reused instance carries nothing over. TryDeserializeInto rejection is NOT a rollback (see the
                    // partial-application contract in Feature-Spec F12 / Public-API).
                    sb.AppendLine();
                    sb.AppendLine($@"{indent}private static void {populateExistingMethodName}(ref MessageBufferReader reader, {rootModel.TypeName} target)");
                    sb.AppendLine($@"{indent}{{");
                    sb.AppendLine($@"{indent}    {headerMethodName}(ref reader);");
                    sb.AppendLine($@"{indent}    var __context = default(MessageSerializer.DeserializeContext);");
                    sb.AppendLine($@"{indent}    __context.RegisterNewObject(target);");
                    sb.AppendLine($@"{indent}    {rootModel.PopulatePayloadMethodName}(ref reader, target, ref __context);");
                    sb.AppendLine($@"{indent}}}");
                }

                return sb.ToString();
            }

            public static string EmitHelperMethods(string indent, SerializationGraph graph, EmitState state)
            {
                var sb = new StringBuilder();
                sb.Append(EmitTypeMethods(graph.RootType, indent, graph, state));

                foreach (var typeModel in graph.ReachableTypes)
                {
                    if (ReferenceEquals(typeModel, graph.RootType))
                    {
                        continue;
                    }

                    sb.AppendLine();
                    sb.Append(EmitTypeMethods(typeModel, indent, graph, state));
                }

                return sb.ToString();
            }

            static string EmitTypeMethods(SerializableTypeModel typeModel, string indent, SerializationGraph graph, EmitState state)
            {
                bool isRootType = ReferenceEquals(typeModel, graph.RootType);
                return typeModel.IsReferenceType
                    ? EmitReferenceTypeMethods(typeModel, indent, graph, state, isRootType)
                    : EmitValueTypeMethods(typeModel, indent, graph, state, isRootType);
            }

            static string EmitReferenceTypeMethods(SerializableTypeModel typeModel, string indent, SerializationGraph graph, EmitState state, bool isRootType)
            {
                var sb = new StringBuilder();

                sb.AppendLine($@"private static {typeModel.TypeName} {typeModel.CreateInstanceMethodName}()");
                sb.AppendLine($@"{indent}{{");
                sb.AppendLine($@"{indent}    return new {typeModel.TypeName}();");
                sb.AppendLine($@"{indent}}}");
                sb.AppendLine();

                sb.AppendLine($@"{indent}private static void {typeModel.WritePayloadMethodName}(ref MessageBufferWriter writer, {typeModel.TypeName} message, ref MessageSerializer.SerializeContext context)");
                sb.AppendLine($@"{indent}{{");
                AppendWritePayloadBody(sb, typeModel, indent + "    ", graph, state);
                sb.AppendLine($@"{indent}}}");
                sb.AppendLine();

                sb.AppendLine($@"{indent}private static void {typeModel.PopulatePayloadMethodName}(ref MessageBufferReader reader, {typeModel.TypeName} result, ref MessageSerializer.DeserializeContext context)");
                sb.AppendLine($@"{indent}{{");
                foreach (var member in TypeMetadata.GetWireMembers(typeModel.Metadata))
                {
                    sb.Append(Member.EmitDeserialize(member, "result", indent + "    ", graph, state, isRootType));
                }
                sb.AppendLine($@"{indent}}}");

                return sb.ToString();
            }

            static string EmitValueTypeMethods(SerializableTypeModel typeModel, string indent, SerializationGraph graph, EmitState state, bool isRootType)
            {
                var sb = new StringBuilder();

                sb.AppendLine($@"private static void {typeModel.WritePayloadMethodName}(ref MessageBufferWriter writer, {typeModel.TypeName} message, ref MessageSerializer.SerializeContext context)");
                sb.AppendLine($@"{indent}{{");
                AppendWritePayloadBody(sb, typeModel, indent + "    ", graph, state);
                sb.AppendLine($@"{indent}}}");
                sb.AppendLine();

                sb.AppendLine($@"{indent}private static {typeModel.TypeName} {typeModel.ReadPayloadMethodName}(ref MessageBufferReader reader, ref MessageSerializer.DeserializeContext context)");
                sb.AppendLine($@"{indent}{{");
                sb.AppendLine($@"{indent}    var result = default({typeModel.TypeName});");
                foreach (var member in TypeMetadata.GetWireMembers(typeModel.Metadata))
                {
                    sb.Append(Member.EmitDeserialize(member, "result", indent + "    ", graph, state, isRootType));
                }
                sb.AppendLine($@"{indent}    return result;");
                sb.AppendLine($@"{indent}}}");

                return sb.ToString();
            }

            /// <summary>Sums fixed-size primitive stretches into a single EnsureCapacity call, then writes members in order.</summary>
            static void AppendWritePayloadBody(
                StringBuilder sb,
                SerializableTypeModel typeModel,
                string indent,
                SerializationGraph graph,
                EmitState state)
            {
                int fixedSize = 0;
                foreach (var member in TypeMetadata.GetWireMembers(typeModel.Metadata))
                {
                    if (Member.TryGetFixedPrimitiveWireSize(member.Type, out int size))
                    {
                        fixedSize += size;
                    }
                }

                if (fixedSize > 0)
                {
                    sb.AppendLine($@"{indent}writer.EnsureCapacity({fixedSize});");
                }

                foreach (var member in TypeMetadata.GetWireMembers(typeModel.Metadata))
                {
                    sb.Append(Member.EmitSerialize(member, "message", indent, graph, state));
                }
            }
        }
    }
}
