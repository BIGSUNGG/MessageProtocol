using System.Text.RegularExpressions;
using MessageProtocol;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// MP-F09 (ADR-0011): opt-in variable-length integer encoding. ZigZag maps a signed value onto an unsigned one so the
/// sign bit lands in bit 0, and the unsigned value is written as base-128 (LEB128) — one byte per seven bits.
/// </summary>
public class VarIntTests
{
    const int HeaderSize = 4;

    [Fact]
    public void small_values_fit_in_one_byte()
    {
        byte[] zero = MessageSerializer.Serialize(new VarIntMessage());
        byte[] one = MessageSerializer.Serialize(new VarIntMessage { Small = 1 });

        Assert.Equal(HeaderSize + 1 + 1 + 1 + 1 + 1 + 4, zero.Length);
        Assert.Equal(zero.Length, one.Length);
        Assert.Equal(0x02, one[HeaderSize]); // ZigZag(1) == 2
    }

    [Fact]
    public void values_that_exceed_seven_bits_take_another_byte()
    {
        byte[] bytes = MessageSerializer.Serialize(new VarIntMessage { Small = 64 });

        Assert.Equal(HeaderSize + 2 + 1 + 1 + 1 + 1 + 4, bytes.Length);
        Assert.Equal(0x80, bytes[HeaderSize]); // ZigZag(64) == 128 => low 7 bits (0) with continuation
        Assert.Equal(0x01, bytes[HeaderSize + 1]);
    }

    [Fact]
    public void negative_values_use_zigzag()
    {
        byte[] minusOne = MessageSerializer.Serialize(new VarIntMessage { Negative = -1 });
        Assert.Equal(0x01, minusOne[HeaderSize + 1]); // ZigZag(-1) == 1

        byte[] minusTwo = MessageSerializer.Serialize(new VarIntMessage { Negative = -2 });
        Assert.Equal(0x03, minusTwo[HeaderSize + 1]); // ZigZag(-2) == 3
    }

    [Fact]
    public void unsigned_values_are_written_without_a_sign_transform()
    {
        byte[] bytes = MessageSerializer.Serialize(new VarIntMessage { Unsigned = 300 });

        Assert.Equal(0xAC, bytes[HeaderSize + 2]);
        Assert.Equal(0x02, bytes[HeaderSize + 3]);
    }

    [Fact]
    public void unmarked_members_keep_their_fixed_width()
    {
        byte[] bytes = MessageSerializer.Serialize(new VarIntMessage { Fixed = 300 });

        Assert.Equal(HeaderSize + 1 + 1 + 1 + 1 + 1 + 4, bytes.Length);
        Assert.Equal(new byte[] { 0x2C, 0x01, 0x00, 0x00 }, bytes.AsSpan(HeaderSize + 5, 4).ToArray());
    }

    [Fact]
    public void boundaries_round_trip()
    {
        var msg = new VarIntMessage
        {
            Small = int.MinValue,
            Negative = int.MaxValue,
            Unsigned = uint.MaxValue,
            Long = long.MinValue,
            ULong = ulong.MaxValue,
            Fixed = int.MaxValue,
        };

        var rt = MessageSerializer.Deserialize<VarIntMessage>(MessageSerializer.Serialize(msg));

        Assert.Equal(int.MinValue, rt.Small);
        Assert.Equal(int.MaxValue, rt.Negative);
        Assert.Equal(uint.MaxValue, rt.Unsigned);
        Assert.Equal(long.MinValue, rt.Long);
        Assert.Equal(ulong.MaxValue, rt.ULong);
        Assert.Equal(int.MaxValue, rt.Fixed);
    }

