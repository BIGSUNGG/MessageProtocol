using System;
using System.Buffers;
using System.IO;

namespace MessageProtocol.Serialize
{
    public static partial class MessageSerializer
    {
        /// <summary>Largest frame this library can materialize — the same array limit the writer enforces.</summary>
        const int MaxFrameBytes = 0X7FEFFFFF;

        /// <summary>
        /// Deserializes a whole frame held in a <see cref="ReadOnlySequence{T}"/>. A single-segment sequence is read in place
        /// (no copy); a segmented one is linearized once into an ArrayPool buffer, which is returned before the call ends.
        /// The sequence is the frame — its length is the caller-owned boundary contract.
        /// </summary>
        public static T Deserialize<T>(ReadOnlySequence<byte> data) where T : IMessageSerializable<T>
        {
            if (data.Length == 0) throw new ArgumentException("Message data is empty.", nameof(data));
            if (data.IsSingleSegment)
            {
                return Deserialize<T>(data.First.Span);
            }

            return DeserializeSegmented<T>(data);
        }

        static T DeserializeSegmented<T>(ReadOnlySequence<byte> data) where T : IMessageSerializable<T>
        {
            int length = CheckedFrameLength(data.Length);
            var buffer = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                data.CopyTo(buffer);
                return Deserialize<T>(new ReadOnlySpan<byte>(buffer, 0, length));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>object dispatch streaming deserialize: routes like <see cref="Deserialize(ReadOnlySpan{byte})"/>.</summary>
        public static object Deserialize(ReadOnlySequence<byte> data)
        {
            if (data.Length == 0) throw new ArgumentException("Message data is empty.", nameof(data));
            if (data.IsSingleSegment)
            {
                return Deserialize(data.First.Span);
            }

            int length = CheckedFrameLength(data.Length);
            var buffer = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                data.CopyTo(buffer);
                return Deserialize(new ReadOnlySpan<byte>(buffer, 0, length));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>
        /// Non-throwing partial-frame entry: <paramref name="frameLength"/> is the caller-owned frame boundary (the wire has no
        /// length prefix). When the sequence holds fewer bytes, nothing is parsed and <see cref="DeserializeStatus.NeedMoreData"/>
        /// is returned with <paramref name="bytesNeeded"/>; when it holds at least that many, exactly the first
        /// <paramref name="frameLength"/> bytes are parsed and the rest (a following frame) is left to the caller.
        /// A declared length above the maximum frame size is a caller bug and throws
        /// <see cref="ArgumentOutOfRangeException"/> before any state is reported, so <paramref name="bytesNeeded"/> stays a
        /// within-cap count.
        /// </summary>
        public static DeserializeStatus TryDeserialize<T>(
            ReadOnlySequence<byte> data,
            int frameLength,
            out T message,
            out long bytesNeeded) where T : IMessageSerializable<T>
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, "Frame length must be positive.");
            if (frameLength > MaxFrameBytes) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, $"Frame length must not exceed {MaxFrameBytes} bytes.");
            if (data.Length < frameLength)
            {
                message = default!;
                bytesNeeded = frameLength - data.Length;
                return DeserializeStatus.NeedMoreData;
            }

            message = Deserialize<T>(data.Slice(0, frameLength));
            bytesNeeded = 0;
            return DeserializeStatus.Success;
        }

