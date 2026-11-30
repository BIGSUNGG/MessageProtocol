using System;
using System.Buffers;

namespace MessageProtocol.Serialize
{
    public static partial class MessageSerializer
    {
        /// <summary>
        /// Generic streaming serialize: writes the frame straight into <paramref name="bufferWriter"/> through a
        /// <see cref="MessageBufferWriter"/> sink, so no frame-sized intermediate byte[] is rented or copied.
        /// The bytes are identical to <see cref="Serialize{T}(T)"/>. The sink receives a completed frame, or nothing on failure.
        /// </summary>
        /// <param name="message">Message instance (must not be null).</param>
        /// <param name="bufferWriter">Destination (PipeWriter, ArrayBufferWriter, …). It stays caller-owned.</param>
        public static void Serialize<T>(T message, IBufferWriter<byte> bufferWriter) where T : IMessageSerializable<T>
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            if (bufferWriter is null) throw new ArgumentNullException(nameof(bufferWriter));
            var serialize = SerializerCache<T>.Serialize;
            if (serialize is null) ThrowMissingSerialize<T>();

            var writer = MessageBufferWriter.Create(bufferWriter);
            try
            {
                serialize!(message, ref writer);
                writer.Complete();
            }
            finally
            {
                // Discards an uncommitted tail: a failed frame must not leave a half-written chunk in the sink.
                writer.Dispose();
            }
        }

        /// <summary>object dispatch streaming serialize: routes by runtime type like <see cref="Serialize(object)"/>.</summary>
        public static void Serialize(object message, IBufferWriter<byte> bufferWriter)
        {
            Serialize(ProtocolScope.Default, message, bufferWriter);
        }

        internal static void Serialize(ProtocolScope scope, object message, IBufferWriter<byte> bufferWriter)
        {
            if (message is null) throw new ArgumentNullException(nameof(message));
            if (bufferWriter is null) throw new ArgumentNullException(nameof(bufferWriter));
            var invoker = GetWriterInvoker(scope, message.GetType());

            var writer = MessageBufferWriter.Create(bufferWriter);
            try
            {
                invoker(message, ref writer);
                writer.Complete();
            }
            finally
            {
                writer.Dispose();
            }
        }
    }
}
