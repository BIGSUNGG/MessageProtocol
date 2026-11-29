using System.Reflection;
using MessageProtocol.Serialize;

namespace MessageProtocol
{
    /// <summary>
    /// Read-only view over the declared message contracts the serializer already holds. There is no second registry:
    /// every answer comes from <c>MessageSerializer</c>'s registration tables, so for a declared contract the catalog
    /// can never disagree with dispatch. A hand-written type registered at runtime through <c>RegisterType</c> still
    /// dispatches but is not a declared contract (ADR-0010 §6), so the catalog leaves it out. A generic message is
    /// represented once, by its open declaration (the construction registration publishes it); closed constructions
    /// share that MessageId and add no row — their ClassId lives on the wire, not in the catalog key.
    /// <para>
    /// The catalog is per protocol scope: <see cref="Snapshot()"/> is the default scope's view and keeps its historical shape,
    /// <see cref="Snapshot(ProtocolScope)"/> answers for another protocol in the same rows, and <see cref="ProtocolIds"/> lists the
    /// protocols this process holds contracts for (ADR-0013).
    /// </para>
    /// </summary>
    public static class MessageCatalog
    {
        const string FingerprintFieldName = "LayoutFingerprint";
        const string WireLayoutFieldName = "WireLayout";

        /// <summary>
        /// All id-bearing declared contracts, sorted by <see cref="MessageContract.MessageId"/> ascending. A message is a
        /// declared contract when its type carries the generated <c>LayoutFingerprint</c>; a hand-written
        /// <c>RegisterType</c> registration dispatches but is not a declared contract, so it is absent here. A generic
        /// message appears as its open declaration with <see cref="MessageContract.ClassId"/> 0 — the closed constructions
        /// share that MessageId and are not separate rows. NonId messages are excluded too: they have no MessageId on the
        /// wire and therefore no catalog key.
        /// <para>
        /// This is the default protocol scope's snapshot — byte-for-byte the catalog of earlier versions, including the golden
        /// file's shape. Use <see cref="Snapshot(ProtocolScope)"/> for another protocol.
        /// </para>
        /// </summary>
        public static IReadOnlyList<MessageContract> Snapshot()
        {
            return Snapshot(ProtocolScope.Default);
        }

        /// <summary>
        /// The declared contracts of one protocol scope, in the shape <see cref="Snapshot()"/> has always had: the row type
        /// carries no scope field, so a shared golden file and every existing <see cref="Verify(IEnumerable{MessageContract})"/>
        /// caller keep working (ADR-0013). Two scopes may each publish a row with the same MessageId — that is the point of
        /// scoping, and <see cref="ProtocolIds"/> says which protocols this process can answer for.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="scope"/> is <see langword="null"/>.</exception>
        public static IReadOnlyList<MessageContract> Snapshot(ProtocolScope scope)
        {
            if (scope is null) throw new ArgumentNullException(nameof(scope));

            var contracts = new List<MessageContract>(MessageSerializer.RegisteredMessageIdCountIn(scope));
            foreach (var registration in DeclaredRegistrations(scope))
            {
                contracts.Add(CreateContract(scope, registration.Key, registration.Value));
            }

            contracts.Sort(static (left, right) => left.MessageId.CompareTo(right.MessageId));
            return contracts;
        }