        /// <summary>object dispatch variant of <see cref="TryDeserialize{T}(ReadOnlySequence{byte}, int, out T, out long)"/> — same frame-size cap.</summary>
        public static DeserializeStatus TryDeserialize(
            ReadOnlySequence<byte> data,
            int frameLength,
            out object? message,
            out long bytesNeeded)
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, "Frame length must be positive.");
            if (frameLength > MaxFrameBytes) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, $"Frame length must not exceed {MaxFrameBytes} bytes.");
            if (data.Length < frameLength)
            {
                message = null;
                bytesNeeded = frameLength - data.Length;
                return DeserializeStatus.NeedMoreData;
            }

            message = Deserialize(data.Slice(0, frameLength));
            bytesNeeded = 0;
            return DeserializeStatus.Success;
        }

        /// <summary>
        /// Generic path: deserializes a frame from a stream starting at its current position, reading to the end of the stream.
        /// Meant for file/archive streams that end at the frame boundary; for a live connection use
        /// <see cref="DeserializeFromStream{T}(Stream, int)"/> or <see cref="MessageStreamReader"/> so a partial frame is not read as EOF.
        /// </summary>
        public static T DeserializeFromStream<T>(Stream stream) where T : IMessageSerializable<T>
        {
            return DeserializeFrame<T>(stream, frameLength: -1);
        }

        /// <summary>
        /// Generic path: reads exactly <paramref name="frameLength"/> bytes from the stream's current position and deserializes them.
        /// A stream that ends first throws <see cref="EndOfStreamException"/> — the length is a caller-declared boundary, so a
        /// short stream is a broken frame, not a "need more data" signal. Use <see cref="MessageStreamReader"/> to ask for more.
        /// </summary>
        public static T DeserializeFromStream<T>(Stream stream, int frameLength) where T : IMessageSerializable<T>
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, "Frame length must be positive.");
            if (frameLength > MaxFrameBytes) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, $"Frame length must not exceed {MaxFrameBytes} bytes.");
            return DeserializeFrame<T>(stream, frameLength);
        }

        /// <summary>object dispatch variant of <see cref="DeserializeFromStream{T}(Stream)"/>.</summary>
        public static object DeserializeFromStream(Stream stream)
        {
            return DeserializeFrame(stream, frameLength: -1);
        }

        /// <summary>object dispatch variant of <see cref="DeserializeFromStream{T}(Stream, int)"/>.</summary>
        public static object DeserializeFromStream(Stream stream, int frameLength)
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, "Frame length must be positive.");
            if (frameLength > MaxFrameBytes) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, $"Frame length must not exceed {MaxFrameBytes} bytes.");
            return DeserializeFrame(stream, frameLength);
        }

        static T DeserializeFrame<T>(Stream stream, int frameLength) where T : IMessageSerializable<T>
        {
            var (buffer, length) = ReadFrame(stream, frameLength);
            try
            {
                return Deserialize<T>(new ReadOnlySpan<byte>(buffer, 0, length));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        static object DeserializeFrame(Stream stream, int frameLength)
        {
            var (buffer, length) = ReadFrame(stream, frameLength);
            try
            {
                return Deserialize(new ReadOnlySpan<byte>(buffer, 0, length));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>Reads exactly <paramref name="frameLength"/> bytes, or everything to EOF when it is negative. Returns a rented buffer.</summary>
        internal static (byte[] Buffer, int Length) ReadFrame(Stream stream, int frameLength)
        {
            if (stream is null) throw new ArgumentNullException(nameof(stream));
            if (frameLength == 0) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, "Frame length must be positive.");

            int initialCapacity = frameLength > 0 ? frameLength : MessageWireFormat.DefaultStreamCapacity;
            var buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
            int total = 0;
            try
            {
                if (frameLength > 0)
                {
                    while (total < frameLength)
                    {
                        int read = stream.Read(buffer, total, frameLength - total);
                        if (read == 0)
                        {
                            throw new EndOfStreamException(
                                $"Stream ended after {total} of {frameLength} frame bytes; the frame is incomplete.");
                        }
                        total += read;
                    }
                }
                else
                {
                    while (true)
                    {
                        if (total == buffer.Length)
                        {
                            int grown = buffer.Length > MaxFrameBytes / 2 ? MaxFrameBytes : buffer.Length * 2;
                            if (grown <= total)
                            {
                                throw new ArgumentException($"Stream frame exceeds the maximum of {MaxFrameBytes} bytes.", nameof(stream));
                            }
                            var larger = ArrayPool<byte>.Shared.Rent(grown);
                            Buffer.BlockCopy(buffer, 0, larger, 0, total);
                            ArrayPool<byte>.Shared.Return(buffer);
                            buffer = larger;
                        }

                        int read = stream.Read(buffer, total, buffer.Length - total);
                        if (read == 0) return (buffer, total);
                        total += read;
                    }
                }

                return (buffer, total);
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(buffer);
                throw;
            }
        }

        static int CheckedFrameLength(long length)
        {
            if (length > MaxFrameBytes)
            {
                throw new ArgumentException($"Frame of {length} bytes exceeds the maximum of {MaxFrameBytes} bytes.", "data");
            }
            return (int)length;
        }
    }
}
