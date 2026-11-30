using System;
using System.Buffers;
using System.IO;

namespace MessageProtocol.Serialize
{
    /// <summary>
    /// Incremental frame reader over a <see cref="Stream"/>: asks the stream only for the bytes the pending frame still needs
    /// and reports <see cref="DeserializeStatus.NeedMoreData"/> (never an exception) when the stream has none yet.
    /// </summary>
    /// <remarks>
    /// A frame boundary is caller-owned — the wire carries no length prefix — so each call supplies <c>frameLength</c>.
    /// Bytes read for a frame are retained in a pooled buffer across calls, so a stream that returns fewer bytes than
    /// requested (a live connection) loses nothing. A completed frame is deserialized and its bytes are released before the
    /// method returns; a deserialization failure also consumes that frame's bytes, leaving the reader at the next boundary.
    /// A closed stream (read returns 0) is reported as <see cref="DeserializeStatus.NeedMoreData"/>, not as an error: this reader
    /// cannot tell end-of-stream from "nothing arrived yet". Track the transport's completion yourself (socket close, EOF on the
    /// owning connection) to distinguish them; a frame the stream never completes stays pending.
    /// </remarks>
    public sealed class MessageStreamReader : IDisposable
    {
        const int MaxFrameBytes = 0X7FEFFFFF;

        readonly Stream _stream;
        readonly bool _leaveOpen;
        byte[] _buffer;
        int _buffered;
        int _pendingFrameLength;
        bool _disposed;

        /// <param name="stream">Source stream; positioned at the first frame byte.</param>
        /// <param name="leaveOpen">True to keep <paramref name="stream"/> open when this reader is disposed (default: this reader owns it).</param>
        /// <param name="initialCapacity">Initial pooled buffer size; it grows to the largest frame requested.</param>
        public MessageStreamReader(Stream stream, bool leaveOpen = false, int initialCapacity = 256)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _leaveOpen = leaveOpen;
            _buffer = initialCapacity > 0 ? ArrayPool<byte>.Shared.Rent(initialCapacity) : Array.Empty<byte>();
        }

        /// <summary>Bytes of the pending frame already held in the internal buffer.</summary>
        public int BufferedBytes => _buffered;

        /// <summary>Bytes still missing for the pending frame; 0 when no frame is partially read.</summary>
        public int NeededBytes => _pendingFrameLength == 0 ? 0 : _pendingFrameLength - _buffered;

        /// <summary>
        /// Tries to read and deserialize one frame of exactly <paramref name="frameLength"/> bytes. Returns
        /// <see cref="DeserializeStatus.NeedMoreData"/> when the stream has no more bytes yet — including when the stream has
        /// reached EOF, which this reader cannot distinguish from a delay; the bytes already read are kept, so the next call
        /// resumes the same frame. The same <paramref name="frameLength"/> must be passed until the frame completes.
        /// </summary>
        public DeserializeStatus TryReadFrame<T>(int frameLength, out T message) where T : IMessageSerializable<T>
        {
            if (ReadFrameBytes(frameLength) == DeserializeStatus.NeedMoreData)
            {
                message = default!;
                return DeserializeStatus.NeedMoreData;
            }

            try
            {
                message = MessageSerializer.Deserialize<T>(new ReadOnlySpan<byte>(_buffer, 0, frameLength));
            }
            finally
            {
                ReleaseFrame();
            }
            return DeserializeStatus.Success;
        }

        /// <summary>object dispatch variant of <see cref="TryReadFrame{T}(int, out T)"/>.</summary>
        public DeserializeStatus TryReadFrame(int frameLength, out object? message)
        {
            if (ReadFrameBytes(frameLength) == DeserializeStatus.NeedMoreData)
            {
                message = null;
                return DeserializeStatus.NeedMoreData;
            }

            try
            {
                message = MessageSerializer.Deserialize(new ReadOnlySpan<byte>(_buffer, 0, frameLength));
            }
            finally
            {
                ReleaseFrame();
            }
            return DeserializeStatus.Success;
        }

        DeserializeStatus ReadFrameBytes(int frameLength)
        {
            ThrowIfDisposed();
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, "Frame length must be positive.");
            if (frameLength > MaxFrameBytes) throw new ArgumentOutOfRangeException(nameof(frameLength), frameLength, $"Frame length must not exceed {MaxFrameBytes} bytes.");
            if (_pendingFrameLength != 0 && _pendingFrameLength != frameLength)
            {
                throw new InvalidOperationException(
                    $"A {_pendingFrameLength}-byte frame is partially read; keep passing that length until it completes (requested {frameLength}).");
            }

            _pendingFrameLength = frameLength;
            EnsureCapacity(frameLength);
            while (_buffered < frameLength)
            {
                int read = _stream.Read(_buffer, _buffered, frameLength - _buffered);
                if (read == 0) return DeserializeStatus.NeedMoreData;
                _buffered += read;
            }
            return DeserializeStatus.Success;
        }

        void ReleaseFrame()
        {
            _buffered = 0;
            _pendingFrameLength = 0;
        }

        void EnsureCapacity(int size)
        {
            if (_buffer.Length >= size) return;
            int capacity = _buffer.Length == 0 ? MessageWireFormat.DefaultStreamCapacity : _buffer.Length;
            while (capacity < size)
            {
                capacity = capacity > MaxFrameBytes / 2 ? size : capacity * 2;
            }

            var larger = ArrayPool<byte>.Shared.Rent(capacity);
            if (_buffered > 0) Buffer.BlockCopy(_buffer, 0, larger, 0, _buffered);
            if (_buffer.Length > 0) ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = larger;
        }

        void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MessageStreamReader));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_buffer.Length > 0)
            {
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = Array.Empty<byte>();
            }
            _buffered = 0;
            _pendingFrameLength = 0;
            if (!_leaveOpen) _stream.Dispose();
        }
    }
}
