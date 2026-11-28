using System.IO;
using MessageProtocol;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// NonId messages carry no message type identity on the wire (wire id 0x10000000 for every NonId declaration), so the
/// only thing that can attribute a frame to a type is its length. These tests pin that the whole-frame entries reject a
/// frame whose declared length does not match — the audit MP-SEC-001 reproduction read an 8-byte NonId payload as a
/// 4-byte NonId type and silently produced garbage.
/// </summary>
public class NonIdFrameBoundaryTests
{
    static byte[] WideFrame() => MessageSerializer.Serialize(new NonIdWideMessage { First = 0x01020304, Second = 0x05060708 });

    [Fact]
    public void whole_frame_entries_reject_a_longer_nonid_payload()
    {
        byte[] wide = WideFrame();

        // Four whole-frame entries exist for a type-directed read; all four must classify the mismatch as illegal content.
        Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<NonIdNarrowMessage>(wide));
        Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<NonIdNarrowMessage>(new ReadOnlySpan<byte>(wide)));
        Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<NonIdNarrowMessage>(new ReadOnlyMemory<byte>(wide)));
        Assert.Throws<InvalidDataException>(() => NonIdNarrowMessage.Deserialize(wide));
    }

    [Fact]
    public void exact_length_nonid_frames_still_round_trip()
    {
        // Reverse guard: the stricter boundary must not reject the type's own frames (nor an empty payload type's frame).
        var narrow = MessageSerializer.Deserialize<NonIdNarrowMessage>(MessageSerializer.Serialize(new NonIdNarrowMessage { Value = 42 }));
        Assert.Equal(42, narrow.Value);

        var wide = MessageSerializer.Deserialize<NonIdWideMessage>(MessageSerializer.Serialize(new NonIdWideMessage { First = 1, Second = 2 }));
        Assert.Equal(1, wide.First);
        Assert.Equal(2, wide.Second);

        var noId = MessageSerializer.Deserialize<NoIdMessage>(MessageSerializer.Serialize(new NoIdMessage { Flag = 7, Note = "nonid" }));
        Assert.Equal(7, noId.Flag);
        Assert.Equal("nonid", noId.Note);

        // The Span and Memory entries share one boundary check; both must keep accepting exact frames.
        var narrowViaMemory = MessageSerializer.Deserialize<NonIdNarrowMessage>(new ReadOnlyMemory<byte>(MessageSerializer.Serialize(new NonIdNarrowMessage { Value = 43 })));
        Assert.Equal(43, narrowViaMemory.Value);
    }

    [Fact]
    public void same_length_nonid_frames_are_indistinguishable_by_contract()
    {
        // Documented limit (KI-5): two NonId types with the same payload length share the whole frame, so no runtime check
        // can tell them apart without adding bytes to the wire. The misread is pinned here so a future wire change that
        // starts detecting it is a deliberate, documented break rather than a silent behaviour drift.
        byte[] wide = WideFrame();
        Assert.Equal(9, wide.Length);

        var reinterpreted = MessageSerializer.Deserialize<NonIdWideAliasMessage>(wide);

        Assert.Equal(0x0506070801020304L, reinterpreted.Packed);
    }

    [Fact]
    public void id_frames_keep_the_trailing_byte_allowance()
    {
        // Reverse guard: the NonId check must not leak into Id frames, whose header pins the type and whose trailing bytes
        // are transport framing padding.
        byte[] frame = MessageSerializer.Serialize(new FlatMessage { Value = 5 });
        byte[] padded = new byte[frame.Length + 3];
        frame.CopyTo(padded, 0);

        Assert.Equal(5, MessageSerializer.Deserialize<FlatMessage>(padded).Value);
        Assert.Equal(5, MessageSerializer.Deserialize<FlatMessage>(new ReadOnlySpan<byte>(padded)).Value);
    }

    [Fact]
    public void hand_written_nonid_type_with_message_id_keeps_the_whole_frame_guard()
    {
        // Review note 1 (MP-SEC-001 residue): the guard must read the frame header, not the cache flag. A hand-written NonId
        // type that mirrors the generated shape (public static uint MessageId) makes the reflection cache report HasId=true,
        // so a cache-flag-conditioned guard silently turns off and this 8-byte frame is read as the 5-byte type.
        MessageSerializer.RegisterNonIdMessage<ManualNonIdMessage>();

        byte[] frame = { 0x10, 0x2A, 0x00, 0x00, 0x00, 0xDE, 0xAD, 0xBE };

        Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<ManualNonIdMessage>(new ReadOnlySpan<byte>(frame)));
        Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<ManualNonIdMessage>(new ReadOnlyMemory<byte>(frame)));

        // DeserializeExact must report the NonId trailing-byte cause, not the Id-frame schema-drift text (review note 3).
        var exact = Assert.Throws<InvalidDataException>(() => MessageSerializer.DeserializeExact<ManualNonIdMessage>(frame));
        Assert.Contains("NonId frame", exact.Message);
        Assert.DoesNotContain("schema drift", exact.Message);

        // Reverse guard: the type's own frame still round-trips through the same entries.
        byte[] own = { 0x10, 0x2A, 0x00, 0x00, 0x00 };
        Assert.Equal(42, MessageSerializer.Deserialize<ManualNonIdMessage>(new ReadOnlySpan<byte>(own)).Value);
        Assert.Equal(42, MessageSerializer.DeserializeExact<ManualNonIdMessage>(own).Value);
    }
}

/// <summary>
/// Hand-written NonId type in the shape the generator emits for every kind (including NonId): a static
/// <c>MessageId</c> exposing 0x10000000. Registration paths see it as NonId, while the reflection cache sees an id.
/// </summary>
public sealed class ManualNonIdMessage : IMessageSerializable<ManualNonIdMessage>
{
    const byte NonIdHeader = 0x10;

    public int Value { get; set; }

    public static uint MessageId => 0x10000000u;

    public static void Serialize(ManualNonIdMessage message, ref MessageBufferWriter writer)
    {
        writer.WriteByte(NonIdHeader);
        writer.WriteInt32(message.Value);
    }

    public static ManualNonIdMessage Deserialize(ref MessageBufferReader reader)
    {
        byte header = reader.ReadByte();
        if (header != NonIdHeader)
        {
            throw new InvalidDataException($"Wire header {header:X2} does not match ManualNonIdMessage (expected 0x10).");
        }

        return new ManualNonIdMessage { Value = reader.ReadInt32() };
    }
}
