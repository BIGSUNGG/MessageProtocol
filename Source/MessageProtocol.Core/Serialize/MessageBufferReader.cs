using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace MessageProtocol.Serialize
{
    /// <summary>
    /// Forward-only ReadOnlySpan-based buffer reader. Reads past the end throw <see cref="EndOfStreamException"/>.
    /// </summary>
    public ref struct MessageBufferReader
    {
        /// <summary>
        /// Default nesting depth limit for deserialization. Stops an untrusted peer from packing deep nesting into a small
        /// frame to exhaust the recursion stack (stack overflow — uncatchable, kills the process immediately) (Known-Issues KI-14).
        /// Can be raised per reader via <see cref="MessageBufferReader(ReadOnlySpan{byte}, int)"/>.
        /// </summary>
        public const int DefaultMaxNestingDepth = 64;

        /// <summary>
        /// Default element-count limit applied by <see cref="ReadCollectionLength"/> to collection members whose elements are
        /// not a single fixed wire byte — arrays of anything but <c>byte</c>/<c>sbyte</c>, <c>List&lt;T&gt;</c> of those, and the
        /// 3.4.0 Dictionary/HashSet members. A frame can claim a huge count with a few bytes; the count is
        /// checked against this limit before anything is allocated, so corruption fails fast instead of trying to allocate
        /// (ADR-0012). Raise it per reader via <see cref="MessageBufferReader(ReadOnlySpan{byte}, int, int)"/> for legitimately
        /// larger collections; a frame above the limit always throws <see cref="System.IO.InvalidDataException"/>.
        /// <para>
        /// Collections of a single fixed wire byte (<c>byte[]</c>, <c>sbyte[]</c>, <c>List&lt;byte&gt;</c>) do <b>not</b> use this
        /// limit: their count cannot amplify allocation beyond the frame length, so the frame bounds them instead
        /// (<see cref="ReadFrameBoundedCollectionLength"/>).
        /// </para>
        /// </summary>
        public const int DefaultMaxCollectionLength = 1_000_000;

        ReadOnlySpan<byte> _buffer;
        int _position;
        int _depth;
        int _maxNestingDepth;
        int _maxCollectionLength;

        public MessageBufferReader(ReadOnlySpan<byte> buffer)
            : this(buffer, DefaultMaxNestingDepth)
        {
        }

        /// <param name="buffer">The payload buffer to read.</param>
        /// <param name="maxNestingDepth">
        /// Nesting depth limit for deserialization. An escape hatch for callers with legitimately deep object graphs;
        /// the value must stay below the thread stack size (one stack frame per level). Values of 0 or less are rejected.
        /// </param>
        public MessageBufferReader(ReadOnlySpan<byte> buffer, int maxNestingDepth)
            : this(buffer, maxNestingDepth, DefaultMaxCollectionLength)
        {
        }

        /// <param name="buffer">The payload buffer to read.</param>
        /// <param name="maxNestingDepth">Nesting depth limit; values of 0 or less are rejected.</param>
        /// <param name="maxCollectionLength">
        /// Element-count limit for <see cref="ReadCollectionLength"/> (arrays, List and Dictionary/HashSet members); values of
        /// 0 or less are rejected. Null (-1) is always accepted, and an explicit <c>int.MaxValue</c> disables the limit.
        /// </param>
        public MessageBufferReader(ReadOnlySpan<byte> buffer, int maxNestingDepth, int maxCollectionLength)
        {
            if (maxNestingDepth <= 0) ThrowInvalidMaxNestingDepth(maxNestingDepth);
            if (maxCollectionLength <= 0) ThrowInvalidMaxCollectionLength(maxCollectionLength);
            _buffer = buffer;
            _position = 0;
            _depth = 0;
            _maxNestingDepth = maxNestingDepth;
            _maxCollectionLength = maxCollectionLength;
        }

        public int Position => _position;
        public int Remaining => _buffer.Length - _position;
        public ReadOnlySpan<byte> UnreadSpan => _buffer.Slice(_position);

        /// <summary>Maximum nesting depth this reader allows.</summary>
        public int MaxNestingDepth => _maxNestingDepth;

        /// <summary>Element-count limit this reader applies to <see cref="ReadCollectionLength"/>.</summary>
        public int MaxCollectionLength => _maxCollectionLength;

        /// <summary>Current nesting depth — managed by <see cref="EnterNestedObject"/> and <see cref="LeaveNestedObject"/>.</summary>
        public int NestingDepth => _depth;

        /// <summary>
        /// Marks the start of a nested object read. Throws <see cref="InvalidDataException"/> once the limit is reached
        /// (illegal wire content — distinct from the <see cref="EndOfStreamException"/> boundary violation). Generated code and
        /// <c>DeserializeFromReader</c> call this at every recursion point.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnterNestedObject()
        {
            if (_depth >= _maxNestingDepth) ThrowNestingTooDeep(_maxNestingDepth);
            _depth++;
        }

        /// <summary>
        /// Marks the end of a nested object read. An unmatched call (e.g. an exception mid-read) only inflates the depth,
        /// so the guard fails in the safe direction — a reader that threw is positioned mid-object and must not be reused.
        /// Clamped at 0 so depth never goes negative (a negative depth would disable the limit).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void LeaveNestedObject()
        {
            if (_depth > 0) _depth--;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte ReadByte()
        {
            if ((uint)_position >= (uint)_buffer.Length) ThrowEndOfBuffer();
            return _buffer[_position++];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public sbyte ReadSByte() => (sbyte)ReadByte();

        /// <summary>
        /// Reads a boolean. Only 0 (false) and 1 (true) are legal wire values — every other byte is corrupt data and is
        /// rejected with <see cref="InvalidDataException"/> (Improvement-Review RG-07). WriteBoolean emits 0/1 only, so
        /// frames produced by a writer always read back.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool ReadBoolean()
        {
            byte value = ReadByte();
            if (value > 1) ThrowInvalidBoolean(value);
            return value != 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public short ReadInt16()
        {
            EnsureRemaining(2);
            short value = BinaryPrimitives.ReadInt16LittleEndian(_buffer.Slice(_position));
            _position += 2;
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ushort ReadUInt16()
        {
            EnsureRemaining(2);
            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.Slice(_position));
            _position += 2;
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ReadInt32()
        {
            EnsureRemaining(4);
            int value = BinaryPrimitives.ReadInt32LittleEndian(_buffer.Slice(_position));
            _position += 4;
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint ReadUInt32()
        {
            EnsureRemaining(4);
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(_buffer.Slice(_position));
            _position += 4;
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public long ReadInt64()
        {
            EnsureRemaining(8);
            long value = BinaryPrimitives.ReadInt64LittleEndian(_buffer.Slice(_position));
            _position += 8;
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong ReadUInt64()
        {
            EnsureRemaining(8);
            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(_buffer.Slice(_position));
            _position += 8;
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ReadSingle()
        {
            EnsureRemaining(4);
            float value = BinaryPrimitivesCompat.ReadSingleLittleEndian(_buffer.Slice(_position));
            _position += 4;
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double ReadDouble()
        {
            EnsureRemaining(8);
            double value = BinaryPrimitivesCompat.ReadDoubleLittleEndian(_buffer.Slice(_position));
            _position += 8;
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public char ReadChar() => (char)ReadUInt16();

        /// <summary>Restores the 16 bytes written by WriteDecimal in GetBits order (lo, mid, hi, flags).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public decimal ReadDecimal()
        {
            EnsureRemaining(16);
            var span = _buffer.Slice(_position);
            int lo = BinaryPrimitives.ReadInt32LittleEndian(span);
            int mid = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(4));
            int hi = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(8));
            int flags = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(12));
            // flags contract: bit 31 sign, bits 16–23 scale (0–28), the rest reserved (0). Violations are rejected — a bad scale causes a stack buffer overflow in DecCalc arithmetic (process crash).
            uint f = (uint)flags;
            if ((f & 0x7F00FFFFu) != 0 || ((f >> 16) & 0xFFu) > 28u)
            {
                throw new InvalidDataException("Invalid decimal wire bits.");
            }
            _position += 16;

            Span<decimal> temp = stackalloc decimal[1];
            Span<int> raw = MemoryMarshal.Cast<decimal, int>(temp);
            raw[0] = flags;
            raw[1] = hi;
            raw[2] = lo;
            raw[3] = mid;
            return temp[0];
        }

        /// <summary>Returns a view of the next <paramref name="length"/> bytes and advances the read position.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ReadOnlySpan<byte> ReadBytes(int length)
        {
            EnsureRemaining(length);
            var span = _buffer.Slice(_position, length);
            _position += length;
            return span;
        }

        /// <summary>Reads an int32 length-prefixed string. -1 means null, 0 means empty. Invalid UTF-8 is rejected as corrupt wire data.</summary>
        public string? ReadString()
        {
            int length = ReadInt32();
            if (length == -1) return null;
            // The only null contract is -1. Other negative values (-2 … int.MinValue) are corrupt length prefixes and must not be
            // transmuted into null and silently passed (Known-Issues KI-6).
            if (length < -1)
            {
                throw new InvalidDataException("String length prefix is negative but not -1.");
            }
            if (length == 0) return string.Empty;
            try
            {
                return StrictUtf8.GetString(ReadBytes(length));
            }
            catch (DecoderFallbackException exception)
            {
                // Reports illegal wire content, distinct from a boundary violation (EndOfStreamException) — same policy as ReadDecimal KI-15.
                throw new InvalidDataException("String payload is not valid UTF-8.", exception);
            }
        }

        // Silently swapping invalid bytes for U+FFFD would let corrupt packets decode without a trace, so a strict fallback rejects them (Known-Issues KI-20).
        static readonly Encoding StrictUtf8 = Encoding.GetEncoding(65001, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

        /// <summary>
        /// Reads the element count of a collection member (array, List, Dictionary, HashSet), applying the same null and
        /// negative policy as the string length prefix: -1 means null, any other negative value is corrupt, and a count above
        /// <see cref="MaxCollectionLength"/> is rejected **before** anything is allocated (ADR-0012). Every generated
        /// collection read whose elements are not a single fixed wire byte goes through this member, so the limit protects those
        /// collection shapes (MP-SEC-002). Byte-element collections use <see cref="ReadFrameBoundedCollectionLength"/> instead.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ReadCollectionLength()
        {
            int length = ReadCollectionPrefix();
            if (length > _maxCollectionLength)
            {
                ThrowCollectionLengthExceedsMax(length, _maxCollectionLength);
            }

            return length;
        }

        /// <summary>
        /// Reads the element count of a collection whose elements are one fixed wire byte — <c>byte[]</c>, <c>sbyte[]</c>,
        /// <c>List&lt;byte&gt;</c>, and <c>List&lt;sbyte&gt;</c>. Null and negative prefixes follow the same policy as
        /// <see cref="ReadCollectionLength"/>, but the count is bounded by the bytes left in the frame instead of
        /// <see cref="MaxCollectionLength"/>: a count above <see cref="Remaining"/> is rejected with
        /// <see cref="EndOfStreamException"/> before anything is allocated.
        /// <para>
        /// The frame is the limit because these elements are one wire byte each, so an allocation of the count can never be
        /// larger than the frame the receiver already holds. A count above the remaining bytes can never be decoded, so
        /// rejecting it here also keeps a hand-written read (one that allocates from this count) from amplifying a 4-byte
        /// prefix into a multi-gigabyte allocation. The generated read checks the same bound again, so its behavior is
        /// unchanged. Applying the count cap to these element types rejected legal large binary payloads (a 1,000,000+ byte
        /// array crossing the 1,000,000-element default), which is the 3.6.3 regression this member fixes in 3.6.4. Every
        /// other element type keeps the cap, because there the count is not bounded by the frame. <c>Memory&lt;byte&gt;</c>
        /// and <c>ReadOnlyMemory&lt;byte&gt;</c> members are not supported (MSGPROT006), so they have no form here.
        /// </para>
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ReadFrameBoundedCollectionLength()
        {
            int length = ReadCollectionPrefix();
            if (length > Remaining)
            {
                // One wire byte per element, so a legal frame always has length <= Remaining; reject before a hand-written read allocates (MP-SEC-003).
                throw new EndOfStreamException("Collection length prefix exceeds the remaining buffer.");
            }

            return length;
        }

        // -1 is null and any other negative value is corrupt for every collection shape; only the count cap differs by caller.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        int ReadCollectionPrefix()
        {
            int length = ReadInt32();
            if (length == MessageProtocol.MessageWireFormat.NullSizedPayloadLength)
            {
                return length;
            }

            if (length < 0)
            {
                throw new InvalidDataException("Collection length prefix is negative but not -1. The payload is corrupt.");
            }

            return length;
        }

        /// <summary>Reads a ZigZag + LEB128 varint written by <see cref="MessageBufferWriter.WriteVarInt"/>.</summary>
        public int ReadVarInt()
        {
            uint raw = ReadVarUInt();
            return (int)(raw >> 1) ^ -(int)(raw & 1);
        }

        /// <summary>Reads an unsigned LEB128 varint. Rejects more than 5 bytes or high bits set in the last byte (overflow).</summary>
        public uint ReadVarUInt()
        {
            uint result = 0;
            for (int index = 0; index < 5; index++)
            {
                byte value = ReadByte();
                // The 5th byte carries only 4 value bits; anything above that (or a continuation bit) cannot fit in uint.
                if (index == 4 && value > 0x0F) ThrowInvalidVarInt(5);
                result |= (uint)(value & 0x7F) << (index * 7);
                if (value < 0x80) return result;
            }

            // Every byte carried a continuation bit; the 5th one already failed the width check above, so this is only here
            // because the compiler cannot prove the loop returns.
            ThrowInvalidVarInt(5);
            return 0;
        }

        /// <summary>Reads a ZigZag + LEB128 varint written by <see cref="MessageBufferWriter.WriteVarLong"/>.</summary>
        public long ReadVarLong()
        {
            ulong raw = ReadVarULong();
            return (long)(raw >> 1) ^ -(long)(raw & 1);
        }

        /// <summary>Reads an unsigned LEB128 varint. Rejects more than 10 bytes or high bits set in the last byte (overflow).</summary>
        public ulong ReadVarULong()
        {
            ulong result = 0;
            for (int index = 0; index < 10; index++)
            {
                byte value = ReadByte();
                // The 10th byte carries the single remaining bit.
                if (index == 9 && value > 0x01) ThrowInvalidVarInt(10);
                result |= (ulong)(value & 0x7F) << (index * 7);
                if (value < 0x80) return result;
            }

            // Same shape as ReadVarUInt: the 10th byte's width check already rejects a continuation bit there.
            ThrowInvalidVarInt(10);
            return 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Skip(int count)
        {
            // A negative Skip rewinds the position, allowing already-consumed bytes to be read again — a forward-only contract violation (Known-Issues KI-21).
            if (count < 0) ThrowNegativeCount(count);
            EnsureRemaining(count);
            _position += count;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void EnsureRemaining(int count)
        {
            if ((uint)(_position + count) > (uint)_buffer.Length)
            {
                ThrowEndOfBuffer();
            }
        }

        static void ThrowEndOfBuffer()
        {
            throw new EndOfStreamException("Attempted to read past the end of the buffer.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowNegativeCount(int count)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "Count must not be negative.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowInvalidBoolean(byte value)
        {
            throw new InvalidDataException(
                $"Boolean wire byte 0x{value:X2} ({value}) is not valid; expected 0 or 1. The payload is corrupt.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowNestingTooDeep(int maxNestingDepth)
        {
            throw new InvalidDataException(
                $"Nested object depth exceeds the maximum of {maxNestingDepth}. " +
                $"The payload is corrupt or hostile; construct the reader with " +
                $"'new MessageBufferReader(buffer, maxNestingDepth)' if this graph is legitimately deeper.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowInvalidMaxNestingDepth(int maxNestingDepth)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxNestingDepth), maxNestingDepth, "Max nesting depth must be positive.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowInvalidMaxCollectionLength(int maxCollectionLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxCollectionLength), maxCollectionLength, "Max collection length must be positive.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowCollectionLengthExceedsMax(int length, int maxCollectionLength)
        {
            throw new InvalidDataException(
                $"Collection length {length} exceeds the maximum of {maxCollectionLength}. " +
                $"The payload is corrupt or hostile; construct the reader with " +
                $"'new MessageBufferReader(buffer, maxNestingDepth, maxCollectionLength)' if this collection is legitimately larger.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowInvalidVarInt(int maxBytes)
        {
            throw new InvalidDataException(
                $"Varint payload does not fit in {maxBytes} bytes (bytes set beyond the value width, or a continuation bit past the last byte). The payload is corrupt.");
        }
    }
}
