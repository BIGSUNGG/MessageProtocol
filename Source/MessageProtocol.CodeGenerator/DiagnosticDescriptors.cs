using Microsoft.CodeAnalysis;

namespace MessageProtocol.CodeGenerator
{
    internal static class DiagnosticDescriptors
    {
        const string Category = "MessageProtocol";

        public static readonly DiagnosticDescriptor MustBePartial = new(
            id: "MSGPROT001",
            title: "Message type must be partial",
            messageFormat: "The message type '{0}' must be partial — add the 'partial' modifier to the declaration so the generator can emit the serialization contract into it",

            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor NestedContainingTypesMustBePartial = new(
            id: "MSGPROT002",
            title: "Nested message type's containing type(s) must be partial",
            messageFormat: "The message type '{0}' is nested inside '{1}', which is not partial. Every containing type of a nested message must be partial so the generated declaration can merge into the same type",

            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor ElementMessageMustHaveRoot = new(
            id: "MSGPROT003",
            title: "Element message must have a root message",
            messageFormat: "The element message type '{0}' must have a root message in its inheritance hierarchy",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor RootMessageCannotHaveRootParent = new(
            id: "MSGPROT004",
            title: "Root message cannot have a root message as parent",
            messageFormat: "The root message type '{0}' cannot have a root message in its parent hierarchy",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor MessageAttributeValueOutOfRange = new(
            id: "MSGPROT005",
            title: "Message attribute value is out of range",
            messageFormat: "Type '{0}' has invalid value '{2}' in '{1}'. Allowed range is 0 to 16777215 (2^24 - 1).",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor UnsupportedMemberType = new(
            id: "MSGPROT006",
            title: "Unsupported member type",
            messageFormat: "Member '{1}' has unsupported type '{0}' for MessageProtocol serialization",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor InvalidGenericMessageDeclaration = new(
            id: "MSGPROT008",
            title: "Invalid GenericMessage declaration",
            messageFormat: "Type '{0}' has an invalid GenericMessage declaration: {1}",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor UnconstructibleMessageType = new(
            id: "MSGPROT010",
            title: "Message type must be constructible",
            // ref structs are included because a ref struct cannot implement the generated serialization interfaces or be
            // used as a generic type argument, so the generated partial cannot compile.
            messageFormat: "Message type '{0}' cannot be deserialized: it must be a concrete, non-ref type with a parameterless constructor (abstract types, positional records and ref structs are not supported)",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor NotAssignableMember = new(
            id: "MSGPROT011",
            title: "Message member must be assignable",
            messageFormat: "Member '{1}' (type '{0}') cannot be deserialized: it has no setter assignable from generated code (get-only, init-only and read-only members are not supported)",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor MessageCategoryOutOfRange = new(
            id: "MSGPROT013",
            title: "Message category value is out of range",
            messageFormat: "Type '{0}' has invalid MessageCategory value '{1}'. Allowed range is 0 to 15 — the header category is a single 4-bit nibble, so the value would otherwise be silently masked and change the wire MessageId.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor DuplicateWireMessageId = new(
            id: "MSGPROT014",
            title: "Duplicate wire MessageId",
            messageFormat: "Message type '{0}' composes wire MessageId 0x{1}, which is also composed by {2}. MessageIds must be unique per protocol because the header flags, category and 24-bit id value all contribute, and a duplicate makes registration fail at module load with a type initialization error.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor DuplicateGenericRuntimeKey = new(
            id: "MSGPROT015",
            title: "Duplicate generic construction runtime key",
            messageFormat: "Type '{0}' declares generic construction '{1}', whose runtime key (MessageId 0x{2}, ClassId {3}) is also declared by {4}. Generic constructions register under (MessageId, ClassId) at module load; a duplicate key makes registration fail with a type initialization error — use a different ClassId or a different MessageId value per generic declaration.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor PolymorphicMemberSerializesByDeclaredType = new(
            id: "MSGPROT012",
            title: "Message member serializes by declared type",
            messageFormat: "Member '{1}' is declared as '{0}', which has derived message type(s) in this compilation. Serialization writes only '{0}' members, so assigning a derived instance silently drops its extra members. Declare '{0}' abstract to write the concrete element via runtime dispatch, declare the member as the concrete element type, or send the whole message through MessageSerializer.Serialize(object).",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor HashMessageIdCollision = new(
            id: "MSGPROT016",
            title: "[Message] full-name hash MessageId collision",
            messageFormat: "Message type '{0}' composes wire MessageId 0x{1} from its full-name hash, which is also composed by {2}. Rename one of the types or assign it an explicit id ([Message(id: …)]) — the 24-bit hash space cannot be re-probed without breaking already-shipped message ids.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor GroupElementHashZero = new(
            id: "MSGPROT017",
            title: "[Message] group element hash resolved to 0",
            messageFormat: "The [Message] type '{0}' is a child message whose full-name hash is 0, which is reserved. Rename the type or assign an explicit id ([Message(MessageKind.Child, id: …)]) — child message ids cannot be 0.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor MessageArgumentMismatch = new(
            id: "MSGPROT018",
            title: "[Message] constructor arguments do not match the declared kind",
            messageFormat: "Type '{0}' has invalid [Message] usage: {1}",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor MessageTypeNotAccessibleAtModuleLevel = new(
            id: "MSGPROT019",
            title: "Message type must be accessible at the module level",
            messageFormat: "Message type '{0}' cannot be registered automatically: it (or one of its containing types) is declared private, protected or private protected, so the generated [ModuleInitializer] method would not be accessible at the module level (CS8814) and the generated partial would not compile. Declare the message type and its containing types public or internal, or register the type manually with MessageSerializer.RegisterType.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor MemberNameCollidesWithGeneratedMember = new(
            id: "MSGPROT020",
            title: "Message member name collides with a generated member",
            messageFormat: "Message type '{0}' declares member '{1}', which collides with the generated member '{2}' emitted into the same partial declaration (CS0102/CS0111 inside generated code). Rename the member — the generator emits MessageId, LayoutFingerprint, WireLayout, Initialize, Serialize, Deserialize and the __-prefixed payload helpers.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor ZeroWireElementType = new(
            id: "MSGPROT021",
            title: "Collection element type occupies zero wire bytes",
            messageFormat: "Collection member '{1}' has element type '{0}', which has no serialized members: every element occupies zero wire bytes, so the collection cannot be read back — the read guard degenerates to a no-op and every frame is rejected as truncated. Give the element type at least one serialized member, or remove the collection member.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor CollectionKeyNotOrdered = new(
            id: "MSGPROT022",
            title: "Dictionary/HashSet key type cannot be ordered deterministically",
            messageFormat: "Member '{1}' is a Dictionary/HashSet of '{0}', which does not implement IComparable (directly, or through System.IComparable<T>), so the generator cannot impose the deterministic ordering the wire format requires. Use a primitive, string, enum or comparable struct as the key/element type, or remove the collection member.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor VarIntTypeNotSupported = new(
            id: "MSGPROT023",
            title: "[VarInt] is only supported on int/uint/long/ulong members",
            messageFormat: "Member '{1}' of type '{0}' is marked [VarInt], but varint encoding is defined only for int, uint, long and ulong. Remove the attribute or change the member type.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor InvalidProtocolScopeId = new(
            id: "MSGPROT024",
            title: "Assembly protocol scope id must be a non-empty string constant",
            messageFormat: "[assembly: MessageProtocolScope(...)] on this assembly declares the protocol id '{0}', which is empty, whitespace or not a string constant. Generated registrations run in a module initializer, so an invalid id would throw while the assembly loads. Declare a non-empty protocol name, for example [assembly: MessageProtocolScope(\"billing\")].",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);
    }
}
