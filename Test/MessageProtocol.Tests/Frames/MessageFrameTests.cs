using MessageProtocol;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using Xunit;

namespace MessageProtocol.Tests.Frames;

/// <summary>
/// Frame inspection (F05): header decode, structural validation, dump. Nothing here may throw for bad input — diagnostics
/// must survive the frames they are meant to explain.
/// </summary>
public sealed class MessageFrameTests
{
    [Fact]
    public void Peek_Decodes_A_Standalone_Frame()
    {
        byte[] frame = FlatMessage.Serialize(new FlatMessage { Value = 7 });

        Assert.True(MessageFrame.TryPeek(frame, out FrameHeader header, out string? error));
        Assert.Null(error);
        Assert.Equal(FlatMessage.MessageId, header.MessageId);
        Assert.Equal(0u, header.ClassId);
        Assert.Equal(MessageKind.Standalone, header.Kind);
        Assert.Equal(MessageCategory.Category0, header.Category);
        Assert.Equal(MessageWireFormat.IdHeaderSize, header.PayloadOffset);
        Assert.Equal(frame.Length - MessageWireFormat.IdHeaderSize, header.PayloadLength);
        Assert.True(MessageFrame.TryValidate(frame, out error));
        Assert.Null(error);
    }

    [Fact]
    public void Peek_Decodes_A_NonId_Frame_Without_Inventing_An_Id()
    {
        byte[] frame = NonIdNarrowMessage.Serialize(new NonIdNarrowMessage { Value = 1 });

        Assert.True(MessageFrame.TryPeek(frame, out FrameHeader header, out string? error));
        Assert.Null(error);
        Assert.Null(header.MessageId);
        Assert.Equal(0u, header.ClassId);
        Assert.Equal(MessageKind.NonId, header.Kind);
        Assert.Equal(MessageCategory.Category0, header.Category);
        Assert.Equal(MessageWireFormat.NonIdHeaderSize, header.PayloadOffset);
        Assert.Equal(frame.Length - MessageWireFormat.NonIdHeaderSize, header.PayloadLength);
        Assert.True(MessageFrame.TryValidate(frame, out error));
    }

    [Fact]
    public void Peek_Decodes_A_Generic_Frame_With_Its_Construction()
    {
        byte[] frame = GenericEnvelope<FlatMessage>.Serialize(
            new GenericEnvelope<FlatMessage> { Value = new FlatMessage { Value = 2 }, Note = "n" });

        Assert.True(MessageFrame.TryPeek(frame, out FrameHeader header, out string? error));
        Assert.Null(error);
        Assert.Equal(GenericEnvelope<FlatMessage>.MessageId, header.MessageId);
        Assert.Equal(MessageSerializer.GetGenericClassId<GenericEnvelope<FlatMessage>>(), header.ClassId);
        // A generic construction is a standalone message on the wire (flag nibble 0 is reserved for it).
        Assert.Equal(MessageKind.Standalone, header.Kind);
        Assert.Equal(MessageWireFormat.GenericIdHeaderSize, header.PayloadOffset);
        Assert.True(MessageFrame.TryValidate(frame, out error));
    }

    [Fact]
    public void Peek_Reads_The_Category_Nibble()
    {
        byte[] frame = AllTypesMessage.Serialize(new AllTypesMessage());

        Assert.True(MessageFrame.TryPeek(frame, out FrameHeader header, out _));
        Assert.Equal(MessageCategory.Category5, header.Category);
        Assert.Equal(MessageCategory.Category5, MessageWireFormat.TryReadCategory(frame, out byte nibble) ? (MessageCategory)nibble : default);
    }

    [Theory]
    [InlineData(new byte[0], "Frame is empty")]
    [InlineData(new byte[] { 0x20 }, "needs 4")]
    [InlineData(new byte[] { 0x00, 0x00, 0x01, 0x00 }, "needs 7")]
    [InlineData(new byte[] { 0x30, 0x00, 0x00, 0x01 }, "not a single defined message kind")]
    [InlineData(new byte[] { 0x50, 0x00, 0x00, 0x01 }, "not a single defined message kind")]
    public void Bad_Frames_Are_Rejected_By_Both_Entries(byte[] frame, string expectedFragment)
    {
        Assert.False(MessageFrame.TryPeek(frame, out FrameHeader header, out string? peekError));
        Assert.NotNull(peekError);
        Assert.Contains(expectedFragment, peekError);
        Assert.Equal(default, header);

        Assert.False(MessageFrame.TryValidate(frame, out string? validateError));
        Assert.Equal(peekError, validateError);
    }

    [Fact]
    public void A_Truncated_Real_Frame_Is_Rejected_At_Every_Length()
    {
        byte[] frame = NonIdNarrowMessage.Serialize(new NonIdNarrowMessage { Value = 3 });

        for (int length = 0; length < frame.Length; length++)
        {
            // A NonId frame is a bare payload after the header, so a shorter prefix is still *structurally* a frame; only
            // the payload is short. Validation never claims it decodes for the declared type.
            byte[] prefix = frame.AsSpan(0, length).ToArray();
            Assert.True(MessageFrame.TryValidate(prefix, out _) == (length >= MessageWireFormat.NonIdHeaderSize));
        }

        byte[] idFrame = FlatMessage.Serialize(new FlatMessage { Value = 3 });
        for (int length = 1; length < MessageWireFormat.IdHeaderSize; length++)
        {
            Assert.False(MessageFrame.TryPeek(idFrame.AsSpan(0, length).ToArray(), out _, out string? error));
            Assert.Contains("needs 4", error);
        }
    }

