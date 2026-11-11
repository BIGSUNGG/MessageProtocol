using System;
using MessageProtocol;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// The two public deserialize entries (the generated <c>T.Deserialize(byte[])</c> and
/// <c>MessageSerializer.Deserialize&lt;T&gt;(byte[])</c>) must classify malformed input the same way. A server's
/// central exception handler typically treats <c>ArgumentException</c> as a caller bug and
/// <c>EndOfStreamException</c> as a truncated frame from the peer — so the same input must not land in different
/// buckets depending on which entry the caller used.
/// </summary>
public class EntryContractTests
{
    [Fact]
    public void empty_input_is_an_argument_error_on_both_entries()
    {
        var fromGenerated = Assert.Throws<ArgumentException>(
            () => AllTypesMessage.Deserialize(Array.Empty<byte>()));
        var fromLibrary = Assert.Throws<ArgumentException>(
            () => MessageSerializer.Deserialize<AllTypesMessage>(Array.Empty<byte>()));

        Assert.Equal(fromLibrary.GetType(), fromGenerated.GetType());
        Assert.Contains("empty", fromGenerated.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void null_input_is_an_argument_null_error_on_both_entries()
    {
        Assert.Throws<ArgumentNullException>(() => AllTypesMessage.Deserialize(null!));
        Assert.Throws<ArgumentNullException>(() => MessageSerializer.Deserialize<AllTypesMessage>(null!));
    }

    [Fact]
    public void a_normal_frame_still_round_trips_through_the_generated_entry()
    {
        // Reverse guard: the new empty-input check must not change behaviour for real frames.
        var original = new AllTypesMessage();
        var bytes = MessageSerializer.Serialize(original);
        Assert.NotEmpty(bytes);

        var restored = AllTypesMessage.Deserialize(bytes);
        Assert.NotNull(restored);
    }
}
