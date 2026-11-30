using System.Buffers.Binary;
using MessageProtocol;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// KI-13 regression: when a collection length/count prefix exceeds the remaining bytes, throw before
/// allocating, blocking oversized allocations (OOM DoS) from malicious frames.
/// </summary>
public class CollectionGuardTests
{
    [Fact]
    public void fixed_size_list_count_above_the_default_cap_throws_before_allocation()
    {
        // MP-SEC-002: List<byte-count> takes the same path, so the cap applies to the List read as well.
        byte[] bytes = MessageSerializer.Serialize(new AllTypesMessage { Samples = new List<double> { 1.5, 2.5 } });
        // count (2) + little-endian bytes of first element 1.5
        int offset = FindPattern(bytes, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xF8, 0x3F });
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), MessageBufferReader.DefaultMaxCollectionLength + 1);

        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<AllTypesMessage>(bytes));
        Assert.Contains("exceeds the maximum of 1000000", ex.Message);
    }

    [Fact]
    public void variable_size_array_count_above_the_default_cap_throws_before_allocation()
    {
        byte[] bytes = MessageSerializer.Serialize(new AllTypesMessage { Tags = new[] { "a" } });
        // count (1) + string "a" pattern (length 1 + 0x61)
        int offset = FindPattern(bytes, new byte[] { 1, 0, 0, 0, 1, 0, 0, 0, (byte)'a' });
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), MessageBufferReader.DefaultMaxCollectionLength + 1);

        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<AllTypesMessage>(bytes));
        Assert.Contains("exceeds the maximum of 1000000", ex.Message);
    }

    [Fact]
    public void fixed_size_array_length_above_the_default_cap_throws_before_allocation()
    {
        // MP-SEC-002: a fixed-size array of a multi-byte element reads its length through ReadCollectionLength, so the cap
        // rejects an oversized prefix before the remaining-buffer check sees it (that check is covered by the within-cap
        // shapes test below). The element is int, not byte: byte[]/sbyte[] are frame-bounded since 3.6.4, and int[] exists in
        // the fixtures only as a nested member (the golden catalog is frozen, so a new top-level int[] member is not an option).
        byte[] bytes = MessageSerializer.Serialize(
            new JaggedArrayMessage { Grid = new[] { new int[MessageBufferReader.DefaultMaxCollectionLength + 1] } });

        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<JaggedArrayMessage>(bytes));
        Assert.Contains("exceeds the maximum of 1000000", ex.Message);
    }

    [Fact]
    public void byte_array_payload_above_the_default_cap_round_trips()
    {
        // 3.6.3 regression: the count cap covered byte[] too, so a legal 1 MB+ binary payload — DS_RPC serializes every call
        // parameter as byte[] — was rejected as a corrupt frame and the session dropped. One fixed wire byte per element is
        // bounded by the frame the receiver already holds, so this payload must round-trip whatever DefaultMaxCollectionLength is.
        byte[] payload = new byte[1_500_000];
        for (int i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(i * 31);
        }

        byte[] frame = MessageSerializer.Serialize(new AllTypesMessage { Blob = payload });
        Assert.True(
            frame.Length > MessageBufferReader.DefaultMaxCollectionLength,
            "The frame must actually exceed the element-count cap, otherwise this is not the regression.");

        var roundTrip = MessageSerializer.Deserialize<AllTypesMessage>(frame);

        Assert.Equal(payload.Length, roundTrip.Blob!.Length);
        Assert.Equal(payload, roundTrip.Blob);
    }

    [Fact]
    public void byte_list_payload_above_the_default_cap_round_trips()
    {
        // Same exemption on the List/IList<byte> read (the non-CollectionsMarshal bulk branch for IList<byte>), which is the
        // other shape a binary payload travels in.
        var codes = new List<byte>(1_500_000);
        for (int i = 0; i < 1_500_000; i++)
        {
            codes.Add((byte)(i * 7));
        }

        byte[] frame = MessageSerializer.Serialize(new AllTypesMessage { Codes = codes });
        Assert.True(frame.Length > MessageBufferReader.DefaultMaxCollectionLength);

        var roundTrip = MessageSerializer.Deserialize<AllTypesMessage>(frame);

        Assert.Equal(codes.Count, roundTrip.Codes!.Count);
        Assert.Equal((IEnumerable<byte>)codes, roundTrip.Codes);
    }

    [Fact]
    public void only_byte_element_collections_skip_the_count_cap()
    {
        // The element-type rule pinned at the emission site: the fixtures hold no sbyte[]/List<sbyte> member and no top-level
        // List<byte> either (a new fixture member would change the golden catalog), and GeneratorProbe compiles the emitted code,
        // so a reader method that does not exist fails here as well.
        var (diagnostics, generated) = GeneratorProbe.Run("""
            [Message(MessageKind.Standalone, 1)]
            public partial class ByteElementProbe
            {
                public byte[]? Bytes { get; set; }
                public sbyte[]? SBytes { get; set; }
                public List<byte>? ByteList { get; set; }
                public List<sbyte>? SByteList { get; set; }
                public int[]? Ints { get; set; }
                public List<int>? IntList { get; set; }
                public string[]? Texts { get; set; }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("MSGPROT"));
        // byte[]/sbyte[] (bulk array reads) and List<byte>/List<sbyte> (bulk list reads) skip the cap...
        Assert.Equal(4, CountOccurrences(generated, "reader.ReadFrameBoundedCollectionLength()"));
        // ...while int[], List<int> and string[] keep it (MP-SEC-002 intent).
        Assert.Equal(3, CountOccurrences(generated, "reader.ReadCollectionLength()"));
    }

    [Fact]
    public void frame_bounded_length_within_the_remaining_bytes_passes()
    {
        // MP-SEC-003: this public member is the frame boundary for a hand-written read, so a count that fits the remaining
        // bytes must pass unchanged — including the -1 null contract inherited from ReadCollectionLength.
        var reader = new MessageBufferReader(new byte[] { 3, 0, 0, 0, 0xAA, 0xBB, 0xCC });

        Assert.Equal(3, reader.ReadFrameBoundedCollectionLength());
        Assert.Equal(3, reader.Remaining);

        var nullReader = new MessageBufferReader(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
        Assert.Equal(-1, nullReader.ReadFrameBoundedCollectionLength());
        Assert.Equal(0, nullReader.Remaining);
    }

    [Fact]
    public void frame_bounded_length_above_the_remaining_bytes_throws_before_allocation()
    {
        // A prefix claiming more elements than the frame can hold cannot be decoded. The member must reject it itself
        // (not leave the check to the generated read), so a hand-written `new byte[len]` cannot allocate from it.
        AssertFrameBoundedLengthRejected(new byte[] { 5, 0, 0, 0, 0, 0, 0, 0 });
        AssertFrameBoundedLengthRejected(new byte[] { 0xFF, 0xFF, 0xFF, 0x7F }); // int.MaxValue with nothing left
    }

    static void AssertFrameBoundedLengthRejected(byte[] frame)
    {
        var exception = Assert.Throws<EndOfStreamException>(() => ReadFrameBoundedLength(frame));

        Assert.Contains("Collection length prefix exceeds the remaining buffer", exception.Message);
    }

    static int ReadFrameBoundedLength(byte[] frame)
    {
        var reader = new MessageBufferReader(frame);
        return reader.ReadFrameBoundedCollectionLength();
    }

    [Fact]
    public void well_formed_collections_still_round_trip_after_guard_introduction()
    {
        var msg = new AllTypesMessage
        {
            Blob = new byte[] { 1, 2, 3 },
            Samples = new List<double> { 1.5, 2.5 },
            Tags = new[] { "a", "bb" },
            Codes = new List<byte> { 9, 8 },
        };

        var rt = MessageSerializer.Deserialize<AllTypesMessage>(MessageSerializer.Serialize(msg));

        Assert.Equal(msg.Blob, rt.Blob);
        Assert.Equal(msg.Samples, rt.Samples);
        Assert.Equal(msg.Tags, rt.Tags);
        Assert.Equal(msg.Codes, rt.Codes);
    }

    [Fact]
    public void minus_one_length_prefix_still_decodes_as_null_for_every_collection_shape()
    {
        // Reverse guard for RG-02: tightening -2 … int.MinValue into rejections must not change the -1 null contract.
        // Dropping the collection payload after writing -1 is exactly what the writer emits for a null collection, so the
        // resulting frame must decode with a null field (and everything else untouched).
        foreach (var (name, frame, pattern, payloadLength, read) in CollectionShapes())
        {
            int offset = FindPattern(frame, pattern);
            var nulled = NullOutCollection(frame, offset, payloadLength);

            var decoded = MessageSerializer.Deserialize<AllTypesMessage>(nulled);

            Assert.True(read(decoded) is null, $"{name}: -1 must still decode as null");
        }
    }

    [Fact]
    public void negative_length_prefix_below_minus_one_is_rejected_for_every_collection_shape()
    {
        // RG-02: only -1 means null (the writer's contract). -2 … int.MinValue used to decode as null too, hiding a
        // corrupt prefix as "field not set" — the same defect KI-6 closed for strings. All five generated read variants
        // share this policy; AllTypesMessage covers the array (bulk + loop) and List/IList (CollectionsMarshal) forms,
        // NetStandardFallbackTests covers the CollectionsMarshal-less fallback forms.
        foreach (var (_, frame, pattern, _, _) in CollectionShapes())
        {
            int offset = FindPattern(frame, pattern);

            foreach (int hostile in new[] { -2, int.MinValue })
            {
                var patched = (byte[])frame.Clone();
                BinaryPrimitives.WriteInt32LittleEndian(patched.AsSpan(offset), hostile);

                var exception = Assert.Throws<InvalidDataException>(
                    () => MessageSerializer.Deserialize<AllTypesMessage>(patched));

                Assert.Contains("negative but not -1", exception.Message);
            }
        }
    }

    [Fact]
    public void decimal_collection_count_exceeding_remaining_bytes_throws_before_allocation()
    {
        // KI-17 family: decimal is 16 wire bytes per element but is not bulk-copyable, so before the element lower bound
        // the guard multiplied by 1 and a corrupt count allocated 16× the frame size before the element loop noticed.
        byte[] arrayFrame = MessageSerializer.Serialize(new DecimalCollectionsMessage { Prices = new[] { 1m, 2m } });
        int arrayOffset = FindPattern(arrayFrame, DecimalCountPattern);
        AssertPrefixRejectedBeforeAllocation(
            arrayFrame,
            arrayOffset,
            bytes => MessageSerializer.Deserialize<DecimalCollectionsMessage>(bytes));

        // Same amplification on the List<T> indexer loop (the other non-bulk read path).
        byte[] listFrame = MessageSerializer.Serialize(new DecimalCollectionsMessage { Amounts = new List<decimal> { 1m, 2m } });
        int listOffset = FindPattern(listFrame, DecimalCountPattern);
        AssertPrefixRejectedBeforeAllocation(
            listFrame,
            listOffset,
            bytes => MessageSerializer.Deserialize<DecimalCollectionsMessage>(bytes));
    }

    [Fact]
    public void string_collection_count_exceeding_remaining_bytes_throws_before_allocation()
    {
        // Each string element costs at least its 4-byte length prefix (the null encoding is that int32 with -1).
        byte[] frame = MessageSerializer.Serialize(new AllTypesMessage { Tags = new[] { "a" } });
        int offset = FindPattern(frame, new byte[] { 1, 0, 0, 0, 1, 0, 0, 0, (byte)'a' });

        AssertPrefixRejectedBeforeAllocation(frame, offset, bytes => MessageSerializer.Deserialize<AllTypesMessage>(bytes));
    }

    [Fact]
    public void struct_element_collection_count_exceeding_remaining_bytes_throws_before_allocation()
    {
        // Vec3Sample is 12 wire bytes (3 × float) per element and is not bulk-copyable either.
        byte[] frame = MessageSerializer.Serialize(new StructElementCollectionsMessage
        {
            Path = new[]
            {
                new Vec3Sample { X = 1f, Y = 2f, Z = 3f },
                new Vec3Sample { X = 4f, Y = 5f, Z = 6f },
            },
        });
        // count (2) + the little-endian bytes of 1f, 2f, 3f
        int offset = FindPattern(frame, new byte[] { 2, 0, 0, 0, 0, 0, 0x80, 0x3F, 0, 0, 0, 0x40, 0, 0, 0x40, 0x40 });

        AssertPrefixRejectedBeforeAllocation(frame, offset, bytes => MessageSerializer.Deserialize<StructElementCollectionsMessage>(bytes));
    }

    [Fact]
    public void well_formed_decimal_and_struct_collections_round_trip_after_guard_introduction()
    {
        // Reverse guard: the element lower bound must not reject legal frames — 2–3 elements, null, and empty all decode.
        var decimals = new DecimalCollectionsMessage
        {
            Prices = new[] { 1.5m, -2.25m, 0m },
            Amounts = new List<decimal>(),
        };

        var decimalRoundTrip = MessageSerializer.Deserialize<DecimalCollectionsMessage>(MessageSerializer.Serialize(decimals));

        Assert.Equal(decimals.Prices, decimalRoundTrip.Prices);
        Assert.Empty(decimalRoundTrip.Amounts!);

        var nulled = MessageSerializer.Deserialize<DecimalCollectionsMessage>(
            MessageSerializer.Serialize(new DecimalCollectionsMessage { Prices = null, Amounts = null }));

        Assert.Null(nulled.Prices);
        Assert.Null(nulled.Amounts);

        var empty = MessageSerializer.Deserialize<DecimalCollectionsMessage>(
            MessageSerializer.Serialize(new DecimalCollectionsMessage { Prices = Array.Empty<decimal>(), Amounts = null }));

        Assert.Empty(empty.Prices!);

        var structs = new StructElementCollectionsMessage
        {
            Path = new[]
            {
                new Vec3Sample { X = 1f, Y = -2f, Z = 3.5f },
                new Vec3Sample { X = -4f, Y = 5f, Z = 6f },
                new Vec3Sample { X = 7f, Y = 8f, Z = -9.25f },
            },
        };

        var structRoundTrip = MessageSerializer.Deserialize<StructElementCollectionsMessage>(MessageSerializer.Serialize(structs));

        Assert.Equal(structs.Path, structRoundTrip.Path);
    }

    /// <summary>count (2) + the little-endian GetBits bytes of the decimal 1m and 2m (lo, mid, hi, flags).</summary>
    static readonly byte[] DecimalCountPattern = { 2, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

    /// <summary>
    /// Rewrites the length prefix at <paramref name="prefixOffset"/> to exactly the bytes left after it, then asserts the
    /// *guard* rejected the frame. Equality (not +1) is deliberate: the previous <c>count &gt; Remaining</c> guard accepted
    /// exactly this prefix and only failed later inside the element loop, so the message assertion pins the pre-allocation
    /// rejection instead of an eventual end-of-buffer read.
    /// </summary>
    static void AssertPrefixRejectedBeforeAllocation(byte[] frame, int prefixOffset, Action<byte[]> deserialize)
    {
        var patched = (byte[])frame.Clone();
        int remainingAfterPrefix = patched.Length - (prefixOffset + 4);
        Assert.True(remainingAfterPrefix > 0, "The fixture must leave bytes after the patched prefix.");
        BinaryPrimitives.WriteInt32LittleEndian(patched.AsSpan(prefixOffset), remainingAfterPrefix);

        var exception = Assert.Throws<EndOfStreamException>(() => deserialize(patched));

        Assert.Contains("Collection length prefix exceeds the remaining buffer", exception.Message);
    }

    /// <summary>The four collection wire shapes of <see cref="AllTypesMessage"/> — pattern, payload size, and reader for the field.</summary>
    static (string Name, byte[] Frame, byte[] Pattern, int PayloadLength, Func<AllTypesMessage, object?> Read)[] CollectionShapes()
    {
        (string Name, byte[] Frame, byte[] Pattern, int PayloadLength, Func<AllTypesMessage, object?> Read)[] shapes =
        {
            ("byte[] (fixed-size elements)",
                MessageSerializer.Serialize(new AllTypesMessage { Blob = new byte[] { 1, 2, 3 } }),
                new byte[] { 3, 0, 0, 0, 1, 2, 3 },
                3,
                message => message.Blob),
            ("List<double> (fixed-size elements)",
                MessageSerializer.Serialize(new AllTypesMessage { Samples = new List<double> { 1.5, 2.5 } }),
                new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xF8, 0x3F },
                16,
                message => message.Samples),
            ("string[] (variable-size elements)",
                MessageSerializer.Serialize(new AllTypesMessage { Tags = new[] { "a" } }),
                new byte[] { 1, 0, 0, 0, 1, 0, 0, 0, (byte)'a' },
                5,
                message => message.Tags),
            ("IList<byte> (fixed-size elements)",
                MessageSerializer.Serialize(new AllTypesMessage { Codes = new List<byte> { 9, 8 }.AsReadOnly() }),
                new byte[] { 2, 0, 0, 0, 9, 8 },
                2,
                message => message.Codes),
        };

        return shapes;
    }

    /// <summary>Rewrites a collection prefix to -1 and drops that collection's payload bytes (the writer's null encoding).</summary>
    static byte[] NullOutCollection(byte[] frame, int prefixOffset, int payloadLength)
    {
        var nulled = new byte[frame.Length - payloadLength];
        Array.Copy(frame, 0, nulled, 0, prefixOffset);
        BinaryPrimitives.WriteInt32LittleEndian(nulled.AsSpan(prefixOffset), -1);
        Array.Copy(frame, prefixOffset + 4 + payloadLength, nulled, prefixOffset + 4, frame.Length - prefixOffset - 4 - payloadLength);
        return nulled;
    }

    static int FindPattern(byte[] data, byte[] pattern)
    {
        for (int i = 0; i + pattern.Length <= data.Length; i++)
        {
            if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern)) return i;
        }
        throw new InvalidOperationException("Test fixture wire pattern not found.");
    }

    static int CountOccurrences(string text, string value)
    {
        int count = 0;
        for (int i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }
}
