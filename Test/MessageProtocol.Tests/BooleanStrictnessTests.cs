using MessageProtocol;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// Wire-integrity strictness for booleans (RG-07). The writer only ever emits 0 or 1, so every other byte is corrupt or
/// tampered data — but <c>ReadBoolean</c> used to decode any non-zero byte as true, hiding the corruption and normalizing
/// it to 0x01 on the next serialization. Both the reader primitive and a generated frame are pinned here; the 0/1 frames
/// produced by a writer must keep round-tripping unchanged.
/// </summary>
public class BooleanStrictnessTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(0xFF)]
    public void reader_rejects_boolean_bytes_other_than_zero_and_one(int wireValue)
    {
        byte wire = (byte)wireValue;

        // The reader is a ref struct, so it is constructed inside the lambda (a captured ref struct would not compile).
        var exception = Assert.Throws<InvalidDataException>(
            () => new MessageBufferReader(new[] { wire }).ReadBoolean());

        Assert.Contains($"0x{wire:X2}", exception.Message);
        Assert.Contains("expected 0 or 1", exception.Message);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void reader_accepts_zero_and_one(int wireValue, bool expected)
    {
        Assert.Equal(expected, new MessageBufferReader(new[] { (byte)wireValue }).ReadBoolean());
    }

    [Fact]
    public void boolean_field_bytes_other_than_zero_and_one_are_rejected()
    {
        // Layout pin: Bool is the first wire member of AllTypesMessage and a Standalone frame opens with a 4-byte id
        // header, so the boolean byte sits right after the header (same layout-pin practice as ReferenceContextTests).
        byte[] trueFrame = MessageSerializer.Serialize(new AllTypesMessage { Bool = true });
        byte[] falseFrame = MessageSerializer.Serialize(new AllTypesMessage { Bool = false });
        Assert.Equal(1, trueFrame[MessageWireFormat.IdHeaderSize]);
        Assert.Equal(0, falseFrame[MessageWireFormat.IdHeaderSize]);

        Assert.True(MessageSerializer.Deserialize<AllTypesMessage>(trueFrame).Bool);
        Assert.False(MessageSerializer.Deserialize<AllTypesMessage>(falseFrame).Bool);

        foreach (byte hostile in new byte[] { 2, 0xFF })
        {
            var patched = (byte[])trueFrame.Clone();
            patched[MessageWireFormat.IdHeaderSize] = hostile;

            var exception = Assert.Throws<InvalidDataException>(
                () => MessageSerializer.Deserialize<AllTypesMessage>(patched));

            Assert.Contains($"0x{hostile:X2}", exception.Message);
            Assert.Contains("expected 0 or 1", exception.Message);
        }
    }
}
