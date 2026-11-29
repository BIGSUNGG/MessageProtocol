using System;
using System.Runtime.CompilerServices;

namespace MessageProtocol.Serialize
{
    public static partial class MessageSerializer
    {
        /// <summary>object-path serialize delegate.</summary>
        public delegate void BufferWriterAction(object message, ref MessageBufferWriter writer);

        /// <summary>
        /// Generic hot path. Serializes with a single call through the static cache delegate (no dictionary lookup, no boxing).
        /// Based on the declared type; use <see cref="Serialize(object)"/> when derived-type polymorphism is needed.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Serialize<T>(T message, ref MessageBufferWriter writer) where T : IMessageSerializable<T>
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            var serialize = SerializerCache<T>.Serialize;
            if (serialize is null) ThrowMissingSerialize<T>();
            serialize!(message, ref writer);
        }

        /// <summary>Generic path: returns a byte[] for compatibility.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static byte[] Serialize<T>(T message) where T : IMessageSerializable<T>
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            var serializeBytes = SerializerCache<T>.SerializeBytes;
            if (serializeBytes is null) ThrowMissingSerialize<T>();
            return serializeBytes!(message);
        }

        /// <summary>Generic path: returns an ArrayPool-backed <see cref="PooledBuffer"/>. The caller must Dispose it.</summary>
        public static PooledBuffer SerializePooled<T>(T message) where T : IMessageSerializable<T>
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            var serialize = SerializerCache<T>.Serialize;
            if (serialize is null) ThrowMissingSerialize<T>();
            var writer = MessageBufferWriter.Create();
            try
            {
                serialize!(message, ref writer);
                return writer.ToPooledBuffer();
            }
            catch
            {
                writer.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Reports a missing serialize delegate in the cache. Reported here instead of throwing from the <see cref="SerializerCache{T}"/> cctor,
        /// so the CLR does not permanently cache the initialization failure per type and a later delegate registration can recover (Known-Issues KI-11).
        /// </summary>
        internal static void ThrowMissingSerialize<T>()
        {
            throw new InvalidOperationException(
                $"Type '{typeof(T).FullName}' has no serialize method. " +
                $"Ensure the type is generated via MessageProtocol.CodeGenerator or defines " +
                $"'public static void Serialize({typeof(T).Name}, ref MessageBufferWriter)' and " +
                $"'public static byte[] Serialize({typeof(T).Name})', and that it is registered " +
                $"(MessageSerializer.RegisterNonIdMessage / RegisterHasIdMessage) before first use.");
        }

        /// <summary>object dispatch path: serializes by runtime type (polymorphism). Returns a byte[] for compatibility.</summary>
        public static byte[] Serialize(object message)
        {
            return Serialize(ProtocolScope.Default, message);
        }

        internal static byte[] Serialize(ProtocolScope scope, object message)
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            var writer = MessageBufferWriter.Create();
            try
            {
                var invoker = GetWriterInvoker(scope, message.GetType());
                invoker(message, ref writer);
                return writer.ToArray();
            }
            finally
            {
                writer.Dispose();
            }
        }

        /// <summary>object dispatch path: returns a <see cref="PooledBuffer"/>.</summary>
        public static PooledBuffer SerializePooled(object message)
        {
            return SerializePooled(ProtocolScope.Default, message);
        }

        internal static PooledBuffer SerializePooled(ProtocolScope scope, object message)
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            var writer = MessageBufferWriter.Create();
            try
            {
                var invoker = GetWriterInvoker(scope, message.GetType());
                invoker(message, ref writer);
                return writer.ToPooledBuffer();
            }
            catch
            {
                writer.Dispose();
                throw;
            }
        }

        /// <summary>object dispatch: writes directly into the given writer (for nested messages).</summary>
        /// <remarks>
        /// Counts as one level of nesting (<see cref="MessageBufferWriter.EnterNestedObject"/>) — recursion from type-parameter and
        /// abstract-message members and from manual implementations ties into the writer's depth counter, stopping cyclic graphs on
        /// the dispatch path (which does not track back-references) from exhausting the recursion stack (uncatchable stack overflow) (Known-Issues KI-25).
        /// </remarks>
        public static void SerializeToWriter(object message, ref MessageBufferWriter writer)
        {
            SerializeToWriter(ProtocolScope.Default, message, ref writer);
        }

        internal static void SerializeToWriter(ProtocolScope scope, object message, ref MessageBufferWriter writer)
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            var invoker = GetWriterInvoker(scope, message.GetType());

            // This is a public entry point, so the caller may keep writing to the same writer after an exception — pair the calls in a finally.
            writer.EnterNestedObject();
            try
            {
                invoker(message, ref writer);
            }
            finally
            {
                writer.LeaveNestedObject();
            }
        }

        static readonly object _lazyRegisterLock = new();

        /// <summary>
        /// Resolves the object-path writer for a type inside <paramref name="scope"/>. The default scope keeps the lazy
        /// <see cref="RegisterType"/> recovery of earlier versions; a named scope does not, because the type's protocol is decided by the
        /// assembly that declares it, and guessing a scope from a caller's argument would register a foreign type into it (ADR-0013).
        /// </summary>
        /// <exception cref="ProtocolScopeMismatchException">Another protocol scope owns <paramref name="messageType"/>.</exception>
        static BufferWriterAction GetWriterInvoker(ProtocolScope scope, Type messageType)
        {
            if (scope.WriterDispatch.TryGetValue(messageType, out var invoker))
            {
                return invoker;
            }

            if (ReferenceEquals(scope, ProtocolScope.Default))
            {
                lock (_lazyRegisterLock)
                {
                    if (scope.WriterDispatch.TryGetValue(messageType, out invoker))
                    {
                        return invoker;
                    }

                    try
                    {
                        RegisterType(messageType);
                    }
                    catch (InvalidOperationException) when (scope.WriterDispatch.ContainsKey(messageType))
                    {
                        // Already registered by a race with another thread.
                    }
                }

                if (scope.WriterDispatch.TryGetValue(messageType, out invoker))
                {
                    return invoker;
                }
            }
            else
            {
                ProtocolScope? owner = ProtocolScope.FindOwner(messageType);
                if (owner is not null)
                {
                    throw ProtocolScope.CreateTypeOwnershipException(scope, messageType, owner, "serialize");
                }
            }

            // Naming MessageSerializer here would send a scoped caller into the default scope, where the same type is still missing
            // and the same exception comes back, so the advice has to land where the frame will actually be written.
            string registrationTarget = ReferenceEquals(scope, ProtocolScope.Default)
                ? "MessageSerializer"
                : $"ProtocolScope.For(\"{scope.ProtocolId.Value}\")";

            throw new InvalidOperationException(
                $"Type '{messageType.FullName}' is not registered for serialization. " +
                $"Ensure the type is generated via MessageProtocol.CodeGenerator and referenced so its ModuleInitializer runs, " +
                $"or call {registrationTarget}.RegisterType(typeof({messageType.Name})) manually.");
        }
    }
}
