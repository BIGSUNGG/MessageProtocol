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

        // Three whole-frame entries exist for a type-directed read; all three must classify the mismatch as illegal content.
        Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<NonIdNarrowMessage>(wide));
        Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<NonIdNarrowMessage>(new ReadOnlySpan<byte>(wide)));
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
}