        /// <summary>
        /// The protocol ids whose scope holds at least one declared contract, ordered by id (ordinal). An id registered only by
        /// hand-written types is not a declared contract and does not appear; <see cref="ProtocolScope.All"/> lists every created
        /// scope instead.
        /// </summary>
        public static IReadOnlyList<MessageProtocolId> ProtocolIds()
        {
            var ids = new List<MessageProtocolId>();
            foreach (var scope in ProtocolScope.All)
            {
                foreach (var registration in MessageSerializer.RegisteredMessagesIn(scope))
                {
                    if (ReadLayoutFingerprint(registration.Value) is not null)
                    {
                        ids.Add(scope.ProtocolId);
                        break;
                    }
                }
            }

            return ids;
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
        /// The integer encoding of a declared contract's root payload members, or null when the id is not a declared
        /// contract. Members are listed in wire order as <c>Name:Type</c>, and every <c>int</c>/<c>uint</c>/<c>long</c>/<c>ulong</c>
        /// member is suffixed <c>:varint</c> or <c>:fixed</c>, so a peer can see the encoding choice without the source
        /// (e.g. <c>Id:int:varint;Count:int:fixed;Name:string</c>). Nested payloads are not expanded — the root's
        /// <c>LayoutFingerprint</c> already covers them (ADR-0011).
        /// </summary>
        public static string? GetWireLayout(uint messageId)
        {
            return MessageSerializer.TryGetRegisteredType(messageId, out Type? type) ? ReadWireLayout(type) : null;
        }

        /// <summary>
        /// Compares this process's catalog against an expected snapshot (typically the peer's or the checked-in one)
        /// and returns one human-readable line per difference — missing ids, unexpected ids, duplicated ids in the expected
        /// list, and every changed field. Ordered by MessageId, then by description. An empty list means the contracts match.
        /// <para>The expected snapshot is the authority for what counts as a declared contract: an id absent there is
        /// reported even when this process has it, and an id listed twice is an error line rather than a silent last-wins.</para>
        /// <para>Mismatches never throw: this is the runtime handshake building block, not an assertion.</para>
        /// </summary>
        public static IReadOnlyList<string> Verify(IEnumerable<MessageContract> expected)
        {
            return Verify(expected, ProtocolScope.Default);
        }

        /// <summary>
        /// The same comparison against one protocol scope's catalog. A peer that speaks a different protocol is compared in that
        /// protocol's scope, so its ids and fingerprints are checked against the same tables that will route its frames.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="expected"/> or <paramref name="scope"/> is <see langword="null"/>.</exception>
        public static IReadOnlyList<string> Verify(IEnumerable<MessageContract> expected, ProtocolScope scope)
        {
            if (expected is null) throw new ArgumentNullException(nameof(expected));
            if (scope is null) throw new ArgumentNullException(nameof(scope));

            var expectedById = new Dictionary<uint, MessageContract>();
            var duplicatedIds = new List<uint>();
            foreach (var contract in expected)
            {
                if (expectedById.ContainsKey(contract.MessageId))
                {
                    if (!duplicatedIds.Contains(contract.MessageId))
                    {
                        duplicatedIds.Add(contract.MessageId);
                    }

                    expectedById[contract.MessageId] = contract;
                    continue;
                }

                expectedById.Add(contract.MessageId, contract);
            }

            var differences = new List<string>();
            foreach (uint duplicatedId in duplicatedIds)
            {
                differences.Add(
                    $"MessageId 0x{duplicatedId:X8} appears more than once in the expected snapshot; the expected snapshot is the authority for declared contracts, so each id must be listed once.");
            }

            foreach (var contract in expectedById.Values)
            {
                if (!MessageSerializer.TryGetRegisteredTypeIn(scope, contract.MessageId, out Type? actualType))
                {
                    differences.Add(
                        $"MessageId 0x{contract.MessageId:X8} ({contract.TypeName}) is in the expected snapshot but is not registered in this process.");
                    continue;
                }

                MessageContract actual = CreateContract(scope, contract.MessageId, actualType);
                AppendFieldDifference(differences, contract.MessageId, nameof(MessageContract.ClassId), contract.ClassId, actual.ClassId);
                AppendFieldDifference(differences, contract.MessageId, nameof(MessageContract.Kind), contract.Kind, actual.Kind);
                AppendFieldDifference(differences, contract.MessageId, nameof(MessageContract.Category), contract.Category, actual.Category);
                AppendFieldDifference(differences, contract.MessageId, nameof(MessageContract.TypeName), contract.TypeName, actual.TypeName);
                AppendFieldDifference(differences, contract.MessageId, nameof(MessageContract.LayoutFingerprint), contract.LayoutFingerprint, actual.LayoutFingerprint);
            }

            foreach (var registration in DeclaredRegistrations(scope))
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
        /// which code happened to run first. Generic constructions add their open declaration (a generated type with
        /// the fingerprint constant), so the declaration is the drift-gated row for every construction.
        /// </summary>
        static IEnumerable<KeyValuePair<uint, Type>> DeclaredRegistrations(ProtocolScope scope)
        {
            foreach (var registration in MessageSerializer.RegisteredMessagesIn(scope))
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

        static string? ReadWireLayout(Type type)
        {
            FieldInfo? field = type.GetField(WireLayoutFieldName, BindingFlags.Public | BindingFlags.Static);
            return field?.GetValue(null) as string;
        }

        static MessageContract CreateContract(ProtocolScope scope, uint messageId, Type type)
        {
            byte headerByte = (byte)(messageId >> 24);
            MessageFlag flags = MessageWireFormat.GetFlags(headerByte);
            return new MessageContract(
                messageId,
                MessageSerializer.GetRegisteredClassIdIn(scope, type),
                DecodeKind(flags),
                (MessageCategory)MessageWireFormat.GetCategory(headerByte),
                type.FullName ?? type.Name,
                ReadLayoutFingerprint(type) ?? string.Empty);
        }

        /// <summary>
        /// Header flags to declared kind through the wire decoder, so the catalog and frame inspection can never disagree.
        /// A declared type always writes one of the five defined nibbles; the fallback only keeps the shape total.
        /// </summary>
        static MessageKind DecodeKind(MessageFlag flags)
        {
            return MessageWireFormat.TryDecodeKind(flags, out MessageKind kind) ? kind : MessageKind.Standalone;
        }
    }
}