    [Fact]
    public void Validate_Accepts_A_Header_Only_Id_Frame_Because_Payload_Rules_Need_A_Type()
    {
        // A 4-byte Id header with no payload is structurally a frame. Validation cannot judge the payload without the
        // target type, so it owns no length invariant of its own — the length is whatever the frame holds (F05).
        byte[] frame = { 0x20, 0x00, 0x00, 0x01 };

        Assert.True(MessageFrame.TryValidate(frame, out string? error));
        Assert.Null(error);

        Assert.True(MessageFrame.TryPeek(frame, out FrameHeader header, out _));
        Assert.Equal(0, header.PayloadLength);
    }

    [Fact]
    public void Dump_Names_The_Registered_Type_And_Previews_The_Payload()
    {
        byte[] frame = FlatMessage.Serialize(new FlatMessage { Value = 0x2A });

        string dump = MessageFrame.FormatDump(frame);

        Assert.Equal(
            "frame 8 byte(s) | kind Standalone | category 0 (0x0) | messageId 0x" + FlatMessage.MessageId.ToString("X8")
            + " (" + typeof(FlatMessage).FullName + ") | payload 4 byte(s) at 4\nhex 2A 00 00 00",
            dump);
    }

    [Fact]
    public void Dump_Shows_A_Numeric_Id_When_The_Message_Is_Unregistered()
    {
        // 0x2F = Standalone + Category15, id value 0xFFFFFF: no such message is declared anywhere.
        byte[] frame = { 0x2F, 0xFF, 0xFF, 0xF0 };

        Assert.Equal(
            "frame 4 byte(s) | kind Standalone | category 15 (0xF) | messageId 0x2FFFFFF0 (unregistered) | payload 0 byte(s) at 4\nhex (no payload)",
            MessageFrame.FormatDump(frame));
    }

    [Fact]
    public void Dump_Truncates_The_Hex_Preview_At_32_Bytes()
    {
        byte[] frame = new byte[MessageWireFormat.IdHeaderSize + 40];
        frame[0] = MessageWireFormat.ComposeHeaderByte(MessageFlag.Standalone, 1);
        frame[1] = 0x00;
        frame[2] = 0x00;
        frame[3] = 0x01;
        for (int i = 4; i < frame.Length; i++) frame[i] = (byte)i;

        string dump = MessageFrame.FormatDump(frame);

        Assert.Contains("| payload 40 byte(s) at 4\nhex 04 05 06 07", dump);
        Assert.Contains("… (+8 byte(s))", dump);
        Assert.DoesNotContain("27 28", dump);
    }

    [Fact]
    public void Dump_Explains_AGeneric_Frame_Construction_And_A_Broken_Frame()
    {
        byte[] genericFrame = GenericEnvelope<FlatMessage>.Serialize(new GenericEnvelope<FlatMessage> { Note = "d" });

        string dump = MessageFrame.FormatDump(genericFrame);
        Assert.Contains(
            "| classId " + MessageSerializer.GetGenericClassId<GenericEnvelope<FlatMessage>>() + " | payload ",
            dump);
        // The declaration is the declared contract for the MessageId, so the dump names it (the construction is
        // identified by the classId beside it), and "not a declared contract" no longer applies to generic frames.
        Assert.Contains("(" + typeof(GenericEnvelope<>).FullName + ")", dump);
        Assert.DoesNotContain("(not a declared contract)", dump);

        Assert.Equal(
            "frame 0 byte(s) | unreadable: Frame is empty; a message frame needs at least a header byte.",
            MessageFrame.FormatDump(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void Dump_Names_A_Dispatch_Only_Registration_As_Not_A_Declared_Contract()
    {
        ManualRuntimeMessage.EnsureRegistered();
        byte[] frame = ManualRuntimeMessage.Serialize(new ManualRuntimeMessage { Value = 2 });

        string dump = MessageFrame.FormatDump(frame);

        // The catalog lookup fails on purpose (a hand-written type has no fingerprint), so the dump has to fall back to
        // the registration table and say the type is not a declared contract instead of calling it unregistered (F05).
        Assert.Contains(
            "messageId 0x" + ManualRuntimeMessage.MessageId.ToString("X8") + " ("
            + typeof(ManualRuntimeMessage).FullName + " (not a declared contract))",
            dump);
    }

    [Fact]
    public void Malformed_Input_Never_Throws()
    {
        var random = new Random(20261129);
        for (int iteration = 0; iteration < 100; iteration++)
        {
            var frame = new byte[random.Next(0, 24)];
            random.NextBytes(frame);

            Exception? thrown = Record.Exception(() =>
            {
                MessageFrame.TryPeek(frame, out _, out _);
                MessageFrame.TryValidate(frame, out _);
                MessageFrame.FormatDump(frame);
            });

            Assert.Null(thrown);
        }
    }
}
