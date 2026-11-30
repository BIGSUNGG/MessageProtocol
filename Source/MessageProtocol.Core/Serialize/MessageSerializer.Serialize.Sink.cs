using System;
using System.Buffers;

namespace MessageProtocol.Serialize
{
    public static partial class MessageSerializer
    {
        /// <summary>
        /// Generic sink serialize: the frame is built in a pooled scratch buffer and copied into
        /// <paramref name="bufferWriter"/> in one write once it is complete, so a serialization failure leaves
        /// <b>no bytes</b> in the sink. The bytes are identical to <see cref="Serialize{T}(T)"/>. The scratch buffer
        /// comes from <c>ArrayPool&lt;byte&gt;.Shared</c> and is returned, so steady-state calls (sink capacity already
        /// reserved) allocate nothing on the GC heap; the frame is copied exactly once into the sink.
        /// For the caller-committed streaming path — chunks reach the sink as they fill, so an aborted frame can leave
        /// its already-committed prefix behind — use <see cref="MessageBufferWriter.Create(IBufferWriter{byte}, int)"/>.
        /// </summary>
        /// <param name="message">Message instance (must not be null).</param>
        /// <param name="bufferWriter">Destination (PipeWriter, ArrayBufferWriter, …). It stays caller-owned.</param>
        public static void Serialize<T>(T message, IBufferWriter<byte> bufferWriter) where T : IMessageSerializable<T>
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            if (bufferWriter is null) throw new ArgumentNullException(nameof(bufferWriter));
            var serialize = SerializerCache<T>.Serialize;
            if (serialize is null) ThrowMissingSerialize<T>();

            var writer = MessageBufferWriter.Create();
            try
            {
                serialize!(message, ref writer);
                // The frame is complete; a failed serialization throws before this line and the sink stays untouched.
                bufferWriter.Write(writer.WrittenReadOnlySpan);
            }
            finally
            {
                writer.Dispose();
            }
        }

        /// <summary>object dispatch streaming serialize: routes by runtime type like <see cref="Serialize(object)"/>.</summary>
        public static void Serialize(object message, IBufferWriter<byte> bufferWriter)
        {
            Serialize(ProtocolScope.Default, message, bufferWriter);
        }

        /// <summary>
        /// Scope-aware object dispatch with the same all-or-nothing sink contract as the generic overload:
        /// the finished frame is written in one call, so a failure leaves no partial frame in
        /// <paramref name="bufferWriter"/>.
        /// </summary>
        internal static void Serialize(ProtocolScope scope, object message, IBufferWriter<byte> bufferWriter)
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            if (bufferWriter is null) throw new ArgumentNullException(nameof(bufferWriter));
            var invoker = GetWriterInvoker(scope, message.GetType());

            var writer = MessageBufferWriter.Create();
            try
            {
                invoker(message, ref writer);
                bufferWriter.Write(writer.WrittenReadOnlySpan);
            }
            finally
            {
                writer.Dispose();
            }
        }
    }
}
