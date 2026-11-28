using System.Reflection;
using MessageProtocol.Serialize;

namespace MessageProtocol
{
    /// <summary>
    /// Read-only view over the message registrations the serializer already holds. There is no second registry:
    /// every answer comes from <c>MessageSerializer</c>'s registration tables, so the catalog can never disagree
    /// with dispatch.
    /// </summary>
    public static class MessageCatalog
    {
        const string FingerprintFieldName = "LayoutFingerprint";

        /// <summary>
        /// All id-bearing registered messages, sorted by <see cref="MessageContract.MessageId"/> ascending.
        /// NonId messages are excluded: they have no MessageId on the wire and therefore no catalog key.
        /// </summary>
        public static IReadOnlyList<MessageContract> Snapshot()
        {
            var contracts = new List<MessageContract>(MessageSerializer.RegisteredMessageIdCount);
            foreach (var registration in DeclaredRegistrations())
            {
                contracts.Add(CreateContract(registration.Key, registration.Value));
            }

            contracts.Sort(static (left, right) => left.MessageId.CompareTo(right.MessageId));
            return contracts;
        }

        /// <summary>
        /// Whether a message with this wire MessageId is registered <em>as a declared contract</em>.
        /// </summary>
        public static bool Contains(uint messageId)
        {
            return GetTypeName(messageId) is not null;
        }

        /// <summary>The registered CLR type name for a wire MessageId, or null when it is not a declared contract.</summary>
        public static string? GetTypeName(uint messageId)
        {
            return MessageSerializer.TryGetRegisteredType(messageId, out Type? type) && ReadLayoutFingerprint(type) is not null
                ? type.FullName
                : null;
        }

        /// <summary>
        /// Compares this process's catalog against an expected snapshot (typically the peer's or the checked-in one)
        /// and returns one human-readable line per difference — missing ids, unexpected ids, and every changed field.
        /// Ordered by MessageId, then by description. An empty list means the contracts match.
        /// <para>Mismatches never throw: this is the runtime handshake building block, not an assertion.</para>
        /// </summary>
        public static IReadOnlyList<string> Verify(IEnumerable<MessageContract> expected)
        {
            if (expected is null) throw new ArgumentNullException(nameof(expected));

            var expectedById = new Dictionary<uint, MessageContract>();
            foreach (var contract in expected)
            {
                expectedById[contract.MessageId] = contract;
            }

            var differences = new List<string>();
            foreach (var contract in expectedById.Values)
            {
                if (!MessageSerializer.TryGetRegisteredType(contract.MessageId, out Type? actualType))
                {
                    differences.Add(
                        $"MessageId 0x{contract.MessageId:X8} ({contract.TypeName}) is in the expected snapshot but is not registered in this process.");
                    continue;
                }

                MessageContract actual = CreateContract(contract.MessageId, actualType);
                AppendFieldDifference(differences, contract.MessageId, nameof(MessageContract.ClassId), contract.ClassId, actual.ClassId);
                AppendFieldDifference(differences, contract.MessageId, nameof(MessageContract.Kind), contract.Kind, actual.Kind);
                AppendFieldDifference(differences, contract.MessageId, nameof(MessageContract.Category), contract.Category, actual.Category);
                AppendFieldDifference(differences, contract.MessageId, nameof(MessageContract.TypeName), contract.TypeName, actual.TypeName);
                AppendFieldDifference(differences, contract.MessageId, nameof(MessageContract.LayoutFingerprint), contract.LayoutFingerprint, actual.LayoutFingerprint);
            }

            foreach (var registration in DeclaredRegistrations())
            {
                if (!expectedById.ContainsKey(registration.Key))
                {
                    differences.Add(
                        $"MessageId 0x{registration.Key:X8} ({registration.Value.FullName}) is registered in this process but is missing from the expected snapshot.");
                }
            }

            differences.Sort(StringComparer.Ordinal);
            return differences;
        }

        static void AppendFieldDifference<TValue>(List<string> differences, uint messageId, string fieldName, TValue expected, TValue actual)
        {
            if (EqualityComparer<TValue>.Default.Equals(expected, actual))
            {
                return;
            }

            differences.Add(
                $"MessageId 0x{messageId:X8} {fieldName} expected '{expected}' but was '{actual}'.");
        }

        /// <summary>
        /// The declared contracts: id-bearing registrations whose type carries the generated
        /// <c>LayoutFingerprint</c>. <c>RegisterType</c> can register a hand-written type at runtime (the test
        /// fixtures do), and such a type is not a declared contract — including it would make the catalog depend on
        /// which code happened to run first.
        /// </summary>
        static IEnumerable<KeyValuePair<uint, Type>> DeclaredRegistrations()
        {
            foreach (var registration in MessageSerializer.RegisteredMessages())
            {
                if (ReadLayoutFingerprint(registration.Value) is not null)
                {
                    yield return registration;
                }
            }
        }

        static string? ReadLayoutFingerprint(Type type)
        {
            FieldInfo? field = type.GetField(FingerprintFieldName, BindingFlags.Public | BindingFlags.Static);
            return field?.GetValue(null) as string;
        }

        static MessageContract CreateContract(uint messageId, Type type)
        {
            byte headerByte = (byte)(messageId >> 24);
            MessageFlag flags = MessageWireFormat.GetFlags(headerByte);
            return new MessageContract(
                messageId,
                MessageSerializer.GetRegisteredClassId(type),
                DecodeKind(flags),
                (MessageCategory)MessageWireFormat.GetCategory(headerByte),
                type.FullName ?? type.Name,
                ReadLayoutFingerprint(type) ?? string.Empty);
        }

        /// <summary>
        /// Header flags to declared kind. The generic flag nibble is 0 (reserved), and a generic construction is a
        /// standalone message on the wire, so "no kind flag" reads as Standalone rather than Automatic.
        /// </summary>
        static MessageKind DecodeKind(MessageFlag flags)
        {
            if ((flags & MessageFlag.NonIdMessage) != 0) return MessageKind.NonId;
            if ((flags & MessageFlag.Parent) != 0) return MessageKind.Parent;
            if ((flags & MessageFlag.Child) != 0) return MessageKind.Child;
            return MessageKind.Standalone;
        }
    }
}
