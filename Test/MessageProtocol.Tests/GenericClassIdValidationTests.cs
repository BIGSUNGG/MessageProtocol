using MessageProtocol;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using System.IO;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// KI-5's frame entry check stopped at the 4-byte MessageId, and the following 3-byte construction ClassId was read and discarded
/// because "routing already used it". That only holds for the object-dispatch entry, which routed on (MessageId, ClassId): the
/// direct generic entry (<c>Deserialize&lt;Env&lt;int&gt;&gt;(bytes)</c>) and a delegated read from outside the graph never route,
/// so a frame of another construction of the same declaration (same MessageId, different ClassId) was silently reinterpreted as the
/// requested construction. These tests pin the missing comparison and its reverse guards.
/// </summary>
public class GenericClassIdValidationTests
{
    [Fact]
    public void frame_of_another_construction_is_rejected_by_the_direct_generic_entry()
    {
        // GenericEnvelope<SettingsRecord> (ClassId 2) and GenericEnvelope<FlatMessage> (ClassId 1) share the declaration's wire
        // MessageId, so the 4-byte header comparison cannot tell them apart — only the ClassId bytes can.
        byte[] settingsFrame = MessageSerializer.Serialize(new GenericEnvelope<SettingsRecord>
        {
            Value = new SettingsRecord { Theme = "dark", Volume = 3 },
        });

        var rejection = Assert.Throws<InvalidDataException>(
            () => MessageSerializer.Deserialize<GenericEnvelope<FlatMessage>>(settingsFrame));

        // Actual and expected ClassId plus the type name, or the rejection is untraceable from the wire alone.
        Assert.Contains("ClassId", rejection.Message);
        Assert.Contains("0x000002", rejection.Message); // actual: the SettingsRecord construction
        Assert.Contains("0x000001", rejection.Message); // expected: the FlatMessage construction
        Assert.Contains("GenericEnvelope", rejection.Message);
    }

    [Fact]
    public void frame_of_a_carrier_declared_construction_is_rejected_too()
    {
        // ClassId 3 is declared on a separate carrier type (GenericEnvelopeExtraConstructions), not on the declaration — the
        // verification must cover constructions registered from anywhere.
        byte[] pointFrame = MessageSerializer.Serialize(new GenericEnvelope<PointMessage>
        {
            Value = new PointMessage { X = 3, Y = 4 },
        });

        var rejection = Assert.Throws<InvalidDataException>(
            () => MessageSerializer.Deserialize<GenericEnvelope<FlatMessage>>(pointFrame));

        Assert.Contains("0x000003", rejection.Message);
        Assert.Contains("0x000001", rejection.Message);
    }

    [Fact]
    public void unregistered_construction_keeps_the_previous_accept_path()
    {
        // UnregisteredGeneric<T> declares no [GenericMessage] construction, so GetGenericClassId is 0 and the comparison stays
        // dormant — the gate is "registered AND different", never "different", so hand-written or legacy frames keep the old
        // behaviour and no valid frame changes meaning.
        uint wireId = UnregisteredGeneric<int>.MessageId;
        byte[] frame = new byte[]
        {
            (byte)(wireId >> 24), (byte)(wireId >> 16), (byte)(wireId >> 8), (byte)wireId, // 4-byte header
            0x00, 0x00, 0x09,                                                             // construction ClassId — unregistered
            0x2A, 0x00, 0x00, 0x00,                                                       // payload: X = 42 (little-endian)
        };

        var back = MessageSerializer.Deserialize<UnregisteredGeneric<int>>(frame);

        Assert.Equal(42, back.X);
    }

    [Fact]
    public void registered_construction_round_trips_through_both_entries()
    {
        var message = new GenericEnvelope<FlatMessage> { Value = new FlatMessage { Value = 7 }, Note = "note" };
        byte[] frame = MessageSerializer.Serialize(message);

        var typed = MessageSerializer.Deserialize<GenericEnvelope<FlatMessage>>(frame);
        Assert.Equal(7, typed.Value!.Value);
        Assert.Equal("note", typed.Note);

        // The object dispatcher routes on (MessageId, ClassId) and the generated reader re-verifies the same ClassId — the two
        // must agree, so the new check must not reject frames the router handed to this construction itself.
        var dispatched = Assert.IsType<GenericEnvelope<FlatMessage>>(MessageSerializer.Deserialize(frame));
        Assert.Equal(7, dispatched.Value!.Value);
        Assert.Equal("note", dispatched.Note);
    }
}
