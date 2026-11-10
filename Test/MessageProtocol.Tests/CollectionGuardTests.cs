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
    public void fixed_size_array_length_exceeding_remaining_bytes_throws_before_allocation()
    {
        byte[] bytes = MessageSerializer.Serialize(new AllTypesMessage { Blob = new byte[] { 1, 2, 3 } });
        // Blob length prefix (3) + payload pattern
        int offset = FindPattern(bytes, new byte[] { 3, 0, 0, 0, 1, 2, 3 });
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), int.MaxValue);

        Assert.Throws<EndOfStreamException>(() => MessageSerializer.Deserialize<AllTypesMessage>(bytes));
    }

    [Fact]
    public void fixed_size_list_count_exceeding_remaining_bytes_throws_before_allocation()
    {
        byte[] bytes = MessageSerializer.Serialize(new AllTypesMessage { Samples = new List<double> { 1.5, 2.5 } });
        // count (2) + little-endian bytes of first element 1.5
        int offset = FindPattern(bytes, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xF8, 0x3F });
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), int.MaxValue);

        Assert.Throws<EndOfStreamException>(() => MessageSerializer.Deserialize<AllTypesMessage>(bytes));
    }

    [Fact]
    public void variable_size_array_count_exceeding_remaining_bytes_throws_before_allocation()
    {
        byte[] bytes = MessageSerializer.Serialize(new AllTypesMessage { Tags = new[] { "a" } });
        // count (1) + string "a" pattern (length 1 + 0x61)
        int offset = FindPattern(bytes, new byte[] { 1, 0, 0, 0, 1, 0, 0, 0, (byte)'a' });
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), int.MaxValue);

        Assert.Throws<EndOfStreamException>(() => MessageSerializer.Deserialize<AllTypesMessage>(bytes));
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
}
