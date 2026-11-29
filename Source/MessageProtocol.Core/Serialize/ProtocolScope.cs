using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace MessageProtocol.Serialize
{
    /// <summary>
    /// One message protocol's registrations: which types carry which MessageIds, and the object-dispatch tables that route a
    /// frame to them. A process can host several protocols side by side, each with its own MessageId space; a MessageId means
    /// only what its scope says it means.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Default"/> is the scope of every message that does not name a protocol — the process-wide tables of earlier
    /// versions. <c>MessageSerializer</c> is exactly this scope's API under a static name, so existing code keeps its behavior,
    /// bytes, and fingerprints.
    /// </para>
    /// <para>
    /// A message type belongs to at most one scope in the process (ADR-0013). The first scope that registers it owns it; any
    /// other scope that tries to register or serialize it fails with <see cref="ProtocolScopeMismatchException"/>
    /// (<c>MSGPROT101</c>) instead of quietly creating a second meaning for the same type.
    /// </para>
    /// <para>
    /// A scope is a routing namespace, not a wire tag: frames do not carry it, so the receiver must deserialize in the scope its
    /// connection belongs to. A frame whose MessageId is registered in another scope only is rejected with <c>MSGPROT102</c>.
    /// When two scopes both use the same MessageId, the frame is routed by the scope the caller chose — no byte layout can tell
    /// them apart, and the protocol contract is that they agree on that id or use different ids.
    /// </para>
    /// </remarks>
    public sealed class ProtocolScope
    {
        static readonly ConcurrentDictionary<string, ProtocolScope> Scopes = new(StringComparer.Ordinal);

        /// <summary>
        /// Process-wide type ownership: one message type, one protocol. Claimed before a registration publishes anything, so a
        /// rejected cross-scope registration cannot leave half a table behind (the claim-first rule of KI-38, extended from
        /// "one registration per type" to "one protocol per type").
        /// </summary>
        static readonly ConcurrentDictionary<Type, ProtocolScope> TypeOwners = new();

        /// <summary>The default scope: one protocol, one MessageId space, for every message that names no protocol.</summary>
        public static ProtocolScope Default { get; } = new(MessageProtocolId.Default);

        static ProtocolScope()
        {
            Scopes[MessageProtocolId.Default.Value] = Default;
        }

        ProtocolScope(MessageProtocolId protocolId)
        {
            ProtocolId = protocolId;
        }

        /// <summary>The protocol identity this scope registers and dispatches for.</summary>
        public MessageProtocolId ProtocolId { get; }

        internal ConcurrentDictionary<Type, byte> RegisteredTypes { get; } = new();

        internal ConcurrentDictionary<uint, Type> RegisteredMessageIds { get; } = new();

        /// <summary>Class IDs per closed generic construction. Shared by registrations from the declaration and from partial declarations elsewhere.</summary>
        internal ConcurrentDictionary<Type, uint> GenericClassIds { get; } = new();

        /// <summary>Dispatch table finding the per-type serialize delegate for the object path.</summary>
        internal ConcurrentDictionary<Type, MessageSerializer.BufferWriterAction> WriterDispatch { get; } = new();

        internal ConcurrentDictionary<uint, MessageSerializer.BufferReaderFunc> ReaderDispatch { get; } = new();

        /// <summary>Generic construction dispatch: (MessageId, ClassId) → reader. The key is a ulong combining both values at 24 bits each.</summary>
        internal ConcurrentDictionary<ulong, MessageSerializer.BufferReaderFunc> GenericReaderDispatch { get; } = new();

        /// <summary>Registered owner type of a (MessageId, ClassId) pair. Used to detect conflicts between constructions.</summary>
        internal ConcurrentDictionary<ulong, Type> RegisteredGenericIds { get; } = new();

        /// <summary>The scope for a protocol id, created on first use. Repeated calls with the same id return the same scope.</summary>
        /// <exception cref="ArgumentNullException"><paramref name="protocolId"/> is <see langword="null"/>.</exception>
        public static ProtocolScope For(MessageProtocolId protocolId)
        {
            if (protocolId is null) throw new ArgumentNullException(nameof(protocolId));
            return Scopes.GetOrAdd(protocolId.Value, static (_, id) => new ProtocolScope(id), protocolId);
        }

        /// <summary>The scope for a protocol name, created on first use.</summary>
        /// <exception cref="ArgumentException"><paramref name="protocolId"/> is empty or whitespace.</exception>
        public static ProtocolScope For(string protocolId)
        {
            return For(new MessageProtocolId(protocolId));
        }

        /// <summary>Every scope that exists in this process, ordered by protocol id (ordinal) — including fully populated ones and empty ones.</summary>
        public static IReadOnlyList<ProtocolScope> All
        {
            get
            {
                var scopes = new List<ProtocolScope>(Scopes.Values);
                scopes.Sort(static (left, right) => string.CompareOrdinal(left.ProtocolId.Value, right.ProtocolId.Value));
                return scopes;
            }
        }

        /// <summary>How many MessageIds this scope routes (generic messages are counted once, under their declaration's MessageId).</summary>
        public int RegisteredMessageIdCount => RegisteredMessageIds.Count;

        /// <summary>Whether this scope routes any message under this wire MessageId.</summary>
        public bool Contains(uint messageId) => RegisteredMessageIds.ContainsKey(messageId);

        /// <summary>The registered CLR type for a wire MessageId in this scope, or false when the scope does not route it.</summary>
        public bool TryGetRegisteredType(uint messageId, out Type type)
        {
            if (RegisteredMessageIds.TryGetValue(messageId, out Type? registered))
            {
                type = registered;
                return true;
            }

            type = null!;
            return false;
        }

        /// <summary>Looks up the class ID of a closed generic construction registered in this scope. Returns 0 for unregistered constructions.</summary>
        public uint GetGenericClassId<T>() where T : IMessageSerializable<T>
        {
            return GenericClassIds.TryGetValue(typeof(T), out uint classId) ? classId : 0;
        }

        /// <summary>
        /// Fast path for registering ID messages. Fills <see cref="MessageSerializer.SerializerCache{T}"/> without reflection.
        /// </summary>
        /// <exception cref="ProtocolScopeMismatchException">Another scope owns <typeparamref name="T"/> (<c>MSGPROT101</c>).</exception>
        /// <exception cref="InvalidOperationException"><typeparamref name="T"/> (or <paramref name="messageId"/>) is already registered in this scope.</exception>
        public void RegisterHasIdMessage<T>(
            MessageSerializer.TypedSerializeRefAction<T> serialize,
            MessageSerializer.TypedDeserializeRefFunc<T> deserialize,
            uint messageId,
            Func<T, byte[]>? serializeBytes = null,
            Func<byte[], T>? deserializeBytes = null)
            where T : IHasIdMessageSerializable<T>
        {
            if (serialize is null) throw new ArgumentNullException(nameof(serialize));
            if (deserialize is null) throw new ArgumentNullException(nameof(deserialize));

            serializeBytes ??= CreateSerializeBytesWrapper(serialize);
            deserializeBytes ??= CreateDeserializeBytesWrapper(deserialize, requireExactFrame: false);

            // Claim-first (KI-38), now for two dimensions: the type claim below, and the process-wide protocol ownership
            // claimed immediately before it. With the old verify→prefill→claim order, concurrent registrations of the same
            // type with different delegates both passed validation, each prefill overwrote the cache, and only the TryAdd
            // loser failed with "already registered" — the loser's delegates (or an A/B mix) stayed in the authoritative
            // MessageSerializer.SerializerCache<T>, and since dispatch invokers go through the cache, the **rejected registration's serializer
            // silently ran** (a TOCTOU recurrence of the KI-11 no-pollution class). Claiming first makes the loser throw
            // before prefill and keeps only the winner's values in the cache. Both claims are rolled back on failure.
            bool ownershipClaimed = ClaimTypeOwnership(typeof(T));
            if (!RegisteredTypes.TryAdd(typeof(T), 0))
            {
                throw new InvalidOperationException($"Message type '{typeof(T).FullName}' is already registered in protocol scope '{ProtocolId}'.");
            }

            try
            {
                // Validate before the prefill — if the prefill ran first, the rejected registration's MessageId/HasId would
                // persist in MessageSerializer.SerializerCache<T> forever, and a later valid registration's prefill skips the recovery block
                // (Serialize is null), leaving the bad values in place (Known-Issues KI-11 residue, resolved 2026-09-07).
                ValidateRegistration(typeof(T), messageId, hasId: true, typeClaimed: true);

                PrefillSerializerCache(serialize, deserialize, serializeBytes, deserializeBytes, messageId, hasId: true);

                RegisterCore(typeof(T), messageId, hasId: true,
                    writer: static (object m, ref MessageBufferWriter w) => MessageSerializer.Serialize((T)m, ref w),
                    reader: static (ref MessageBufferReader r) => (object)MessageSerializer.Deserialize<T>(ref r),
                    typeClaimed: true);
            }
            catch
            {
                RegisteredTypes.TryRemove(typeof(T), out _);
                ReleaseTypeOwnership(typeof(T), ownershipClaimed);
                throw;
            }
        }

        /// <summary>Reflection path for registering ID messages. Used for manually implemented types or when no delegates are supplied.</summary>
        public void RegisterHasIdMessage<T>() where T : IHasIdMessageSerializable<T>
        {
            // Validate at registration time — better to fail here than to hit a null delegate later during object dispatch.
            if (MessageSerializer.SerializerCache<T>.Serialize is null) MessageSerializer.ThrowMissingSerialize<T>();

            if (!MessageSerializer.SerializerCache<T>.HasId)
            {
                throw new InvalidOperationException(
                    $"Type '{typeof(T).FullName}' is registered as a HasId message but exposes no 'public static uint MessageId' property.");
            }

            uint messageId = MessageSerializer.SerializerCache<T>.MessageId;
            ValidateRegistration(typeof(T), messageId, hasId: true);
            RegisterCore(typeof(T), messageId, hasId: true,
                writer: static (object m, ref MessageBufferWriter w) => MessageSerializer.Serialize((T)m, ref w),
                reader: MessageSerializer.SerializerCache<T>.Deserialize is null
                    ? null
                    : static (ref MessageBufferReader r) => (object)MessageSerializer.Deserialize<T>(ref r));
        }

        /// <summary>Fast path for registering NonId messages.</summary>
        /// <exception cref="ProtocolScopeMismatchException">Another scope owns <typeparamref name="T"/> (<c>MSGPROT101</c>).</exception>
        public void RegisterNonIdMessage<T>(
            MessageSerializer.TypedSerializeRefAction<T> serialize,
            MessageSerializer.TypedDeserializeRefFunc<T>? deserialize = null,
            Func<T, byte[]>? serializeBytes = null,
            Func<byte[], T>? deserializeBytes = null)
            where T : IMessageSerializable<T>
        {
            if (serialize is null) throw new ArgumentNullException(nameof(serialize));

            serializeBytes ??= CreateSerializeBytesWrapper(serialize);
            if (deserialize != null)
            {
                // A NonId frame carries no type identity, so the array length is the only frame boundary this entry has
                // (audit MP-SEC-001): trailing bytes mean another NonId type wrote them.
                deserializeBytes ??= CreateDeserializeBytesWrapper(deserialize, requireExactFrame: true);
            }

            // As in the HasId path, validation runs before the prefill — prevents cache pollution when a duplicate registration is rejected (KI-11 residue).
            // Claim-first applies here too (KI-38): claim atomically before validation and prefill so the loser fails before prefill.
            bool ownershipClaimed = ClaimTypeOwnership(typeof(T));
            if (!RegisteredTypes.TryAdd(typeof(T), 0))
            {
                throw new InvalidOperationException($"Message type '{typeof(T).FullName}' is already registered in protocol scope '{ProtocolId}'.");
            }

            try
            {
                ValidateRegistration(typeof(T), 0u, hasId: false, typeClaimed: true);

                PrefillSerializerCache(serialize, deserialize, serializeBytes, deserializeBytes, messageId: 0u, hasId: false);

                RegisterCore(typeof(T), 0u, hasId: false,
                    writer: static (object m, ref MessageBufferWriter w) => MessageSerializer.Serialize((T)m, ref w),
                    reader: null,
                    typeClaimed: true);
            }
            catch
            {
                RegisteredTypes.TryRemove(typeof(T), out _);
                ReleaseTypeOwnership(typeof(T), ownershipClaimed);
                throw;
            }
        }

        /// <summary>Reflection path for registering NonId messages.</summary>
        public void RegisterNonIdMessage<T>() where T : IMessageSerializable<T>
        {
            if (MessageSerializer.SerializerCache<T>.Serialize is null) MessageSerializer.ThrowMissingSerialize<T>();

            RegisterCore(typeof(T), 0u, hasId: false,
                writer: static (object m, ref MessageBufferWriter w) => MessageSerializer.Serialize((T)m, ref w),
                reader: null);
        }

        /// <summary>
        /// Registers a closed generic construction. Publishes the writer and reader under the (MessageId, ClassId) key so
        /// object dispatch works on both the sending and receiving sides.
        /// </summary>
        public void RegisterGenericConstruction<T>(uint classId) where T : IHasIdMessageSerializable<T>
        {
            if (classId == 0 || classId > MessageWireFormat.MessageIdValueMask)
            {
                throw new ArgumentOutOfRangeException(nameof(classId),
                    $"ClassId must be between 1 and {MessageWireFormat.MessageIdValueMask} (2^24 - 1).");
            }

            if (!MessageSerializer.SerializerCache<T>.HasId)
            {
                throw new InvalidOperationException(
                    $"Type '{typeof(T).FullName}' is registered as a generic construction but exposes no 'public static uint MessageId' property.");
            }

            if (MessageSerializer.SerializerCache<T>.Serialize is null) MessageSerializer.ThrowMissingSerialize<T>();

            var deserialize = MessageSerializer.SerializerCache<T>.Deserialize
                ?? throw new InvalidOperationException(
                    $"Type '{typeof(T).FullName}' has no 'public static {typeof(T).Name} Deserialize(ref MessageBufferReader)' method; generic constructions require it.");

            uint messageId = MessageSerializer.SerializerCache<T>.MessageId;

            bool ownershipClaimed = ClaimTypeOwnership(typeof(T));
            if (!RegisteredTypes.TryAdd(typeof(T), 0))
            {
                throw new InvalidOperationException($"Message type '{typeof(T).FullName}' is already registered in protocol scope '{ProtocolId}'.");
            }

            bool classIdRecorded = false;
            bool writerRegistered = false;
            bool readerRegistered = false;
            try
            {
                // Publication order: classId → writer → reader. The generated write path reads GetGenericClassId<T>;
                // if the writer invoker were published first, Serialize entering via object dispatch would read classId 0
                // and throw a "not registered" exception (a race between manual eager registration and serialization — audit ledger MEDIUM, resolved 2026-09-07).
                // Publishing classId first guarantees it is visible the moment the writer is.
                GenericClassIds[typeof(T)] = classId;
                classIdRecorded = true;

                // The open declaration is the declared contract row for a generic message (ADR-0010 §6): every closed
                // construction shares its MessageId, so the row is added once (TryAdd) and carries ClassId 0.
                // The row belongs to the declaration, not to this call: a failure below must leave it in place, because
                // another construction of the same declaration may already have published it and read it at dispatch time.
                // Two different generic declarations sharing a MessageId therefore collapse to whichever registers first
                // (module-initializer order) and the generator does not diagnose that shape — see ADR-0010 §6.
                Type definitionType = typeof(T).IsGenericType ? typeof(T).GetGenericTypeDefinition() : typeof(T);
                RegisteredMessageIds.TryAdd(messageId, definitionType);

                RegisterWriterInvoker(typeof(T), static (object m, ref MessageBufferWriter w) => MessageSerializer.Serialize((T)m, ref w));
                writerRegistered = true;

                RegisterGenericReaderInvoker(messageId, classId, typeof(T),
                    (ref MessageBufferReader r) => (object)deserialize(ref r)!);
                readerRegistered = true;
            }
            catch
            {
                if (readerRegistered) TryRemoveGenericReaderInvoker(messageId, classId);
                if (writerRegistered) TryRemoveWriterInvoker(typeof(T));
                if (classIdRecorded) GenericClassIds.TryRemove(typeof(T), out _);
                RegisteredTypes.TryRemove(typeof(T), out _);
                ReleaseTypeOwnership(typeof(T), ownershipClaimed);
                throw;
            }
        }

        /// <summary>
        /// Reflection-based registration into this scope. The type must implement <see cref="IMessageSerializable{T}"/> or
        /// <see cref="IHasIdMessageSerializable{T}"/>; open generic definitions are rejected.
        /// </summary>
        /// <exception cref="ProtocolScopeMismatchException">Another scope owns <paramref name="type"/> (<c>MSGPROT101</c>).</exception>
        public void RegisterType(Type type)
        {
            if (type is null) throw new ArgumentNullException(nameof(type));
            string methodName = MessageSerializer.GetRegistrationMethodName(type);

            // Pick only the parameterless overload (to distinguish it from the delegate-taking ones).
            MethodInfo generic = typeof(ProtocolScope)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .First(m => m.Name == methodName
                            && m.IsGenericMethodDefinition
                            && m.GetParameters().Length == 0)
                .MakeGenericMethod(type);
            try
            {
                generic.Invoke(this, null);
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                throw tie.InnerException;
            }
        }

        /// <summary>object dispatch deserialization in this scope (Standalone/Group only; generic messages route by (MessageId, ClassId)).</summary>
        /// <exception cref="ProtocolScopeMismatchException">The frame's MessageId belongs to another scope only (<c>MSGPROT102</c>).</exception>
        public object Deserialize(ReadOnlySpan<byte> data) => MessageSerializer.Deserialize(this, data);

        /// <summary>object dispatch deserialization in this scope, from a byte[].</summary>
        public object Deserialize(byte[] data) => MessageSerializer.Deserialize(this, data);

        /// <summary>object dispatch deserialization in this scope with the full-consumption check.</summary>
        public object DeserializeExact(ReadOnlySpan<byte> data) => MessageSerializer.DeserializeExact(this, data);

        /// <summary>Nested object dispatch in this scope: routes to the type registered under the header at the reader's position.</summary>
        public object DeserializeFromReader(ref MessageBufferReader reader) => MessageSerializer.DeserializeFromReader(this, ref reader);

        /// <summary>object dispatch serialization in this scope: resolves the writer by runtime type (polymorphism).</summary>
        /// <exception cref="ProtocolScopeMismatchException">Another scope owns the message's type (<c>MSGPROT101</c>).</exception>
        public byte[] Serialize(object message) => MessageSerializer.Serialize(this, message);

        /// <summary>object dispatch serialization in this scope, returning an ArrayPool-backed <see cref="PooledBuffer"/>.</summary>
        public PooledBuffer SerializePooled(object message) => MessageSerializer.SerializePooled(this, message);

        /// <summary>object dispatch serialization in this scope, written directly into the given writer (for nested messages).</summary>
        public void SerializeToWriter(object message, ref MessageBufferWriter writer) => MessageSerializer.SerializeToWriter(this, message, ref writer);

        /// <summary>The scope that owns <paramref name="type"/>, or null when no scope registered it.</summary>
        internal static ProtocolScope? FindOwner(Type type)
        {
            return TypeOwners.TryGetValue(type, out ProtocolScope? owner) ? owner : null;
        }

        /// <summary>
        /// The one other scope that routes <paramref name="messageId"/>, or null when none does or more than one does.
        /// More than one means the id is legitimately shared by two protocols, so naming a single owner would lie.
        /// </summary>
        internal static ProtocolScope? FindOnlyOtherScopeWithMessageId(ProtocolScope scope, uint messageId)
        {
            ProtocolScope? other = null;
            foreach (var candidate in Scopes.Values)
            {
                if (!ReferenceEquals(candidate, scope) && candidate.RegisteredMessageIds.ContainsKey(messageId))
                {
                    if (other is not null)
                    {
                        return null;
                    }

                    other = candidate;
                }
            }

            return other;
        }

        internal static ProtocolScopeMismatchException CreateTypeOwnershipException(ProtocolScope scope, Type type, ProtocolScope owner, string operation)
        {
            return new ProtocolScopeMismatchException(
                ProtocolScopeMismatchException.TypeOwnershipCode,
                $"Message type '{type.FullName}' belongs to protocol scope '{owner.ProtocolId}', so protocol scope '{scope.ProtocolId}' cannot {operation} it. " +
                "A message type has exactly one protocol per process (ADR-0013): register it from the scope that matches its [assembly: MessageProtocolScope], " +
                "or read/write this message through that scope. A frame carries no protocol tag, so the same type in two scopes would give the same bytes two meanings.");
        }

        void RegisterCore(Type type, uint messageId, bool hasId, MessageSerializer.BufferWriterAction writer, MessageSerializer.BufferReaderFunc? reader, bool typeClaimed = false)
        {
            // The caller (delegate path, KI-38) may already have claimed the type before the prefill — skip here because a second claim would fail.
            // The protocol ownership is claimed here for the paths that went straight to RegisterCore (reflection registrations).
            bool ownershipClaimed = false;
            if (!typeClaimed)
            {
                ownershipClaimed = ClaimTypeOwnership(type);
                if (!RegisteredTypes.TryAdd(type, 0))
                {
                    // The ownership claim is deliberately not released here: another registration of the same type in this same
                    // scope won the type claim just now, and it is the one that must be able to fail-clean it (see ClaimTypeOwnership).
                    throw new InvalidOperationException($"Message type '{type.FullName}' is already registered in protocol scope '{ProtocolId}'.");
                }
            }

            bool writerRegistered = false;
            bool messageIdRegistered = false;
            bool readerRegistered = false;
            try
            {
                RegisterWriterInvoker(type, writer);
                writerRegistered = true;

                if (hasId)
                {
                    byte headerByte = (byte)(messageId >> 24);
                    if (MessageWireFormat.IsGenericMessage(headerByte))
                    {
                        throw new InvalidOperationException(
                            $"Message type '{type.FullName}' uses the generic header flag; register generic constructions with '{nameof(RegisterGenericConstruction)}' instead.");
                    }

                    if (MessageWireFormat.HasEmbeddedMessageId(headerByte))
                    {
                        var existing = RegisteredMessageIds.GetOrAdd(messageId, type);
                        if (!ReferenceEquals(existing, type))
                        {
                            throw new InvalidOperationException(
                                $"Message type with ID {messageId} is already registered by '{existing.FullName}' in protocol scope '{ProtocolId}'.");
                        }

                        messageIdRegistered = true;

                        if (reader != null)
                        {
                            RegisterReaderInvoker(messageId, reader);
                            readerRegistered = true;
                        }
                    }
                }
            }
            catch
            {
                RegisteredTypes.TryRemove(type, out _);
                if (writerRegistered) TryRemoveWriterInvoker(type);
                if (readerRegistered) TryRemoveReaderInvoker(messageId);
                if (messageIdRegistered) RegisteredMessageIds.TryRemove(messageId, out _);
                ReleaseTypeOwnership(type, ownershipClaimed);
                throw;
            }
        }

        /// <summary>
        /// Claims process-wide ownership of <paramref name="type"/> for this scope. Returns true when this call created the
        /// claim (the caller must release it if its own registration fails), false when this scope already held it.
        /// </summary>
        /// <remarks>
        /// The claim belongs to the scope, not to a call: when two registrations of the same type race inside one scope, the one that
        /// created the claim is the one that releases it on failure, and the loser never releases anything. That keeps a failed
        /// duplicate from erasing the ownership of the registration that is still in flight. A registration that fails after winning
        /// the claim does release it, so a later attempt can register the type again.
        /// </remarks>
        /// <exception cref="ProtocolScopeMismatchException">Another scope owns the type.</exception>
        bool ClaimTypeOwnership(Type type)
        {
            while (true)
            {
                if (TypeOwners.TryAdd(type, this))
                {
                    return true;
                }

                if (!TypeOwners.TryGetValue(type, out ProtocolScope? owner))
                {
                    // The owner vanished between the two calls — retry the claim.
                    continue;
                }

                if (ReferenceEquals(owner, this))
                {
                    // A concurrent registration of the same type in this scope already claimed it; the local type claim decides the winner.
                    return false;
                }

                throw CreateTypeOwnershipException(this, type, owner, "register");
            }
        }

        void ReleaseTypeOwnership(Type type, bool ownershipClaimed)
        {
            if (ownershipClaimed)
            {
                TypeOwners.TryRemove(type, out _);
            }
        }

        /// <summary>
        /// Validates rejection conditions before the registration is published — no side effects (touches neither dispatch nor cache).
        /// If the prefill ran before this validation, the rejected registration's MessageId/HasId would persist in
        /// <see cref="MessageSerializer.SerializerCache{T}"/> forever (Known-Issues KI-11 residue). RegisterCore's atomic claims (TryAdd/GetOrAdd) remain in place
        /// and handle concurrent registration races between validation and publication.
        /// </summary>
        void ValidateRegistration(Type type, uint messageId, bool hasId, bool typeClaimed = false)
        {
            // On the claim-first registration path (KI-38) this registration attempt already claimed the type, so skip the duplicate check.
            if (!typeClaimed && RegisteredTypes.ContainsKey(type))
            {
                throw new InvalidOperationException($"Message type '{type.FullName}' is already registered in protocol scope '{ProtocolId}'.");
            }

            if (!hasId)
            {
                return;
            }

            byte headerByte = (byte)(messageId >> 24);
            if (MessageWireFormat.IsGenericMessage(headerByte))
            {
                throw new InvalidOperationException(
                    $"Message type '{type.FullName}' uses the generic header flag; register generic constructions with '{nameof(RegisterGenericConstruction)}' instead.");
            }

            if (MessageWireFormat.HasEmbeddedMessageId(headerByte))
            {
                if (RegisteredMessageIds.TryGetValue(messageId, out var existing) && !ReferenceEquals(existing, type))
                {
                    throw new InvalidOperationException(
                        $"Message type with ID {messageId} is already registered by '{existing.FullName}' in protocol scope '{ProtocolId}'.");
                }

                return;
            }

            // A hasId registration whose header carries the NonId bit — previously the id/reader registration was silently skipped, leaving only object
            // serialization working, and Deserialize(object) later failed with a cause-less KeyNotFoundException. Now reported at registration time.
            throw new InvalidOperationException(
                $"Message type '{type.FullName}' is registered as a HasId message but its MessageId 0x{messageId:X8} carries the NonId flag, so the wire header would embed no message id. " +
                $"Register NonId messages with '{nameof(RegisterNonIdMessage)}' instead, or compose the id with Standalone/Group flags.");
        }

        internal void RegisterWriterInvoker(Type type, MessageSerializer.BufferWriterAction invoker)
        {
            if (!WriterDispatch.TryAdd(type, invoker))
            {
                throw new InvalidOperationException($"Type '{type.FullName}' already registered for serialization in protocol scope '{ProtocolId}'.");
            }
        }

        internal bool TryRemoveWriterInvoker(Type type)
        {
            return WriterDispatch.TryRemove(type, out _);
        }

        internal void RegisterReaderInvoker(uint messageId, MessageSerializer.BufferReaderFunc invoker)
        {
            if (!ReaderDispatch.TryAdd(messageId, invoker))
            {
                throw new InvalidOperationException($"Message id {messageId} already registered for deserialization in protocol scope '{ProtocolId}'.");
            }
        }

        internal bool TryRemoveReaderInvoker(uint messageId)
        {
            return ReaderDispatch.TryRemove(messageId, out _);
        }

        internal void RegisterGenericReaderInvoker(uint messageId, uint classId, Type type, MessageSerializer.BufferReaderFunc invoker)
        {
            ulong key = MessageSerializer.GenericDispatchKey(messageId, classId);
            var existing = RegisteredGenericIds.GetOrAdd(key, type);
            if (!ReferenceEquals(existing, type))
            {
                throw new InvalidOperationException(
                    $"Generic construction with MessageId {messageId} and ClassId {classId} is already registered by '{existing.FullName}' in protocol scope '{ProtocolId}'.");
            }

            if (!GenericReaderDispatch.TryAdd(key, invoker))
            {
                RegisteredGenericIds.TryRemove(key, out _);
                throw new InvalidOperationException(
                    $"Generic construction with MessageId {messageId} and ClassId {classId} is already registered for deserialization in protocol scope '{ProtocolId}'.");
            }
        }

        internal bool TryRemoveGenericReaderInvoker(uint messageId, uint classId)
        {
            ulong key = MessageSerializer.GenericDispatchKey(messageId, classId);
            // Registration publishes owner→dispatch, so removal (rollback) goes in reverse, dispatch→owner — with the same order
            // there would be a window where the owner disappears while dispatch is still alive, letting a re-registration of the same key
            // claim the owner and have the rollback erase the new registration's dispatch (KI-38 audit FINDING 3, reached only on failed registration paths).
            bool removed = GenericReaderDispatch.TryRemove(key, out _);
            RegisteredGenericIds.TryRemove(key, out _);
            return removed;
        }

        static Func<T, byte[]> CreateSerializeBytesWrapper<T>(MessageSerializer.TypedSerializeRefAction<T> serialize)
        {
            return message =>
            {
                var writer = MessageBufferWriter.Create();
                try
                {
                    serialize(message, ref writer);
                    return writer.ToArray();
                }
                finally
                {
                    writer.Dispose();
                }
            };
        }

        static Func<byte[], T> CreateDeserializeBytesWrapper<T>(MessageSerializer.TypedDeserializeRefFunc<T> deserialize, bool requireExactFrame)
        {
            return data =>
            {
                var reader = new MessageBufferReader(data);
                T result = deserialize(ref reader);
                if (requireExactFrame && reader.Position != data.Length)
                {
                    MessageSerializer.ThrowNonIdTrailingBytes<T>(reader.Position, data.Length);
                }

                return result;
            };
        }

        /// <summary>
        /// Plants the delegates into the prefill holder, then runs the <see cref="MessageSerializer.SerializerCache{T}"/> cctor to skip reflection.
        /// Because the holder is a separate type, the cache's cctor is not triggered while it is being set up. If the cctor already ran
        /// (early access before registration), the CLR will not run it again, so the cache fields are filled directly to recover.
        /// </summary>
        static void PrefillSerializerCache<T>(
            MessageSerializer.TypedSerializeRefAction<T> serialize,
            MessageSerializer.TypedDeserializeRefFunc<T>? deserialize,
            Func<T, byte[]> serializeBytes,
            Func<byte[], T>? deserializeBytes,
            uint messageId,
            bool hasId,
            MessageSerializer.TypedPopulateRefAction<T>? populate = null)
        {
            MessageSerializer.SerializerCachePrefill<T>.Serialize = serialize;
            MessageSerializer.SerializerCachePrefill<T>.Deserialize = deserialize;
            MessageSerializer.SerializerCachePrefill<T>.Populate = populate;
            MessageSerializer.SerializerCachePrefill<T>.SerializeBytes = serializeBytes;
            MessageSerializer.SerializerCachePrefill<T>.DeserializeBytes = deserializeBytes;
            MessageSerializer.SerializerCachePrefill<T>.MessageId = messageId;
            MessageSerializer.SerializerCachePrefill<T>.HasId = hasId;
            // The volatile write is a release store — publishes the fields above so they become visible to other threads before IsSet=true (KI-11).
            MessageSerializer.SerializerCachePrefill<T>.IsSet = true;

            RuntimeHelpers.RunClassConstructor(typeof(MessageSerializer.SerializerCache<T>).TypeHandle);

            // If the cache was already initialized before registration (early access), the cctor never saw the Prefill and the CLR will not re-run it —
            // the cache fields are not readonly, so fill them directly here to recover. Without this step the type would be unusable forever (KI-11).
            if (MessageSerializer.SerializerCache<T>.Serialize is null)
            {
                // The fields are volatile, so each assignment is a release store — the previous `Volatile.Write(Serialize)` batch publication
                // was only valid for readers that read Serialize first, and did not pair with hot paths that read only Deserialize (KI-39).
                MessageSerializer.SerializerCache<T>.Deserialize = deserialize;
                MessageSerializer.SerializerCache<T>.SerializeBytes = serializeBytes;
                MessageSerializer.SerializerCache<T>.DeserializeBytes = deserializeBytes;
                // RegisterPopulate may have run before this registration (triggering the cctor without a populate method);
                // a null prefill must not wipe the delegate it planted (MP-ARCH-006).
                MessageSerializer.SerializerCache<T>.Populate = populate ?? MessageSerializer.SerializerCache<T>.Populate;
                MessageSerializer.SerializerCache<T>.MessageId = messageId;
                MessageSerializer.SerializerCache<T>.HasId = hasId;
                MessageSerializer.SerializerCache<T>.Serialize = serialize;
            }
        }
    }
}