    [Fact]
    public void longest_long_payload_takes_ten_bytes()
    {
        byte[] bytes = MessageSerializer.Serialize(new VarIntMessage { ULong = ulong.MaxValue });

        // ULong is the fifth member: header + 4 one-byte members before it.
        int offset = HeaderSize + 4;
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01 }, bytes.AsSpan(offset, 10).ToArray());
    }

    [Fact]
    public void nested_struct_members_inherit_the_varint_encoding()
    {
        var msg = new VarIntNestedMessage { Inner = new VarIntStruct { Code = 1 } };

        byte[] bytes = MessageSerializer.Serialize(msg);

        Assert.Equal(HeaderSize + 1, bytes.Length);
        Assert.Equal(0x02, bytes[HeaderSize]);

        var rt = MessageSerializer.Deserialize<VarIntNestedMessage>(bytes);
        Assert.Equal(1, rt.Inner.Code);
    }

    [Fact]
    public void varint_with_overflow_bits_throws()
    {
        Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<VarIntMessage>(OverflowingVarIntFrame()));
    }

    [Fact]
    public void varint_long_with_overflow_bits_throws()
    {
        byte[] data = new byte[10];
        data.AsSpan().Fill(0x80);
        data[9] = 0x02;

        var ex = Assert.Throws<InvalidDataException>(() =>
        {
            var reader = new MessageBufferReader(data);
            reader.ReadVarULong();
        });
        Assert.Contains("does not fit in 10 bytes", ex.Message);
    }

    [Fact]
    public void truncated_varint_throws_end_of_stream()
    {
        byte[] data = { 0x80 };

        Assert.Throws<EndOfStreamException>(() =>
        {
            var reader = new MessageBufferReader(data);
            reader.ReadVarUInt();
        });
    }

    [Fact]
    public void varint_round_trips_through_the_generated_members()
    {
        var msg = new VarIntMessage
        {
            Small = 1_000_000,
            Negative = -1_000_000,
            Unsigned = 700_000,
            Long = -9_000_000_000,
            ULong = 9_000_000_000,
            Fixed = -7,
        };

        var rt = MessageSerializer.Deserialize<VarIntMessage>(MessageSerializer.Serialize(msg));

        Assert.Equal(msg.Small, rt.Small);
        Assert.Equal(msg.Negative, rt.Negative);
        Assert.Equal(msg.Unsigned, rt.Unsigned);
        Assert.Equal(msg.Long, rt.Long);
        Assert.Equal(msg.ULong, rt.ULong);
        Assert.Equal(msg.Fixed, rt.Fixed);
    }

    [Fact]
    public void wire_layout_names_the_encoding_per_member()
    {
        Assert.Equal("Value:int:fixed", MessageCatalog.GetWireLayout(FlatMessage.MessageId));

        string? layout = MessageCatalog.GetWireLayout(VarIntMessage.MessageId);
        Assert.NotNull(layout);
        Assert.Contains("Small:int:varint", layout);
        Assert.Contains("Negative:int:varint", layout);
        Assert.Contains("Unsigned:uint:varint", layout);
        Assert.Contains("Long:long:varint", layout);
        Assert.Contains("ULong:ulong:varint", layout);
        Assert.Contains("Fixed:int:fixed", layout);
    }

    [Fact]
    public void varint_changes_the_layout_fingerprint()
    {
        string varint = Fingerprint("""
            [Message(MessageKind.Standalone, 9200)]
            public partial class Probe
            {
                [VarInt]
                public int Value { get; set; }
            }
            """);

        string fixedWidth = Fingerprint("""
            [Message(MessageKind.Standalone, 9200)]
            public partial class Probe
            {
                public int Value { get; set; }
            }
            """);

        Assert.NotEqual(fixedWidth, varint);
    }

    [Fact]
    public void varint_on_long_differs_from_varint_on_int()
    {
        string intValue = Fingerprint("""
            [Message(MessageKind.Standalone, 9201)]
            public partial class Probe
            {
                [VarInt]
                public int Value { get; set; }
            }
            """);

        string longValue = Fingerprint("""
            [Message(MessageKind.Standalone, 9201)]
            public partial class Probe
            {
                [VarInt]
                public long Value { get; set; }
            }
            """);

        Assert.NotEqual(intValue, longValue);
    }

    [Fact]
    public void varint_on_an_unsupported_type_is_reported()
    {
        var (diagnostics, generated) = GeneratorProbe.Run("""
            [Message(MessageKind.Standalone, 9202)]
            public partial class BadVarInt
            {
                [VarInt]
                public string? Text { get; set; }
            }
            """);

        Assert.Contains(diagnostics, d => d.Id == "MSGPROT023");
        Assert.Empty(generated);
    }

    [Fact]
    public void varint_on_an_enum_is_reported()
    {
        var (diagnostics, _) = GeneratorProbe.Run("""
            public enum Small : byte { Zero, One }

            [Message(MessageKind.Standalone, 9203)]
            public partial class EnumVarInt
            {
                [VarInt]
                public Small Value { get; set; }
            }
            """);

        Assert.Contains(diagnostics, d => d.Id == "MSGPROT023");
    }

    static readonly Regex FingerprintPattern = new(
        "const string LayoutFingerprint = \"([0-9a-f]{16})\";",
        RegexOptions.CultureInvariant);

    static string Fingerprint(string source)
    {
        var (diagnostics, generated) = GeneratorProbe.Run(source);
        Assert.DoesNotContain(diagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);

        Match match = FingerprintPattern.Match(generated);
        Assert.True(match.Success, "The generator did not emit a LayoutFingerprint constant.");
        return match.Groups[1].Value;
    }

    static byte[] OverflowingVarIntFrame()
    {
        var writer = MessageBufferWriter.Create();
        WriteHeader(ref writer, VarIntMessage.MessageId);
        for (int i = 0; i < 5; i++)
        {
            writer.WriteByte(0x80);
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
