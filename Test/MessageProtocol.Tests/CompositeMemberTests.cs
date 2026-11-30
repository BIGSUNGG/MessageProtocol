using System.Buffers.Binary;
using MessageProtocol;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// MP-F08 (ADR-0012): Dictionary/TValue, HashSet/T and T? members. The determinism contract is the point of these
/// tests — the same data must produce the same bytes regardless of insertion order, because that is what a layout
/// fingerprint and any frame hash rely on.
/// </summary>
public class CompositeMemberTests
{
    const int HeaderSize = 4;

    [Fact]
    public void collection_members_round_trip()
    {
        var msg = new CollectionMemberMessage
        {
            Map = new Dictionary<int, string> { [2] = "two", [1] = "one" },
            ByName = new Dictionary<string, int> { ["b"] = 2, ["a"] = 1 },
            ByLevel = new Dictionary<Level, int> { [Level.High] = 1, [Level.Low] = -1 },
            ArraysByKey = new Dictionary<int, int[]> { [1] = new[] { 1, 2 }, [2] = Array.Empty<int>() },
            Ids = new HashSet<int> { 5, 3, 9 },
            Labels = new HashSet<string> { "y", "x" },
            Nullables = new List<int?> { 1, null, -3 },
            Chunks = new List<int[]> { new[] { 1 }, new[] { 2, 3 } },
            NestedMaps = new List<Dictionary<int, string>> { new() { [1] = "a" }, new() },
            NestedSets = new List<HashSet<int>> { new() { 4, 6 } },
        };

        var rt = MessageSerializer.Deserialize<CollectionMemberMessage>(MessageSerializer.Serialize(msg));

        Assert.Equal(new[] { 1, 2 }, rt.Map!.Keys.OrderBy(k => k));
        Assert.Equal("two", rt.Map[2]);
        Assert.Equal(new[] { "a", "b" }, rt.ByName!.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(-1, rt.ByLevel![Level.Low]);
        Assert.Equal(new[] { 1, 2 }, rt.ArraysByKey!.Keys);
        Assert.Equal(new[] { 1, 2 }, rt.ArraysByKey[1]);
        Assert.Empty(rt.ArraysByKey[2]);
        Assert.Equal(new[] { 3, 5, 9 }, rt.Ids!.OrderBy(v => v));
        Assert.Equal(3, rt.Ids!.Count);
        Assert.Equal(2, rt.Labels!.Count);
        Assert.Equal(new int?[] { 1, null, -3 }, rt.Nullables);
        Assert.Equal(2, rt.Chunks!.Count);
        Assert.Equal(new[] { 2, 3 }, rt.Chunks[1]);
        Assert.Equal(2, rt.NestedMaps!.Count);
        Assert.Equal("a", rt.NestedMaps[0][1]);
        Assert.Empty(rt.NestedMaps[1]);
        Assert.Equal(new[] { 4, 6 }, rt.NestedSets![0].OrderBy(v => v));
    }

    [Fact]
    public void dictionary_bytes_do_not_depend_on_insertion_order()
    {
        var ascending = new DictionaryOnlyMessage { Map = new Dictionary<int, int> { [1] = 10, [2] = 20 } };
        var descending = new DictionaryOnlyMessage { Map = new Dictionary<int, int> { [2] = 20, [1] = 10 } };

        Assert.Equal(MessageSerializer.Serialize(ascending), MessageSerializer.Serialize(descending));
    }

    [Fact]
    public void dictionary_entries_are_written_in_ascending_key_order()
    {
        byte[] bytes = MessageSerializer.Serialize(
            new DictionaryOnlyMessage { Map = new Dictionary<int, int> { [2] = 20, [1] = 10 } });

        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(HeaderSize)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(HeaderSize + 4)));
        Assert.Equal(10, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(HeaderSize + 8)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(HeaderSize + 12)));
        Assert.Equal(20, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(HeaderSize + 16)));
    }

    [Fact]
    public void set_bytes_do_not_depend_on_insertion_order_and_are_sorted()
    {
        var forward = new CollectionMemberMessage { Ids = new HashSet<int> { 3, 1 } };
        var reverse = new CollectionMemberMessage { Ids = new HashSet<int> { 1, 3 } };

        Assert.Equal(MessageSerializer.Serialize(forward), MessageSerializer.Serialize(reverse));

        // Map/ByName/ByLevel/ArraysByKey then Ids: the last four bytes before the tail are the two sorted ids.
        byte[] bytes = MessageSerializer.Serialize(forward);
        var reader = new MessageBufferReader(bytes);
        reader.Skip(HeaderSize);
        Assert.Equal(-1, reader.ReadInt32()); // Map
        Assert.Equal(-1, reader.ReadInt32()); // ByName
        Assert.Equal(-1, reader.ReadInt32()); // ByLevel
        Assert.Equal(-1, reader.ReadInt32()); // ArraysByKey
        Assert.Equal(2, reader.ReadInt32());
        Assert.Equal(1, reader.ReadInt32());
        Assert.Equal(3, reader.ReadInt32());
    }

    [Fact]
    public void string_keys_are_ordered_ordinally_not_by_culture()
    {
        // Ordinal puts "B" (0x42) before "a" (0x61); a culture-aware comparer would put "a" first.
        byte[] bytes = MessageSerializer.Serialize(
            new StringKeyMessage { Map = new Dictionary<string, int> { ["a"] = 1, ["B"] = 2 } });

        var reader = new MessageBufferReader(bytes);
        reader.Skip(HeaderSize);
        Assert.Equal(2, reader.ReadInt32());
        Assert.Equal("B", reader.ReadString());
        Assert.Equal(2, reader.ReadInt32());
        Assert.Equal("a", reader.ReadString());
    }

    [Fact]
    public void null_and_empty_containers_are_distinct_on_the_wire()
    {
        var empty = MessageSerializer.Deserialize<CollectionMemberMessage>(
            MessageSerializer.Serialize(new CollectionMemberMessage { Map = new(), Ids = new() }));
        Assert.NotNull(empty.Map);
        Assert.Empty(empty.Map!);
        Assert.NotNull(empty.Ids);
        Assert.Empty(empty.Ids!);

        var absent = MessageSerializer.Deserialize<CollectionMemberMessage>(
            MessageSerializer.Serialize(new CollectionMemberMessage()));
        Assert.Null(absent.Map);
        Assert.Null(absent.Ids);
        Assert.Null(absent.Chunks);
        Assert.Null(absent.Nullables);
    }

    [Fact]
    public void duplicate_dictionary_keys_are_rejected()
    {
        // ADR-0012: the writer sorts keys ascending and rejects comparer ties, so a repeated key cannot come from this
        // writer. The reader used to apply the last value silently; it now rejects the frame (MP-ARCH-016).
        byte[] frame = DictionaryFrame((7, 100), (7, 200));

        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<DictionaryOnlyMessage>(frame));
        Assert.Contains("strictly ascending", ex.Message);
    }

    [Fact]
    public void descending_dictionary_keys_are_rejected()
    {
        // Same contract from the other direction: descending entries used to decode and reorder silently.
        byte[] frame = DictionaryFrame((7, 100), (6, 200));

        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<DictionaryOnlyMessage>(frame));
        Assert.Contains("strictly ascending", ex.Message);
    }

    [Fact]
    public void string_keys_must_be_ascending_in_the_ordinal_order()
    {
        // The wire order is StringComparer.Ordinal, so "b","a" is rejected while "B","a" is ascending (every uppercase
        // code point sorts below every lowercase one) — a culture-sensitive check would disagree on exactly this pair.
        var rejected = MessageBufferWriter.Create();
        WriteHeader(ref rejected, StringKeyMessage.MessageId);
        rejected.WriteInt32(2);
        rejected.WriteString("b");
        rejected.WriteInt32(2);
        rejected.WriteString("a");
        rejected.WriteInt32(1);

        byte[] rejectedFrame = rejected.ToArray();
        rejected.Dispose();
        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<StringKeyMessage>(rejectedFrame));
        Assert.Contains("strictly ascending", ex.Message);

        var accepted = MessageBufferWriter.Create();
        WriteHeader(ref accepted, StringKeyMessage.MessageId);
        accepted.WriteInt32(2);
        accepted.WriteString("B");
        accepted.WriteInt32(2);
        accepted.WriteString("a");
        accepted.WriteInt32(1);

        var rt = MessageSerializer.Deserialize<StringKeyMessage>(accepted.ToArray());
        Assert.Equal(new[] { "B", "a" }, rt.Map!.Keys.ToArray());
    }

    [Fact]
    public void duplicate_set_elements_are_rejected()
    {
        var writer = MessageBufferWriter.Create();
        WriteHeader(ref writer, CollectionMemberMessage.MessageId);
        writer.WriteInt32(-1); // Map
        writer.WriteInt32(-1); // ByName
        writer.WriteInt32(-1); // ByLevel
        writer.WriteInt32(-1); // ArraysByKey
        writer.WriteInt32(2);  // Ids count, with a repeated element
        writer.WriteInt32(4);
        writer.WriteInt32(4);
        writer.WriteInt32(-1); // Labels
        writer.WriteInt32(-1); // Nullables
        writer.WriteInt32(-1); // Chunks
        writer.WriteInt32(-1); // NestedMaps
        writer.WriteInt32(-1); // NestedSets

        // A repeated element used to collapse through HashSet.Add; it cannot come from the writer, so it is rejected
        // (ADR-0012, MP-ARCH-016).
        byte[] frame = writer.ToArray();
        writer.Dispose();
        var ex = Assert.Throws<InvalidDataException>(() =>
            MessageSerializer.Deserialize<CollectionMemberMessage>(frame));
        Assert.Contains("strictly ascending", ex.Message);
    }

    [Fact]
    public void descending_set_elements_are_rejected()
    {
        var writer = MessageBufferWriter.Create();
        WriteHeader(ref writer, SetOnlyMessage.MessageId);
        writer.WriteInt32(2);
        writer.WriteInt32(9);
        writer.WriteInt32(3);

        byte[] frame = writer.ToArray();
        writer.Dispose();
        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<SetOnlyMessage>(frame));
        Assert.Contains("strictly ascending", ex.Message);
    }

    [Fact]
    public void ascending_entries_from_the_writer_still_round_trip()
    {
        // The positive side of the same guard: every frame this writer produces must keep decoding, including the
        // comparer-equal-free edge cases (empty collection, single entry, negative keys).
        var msg = new CollectionMemberMessage
        {
            Map = new Dictionary<int, string> { [3] = "three", [-1] = "minus one", [0] = "zero" },
            ByName = new Dictionary<string, int> { ["z"] = 1, ["Z"] = 2 },
            Ids = new HashSet<int> { int.MinValue, 0, int.MaxValue },
            Labels = new HashSet<string> { "b", "B", "a" },
        };

        var rt = MessageSerializer.Deserialize<CollectionMemberMessage>(MessageSerializer.Serialize(msg));

        Assert.Equal(new[] { -1, 0, 3 }, rt.Map!.Keys.ToArray());
        Assert.Equal(new[] { "Z", "z" }, rt.ByName!.Keys.ToArray());
        Assert.Equal(new[] { int.MinValue, 0, int.MaxValue }, rt.Ids!.OrderBy(v => v));
        Assert.Equal(3, rt.Labels!.Count);
    }

    [Fact]
    public void collection_length_above_the_default_cap_throws_before_allocating()
    {
        byte[] bytes = MessageSerializer.Serialize(
            new DictionaryOnlyMessage { Map = new Dictionary<int, int> { [1] = 1, [2] = 2, [3] = 3 } });
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(HeaderSize), MessageBufferReader.DefaultMaxCollectionLength + 1);

        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<DictionaryOnlyMessage>(bytes));
        Assert.Contains("exceeds the maximum of 1000000", ex.Message);
    }

    [Fact]
    public void collection_cap_is_configurable_per_reader()
    {
        byte[] bytes = MessageSerializer.Serialize(
            new DictionaryOnlyMessage { Map = new Dictionary<int, int> { [1] = 1, [2] = 2, [3] = 3 } });

        Assert.Throws<InvalidDataException>(() =>
        {
            var strict = new MessageBufferReader(bytes, MessageBufferReader.DefaultMaxNestingDepth, maxCollectionLength: 2);
            DictionaryOnlyMessage.Deserialize(ref strict);
        });

        var lenient = new MessageBufferReader(bytes, MessageBufferReader.DefaultMaxNestingDepth, maxCollectionLength: 3);
        var rt = DictionaryOnlyMessage.Deserialize(ref lenient);
        Assert.Equal(3, rt.Map!.Count);
    }

    [Theory]
    [InlineData(true)]  // int[] (bulk read; byte[] is not capped since 3.6.4 — the frame bounds a one-byte element)
    [InlineData(false)] // List<double> (bulk read)
    public void array_and_list_lengths_are_held_by_the_collection_cap(bool useArray)
    {
        // MP-SEC-002: arrays and List<T> used to read a raw int32, so a lowered cap protected Dictionary/HashSet only.
        // byte[]/sbyte[] and their List forms are exempt (3.6.4); every other element type is still capped, which this pins.
        // The member is the first non-null collection in the declaration order, so this frame reaches it first.
        byte[] frame = useArray
            ? MessageSerializer.Serialize(new JaggedArrayMessage { Grid = new[] { new[] { 1, 2, 3 } } })
            : MessageSerializer.Serialize(new AllTypesMessage { Samples = new List<double> { 1, 2, 3 } });

        var ex = Assert.Throws<InvalidDataException>(() =>
        {
            var strict = new MessageBufferReader(frame, MessageBufferReader.DefaultMaxNestingDepth, maxCollectionLength: 2);
            if (useArray)
            {
                JaggedArrayMessage.Deserialize(ref strict);
            }
            else
            {
                AllTypesMessage.Deserialize(ref strict);
            }
        });
        Assert.Contains("exceeds the maximum of 2", ex.Message);

        // A count at the limit still decodes, so the rejection is the cap and not an unrelated guard.
        byte[] atLimitFrame = useArray
            ? MessageSerializer.Serialize(new JaggedArrayMessage { Grid = new[] { new[] { 1, 2 } } })
            : MessageSerializer.Serialize(new AllTypesMessage { Samples = new List<double> { 1, 2 } });
        var lenient = new MessageBufferReader(
            atLimitFrame, MessageBufferReader.DefaultMaxNestingDepth, maxCollectionLength: 2);
        if (useArray)
        {
            Assert.Equal(2, JaggedArrayMessage.Deserialize(ref lenient).Grid![0]!.Length);
        }
        else
        {
            Assert.Equal(2, AllTypesMessage.Deserialize(ref lenient).Samples!.Count);
        }
    }

    [Fact]
    public void array_length_above_the_default_cap_throws_before_allocating()
    {
        // Same default limit as the Dictionary path, reached through the array read (MP-SEC-002). int[] rather than byte[]:
        // byte arrays are frame-bounded since 3.6.4 and int[] is the nearest multi-byte fixed-size element the fixtures hold.
        byte[] bytes = MessageSerializer.Serialize(
            new JaggedArrayMessage { Grid = new[] { new int[MessageBufferReader.DefaultMaxCollectionLength + 1] } });

        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<JaggedArrayMessage>(bytes));
        Assert.Contains("exceeds the maximum of 1000000", ex.Message);
    }

    [Fact]
    public void dictionary_length_prefix_beyond_the_remaining_buffer_is_rejected_before_allocating()
    {
        // 999_999 entries × (int key + int value) cannot fit in the zero bytes that follow, so the length prefix itself is
        // corrupt. The guard (MessageSerializeCodeEmitter.Member.Composite.cs:186) must reject it before materializing the
        // dictionary; without the guard the reader throws while reading the first key instead (NOTE N1).
        var writer = MessageBufferWriter.Create();
        WriteHeader(ref writer, DictionaryOnlyMessage.MessageId);
        writer.WriteInt32(999_999);
        byte[] frame = writer.ToArray();

        var ex = Assert.Throws<EndOfStreamException>(() =>
            MessageSerializer.Deserialize<DictionaryOnlyMessage>(frame));
        Assert.Contains("Collection length prefix exceeds the remaining buffer", ex.Message);
    }

    [Fact]
    public void set_length_prefix_beyond_the_remaining_buffer_is_rejected_before_allocating()
    {
        var writer = MessageBufferWriter.Create();
        WriteHeader(ref writer, SetOnlyMessage.MessageId);
        writer.WriteInt32(999_999);
        byte[] frame = writer.ToArray();

        var ex = Assert.Throws<EndOfStreamException>(() =>
            MessageSerializer.Deserialize<SetOnlyMessage>(frame));
        Assert.Contains("Collection length prefix exceeds the remaining buffer", ex.Message);
    }

    [Fact]
    public void null_reference_key_in_a_dictionary_frame_is_rejected()
    {
        // The entry's lower bound is 4 (string length prefix) + 4 (int value); pad past it so the residual-buffer guard
        // passes and the key-null guard (MessageSerializeCodeEmitter.Member.Composite.cs:177 -> :349) rejects the frame.
        // Without that guard the assignment throws ArgumentNullException instead (NOTE N2).
        var writer = MessageBufferWriter.Create();
        WriteHeader(ref writer, StringKeyMessage.MessageId);
        writer.WriteInt32(1);
        writer.WriteInt32(-1); // null key
        writer.WriteInt32(0);  // padding past the minimum entry size
        writer.WriteInt32(0);
        byte[] frame = writer.ToArray();

        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<StringKeyMessage>(frame));
        Assert.Contains("Dictionary key is null", ex.Message);
    }

    [Fact]
    public void null_nullable_key_in_a_dictionary_frame_is_rejected()
    {
        // Lower bound: 1 (nullable tag) + 4 (int) + 4 (int value). One null tag then padding to 9 remaining bytes.
        var writer = MessageBufferWriter.Create();
        WriteHeader(ref writer, NullableKeyMessage.MessageId);
        writer.WriteInt32(1);
        writer.WriteByte(0);  // null key tag
        writer.WriteInt32(0);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        byte[] frame = writer.ToArray();

        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<NullableKeyMessage>(frame));
        Assert.Contains("Dictionary key is null", ex.Message);
    }

    [Fact]
    public void keys_that_compare_equal_fail_serialization()
    {
        var msg = new AmbiguousKeyMessage
        {
            Map = new Dictionary<AmbiguousKey, int>
            {
                [new AmbiguousKey { Rank = 1, Id = 1 }] = 10,
                [new AmbiguousKey { Rank = 1, Id = 2 }] = 20,
            },
        };

        var ex = Assert.Throws<InvalidOperationException>(() => MessageSerializer.Serialize(msg));
        Assert.Contains("compare equal", ex.Message);
    }

    [Fact]
    public void nullable_members_round_trip()
    {
        var set = new NullableMemberMessage
        {
            Count = -5,
            Big = long.MinValue,
            Flag = false,
            Level = Level.Mid,
            Point = new PointMessage { X = 1, Y = -2 },
            Text = "t",
        };

        var rt = MessageSerializer.Deserialize<NullableMemberMessage>(MessageSerializer.Serialize(set));

        Assert.Equal(-5, rt.Count);
        Assert.Equal(long.MinValue, rt.Big);
        Assert.False(rt.Flag);
        Assert.Equal(Level.Mid, rt.Level);
        Assert.Equal(1, rt.Point!.Value.X);
        Assert.Equal(-2, rt.Point.Value.Y);
        Assert.Equal("t", rt.Text);

        var empty = MessageSerializer.Deserialize<NullableMemberMessage>(
            MessageSerializer.Serialize(new NullableMemberMessage()));

        Assert.Null(empty.Count);
        Assert.Null(empty.Big);
        Assert.Null(empty.Flag);
        Assert.Null(empty.Level);
        Assert.Null(empty.Point);
        Assert.Null(empty.Text);
    }

    [Fact]
    public void invalid_nullable_tag_is_rejected()
    {
        byte[] bytes = MessageSerializer.Serialize(new NullableMemberMessage());
        bytes[HeaderSize] = 2; // Count tag must be 0 or 1

        var ex = Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<NullableMemberMessage>(bytes));
        Assert.Contains("Nullable tag 2", ex.Message);
    }

    [Fact]
    public void comparable_struct_keys_round_trip()
    {
        var msg = new ComparableKeyMessage
        {
            Ranks = new Dictionary<ComparableKey, int> { [new ComparableKey { Rank = 2 }] = 20, [new ComparableKey { Rank = 1 }] = 10 },
            Keys = new HashSet<ComparableKey> { new() { Rank = 3 } },
        };

        var rt = MessageSerializer.Deserialize<ComparableKeyMessage>(MessageSerializer.Serialize(msg));

        Assert.Equal(10, rt.Ranks![new ComparableKey { Rank = 1 }]);
        Assert.Equal(new[] { 1, 2 }, rt.Ranks.Keys.Select(k => k.Rank).OrderBy(v => v));
        Assert.Single(rt.Keys!);
        Assert.Contains(new ComparableKey { Rank = 3 }, rt.Keys!);
    }

    [Fact]
    public void ignored_members_stay_off_the_wire()
    {
        var msg = new CompositeIgnoreMessage
        {
            Id = 9,
            IgnoredMap = new Dictionary<int, string> { [1] = "x" },
            IgnoredNullable = 7,
            IncludedIds = new HashSet<int> { 1, 2 },
        };

        var rt = MessageSerializer.Deserialize<CompositeIgnoreMessage>(MessageSerializer.Serialize(msg));

        Assert.Equal(9, rt.Id);
        Assert.Null(rt.IgnoredMap);
        Assert.Null(rt.IgnoredNullable);
        Assert.Equal(new[] { 1, 2 }, rt.IncludedIds!.OrderBy(v => v));
    }

    [Fact]
    public void self_referencing_struct_recursion_round_trips()
    {
        var rt = MessageSerializer.Deserialize<SelfMapNode>(MessageSerializer.Serialize(BuildChain(60)));

        var cursor = rt;
        for (int level = 1; level <= 60; level++)
        {
            Assert.Equal(level, cursor.Children![0].Id);
            cursor = cursor.Children[0];
        }

        Assert.Null(cursor.Children);
    }

    [Fact]
    public void self_referencing_struct_deeper_than_the_nesting_limit_fails_instead_of_overflowing()
    {
        SelfMapNode chain = BuildChain(200);

        var ex = Assert.Throws<InvalidOperationException>(() => MessageSerializer.Serialize(chain));
        Assert.Contains("Nested object depth", ex.Message);
    }

    // Invalid surrogate shapes must still be refused with the pre-existing diagnostic, not silently supported.
    [Fact]
    public void interface_typed_dictionary_member_is_still_unsupported()
    {
        var (diagnostics, generated) = GeneratorProbe.Run("""
            [Message(MessageKind.Standalone, 9101)]
            public partial class InterfaceMap
            {
                public IDictionary<int, string>? Map { get; set; }
            }
            """);

        Assert.Contains(diagnostics, d => d.Id == "MSGPROT006");
        Assert.Empty(generated);
    }

    [Fact]
    public void key_type_without_ordering_is_reported()
    {
        var (diagnostics, _) = GeneratorProbe.Run("""
            public class NotComparable
            {
                public int Value;
            }

            [Message(MessageKind.Standalone, 9102)]
            public partial class UnorderedKeys
            {
                public Dictionary<NotComparable, int>? Map { get; set; }
            }
            """);

        Assert.Contains(diagnostics, d => d.Id == "MSGPROT022");
    }

    [Fact]
    public void array_key_is_reported()
    {
        var (diagnostics, _) = GeneratorProbe.Run("""
            [Message(MessageKind.Standalone, 9103)]
            public partial class ArrayKeys
            {
                public Dictionary<int[], int>? Map { get; set; }
            }
            """);

        Assert.Contains(diagnostics, d => d.Id == "MSGPROT022");
    }

    [Fact]
    public void generated_code_for_composite_members_compiles()
    {
        var (diagnostics, generated) = GeneratorProbe.Run("""
            [Message(MessageKind.Standalone, 9104)]
            public partial class Composite
            {
                public Dictionary<string, List<int?>>? Map { get; set; }
                public HashSet<string>? Set { get; set; }
                public List<Dictionary<int, byte[]>>? Nested { get; set; }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        Assert.Contains("__dict", generated);
        Assert.Contains("ReadCollectionLength", generated);
    }

    [Fact]
    public void generated_read_code_enforces_the_ascending_contract()
    {
        // Revert probe (MP-ARCH-016): the ordering check exists only in emitted code, so reverting the emitter must fail
        // here even if the frame-level tests were deleted along with it. Both collection shapes emit their own check.
        var (diagnostics, generated) = GeneratorProbe.Run("""
            [Message(MessageKind.Standalone, 9105)]
            public partial class OrderedCollections
            {
                public Dictionary<int, string>? Map { get; set; }
                public HashSet<int>? Set { get; set; }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        Assert.Contains("Compare(__prevKey", generated);
        Assert.Contains("Compare(__prevItem", generated);
        Assert.Equal(2, generated.Split("strictly ascending wire order").Length - 1);
    }

    static SelfMapNode BuildChain(int levels)
    {
        // Built from the deepest node outward: a struct copy taken out of a dictionary must never be mutated in place.
        var node = new SelfMapNode { Id = levels };
        for (int level = levels - 1; level >= 0; level--)
        {
            node = new SelfMapNode { Id = level, Children = new Dictionary<int, SelfMapNode> { [0] = node } };
        }

        return node;
    }

    static byte[] DictionaryFrame(params (int Key, int Value)[] entries)
    {
        var writer = MessageBufferWriter.Create();
        WriteHeader(ref writer, DictionaryOnlyMessage.MessageId);
        writer.WriteInt32(entries.Length);
        foreach (var (key, value) in entries)
        {
            writer.WriteInt32(key);
            writer.WriteInt32(value);
        }

        return writer.ToArray();
    }

    static void WriteHeader(ref MessageBufferWriter writer, uint messageId)
    {
        writer.WriteByte((byte)(messageId >> 24));
        writer.WriteByte((byte)(messageId >> 16));
        writer.WriteByte((byte)(messageId >> 8));
        writer.WriteByte((byte)messageId);
    }
}
