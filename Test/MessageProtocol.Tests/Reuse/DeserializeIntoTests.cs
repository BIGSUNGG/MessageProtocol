using System;
using System.Collections.Generic;
using MessageProtocol;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using Xunit;

namespace MessageProtocol.Tests.Reuse
{
    /// <summary>
    /// Delegate-only hand-written message: no static <c>Serialize</c>/<c>Deserialize</c>, so reaching the cache through
    /// <c>RegisterPopulate</c> cannot prefill it — the ordering regression fixture for MP-ARCH-006.
    /// </summary>
    public sealed class PopulateRegisteredFirstMessage : IHasIdMessageSerializable<PopulateRegisteredFirstMessage>
    {
        public int Value { get; set; }

        public static uint MessageId => MessageWireFormat.ComposeMessageId(
            MessageFlag.Standalone, (byte)MessageCategory.Category3, 221);

        public static void Write(PopulateRegisteredFirstMessage message, ref MessageBufferWriter writer)
        {
            writer.WriteByte((byte)(MessageId >> 24));
            writer.WriteByte((byte)(MessageId >> 16));
            writer.WriteByte((byte)(MessageId >> 8));
            writer.WriteByte((byte)MessageId);
            writer.WriteInt32(message.Value);
        }

        public static PopulateRegisteredFirstMessage Read(ref MessageBufferReader reader)
        {
            reader.Skip(MessageWireFormat.IdHeaderSize);
            return new PopulateRegisteredFirstMessage { Value = reader.ReadInt32() };
        }

        public static void Populate(ref MessageBufferReader reader, PopulateRegisteredFirstMessage target)
        {
            reader.Skip(MessageWireFormat.IdHeaderSize);
            target.Value = reader.ReadInt32();
        }
    }

    /// <summary>Same hand-written shape as <see cref="PopulateRegisteredFirstMessage"/>, separate type for the reverse order.</summary>
    public sealed class DelegatesRegisteredFirstMessage : IHasIdMessageSerializable<DelegatesRegisteredFirstMessage>
    {
        public int Value { get; set; }

        public static uint MessageId => MessageWireFormat.ComposeMessageId(
            MessageFlag.Standalone, (byte)MessageCategory.Category3, 222);

        public static void Write(DelegatesRegisteredFirstMessage message, ref MessageBufferWriter writer)
        {
            writer.WriteByte((byte)(MessageId >> 24));
            writer.WriteByte((byte)(MessageId >> 16));
            writer.WriteByte((byte)(MessageId >> 8));
            writer.WriteByte((byte)MessageId);
            writer.WriteInt32(message.Value);
        }

        public static DelegatesRegisteredFirstMessage Read(ref MessageBufferReader reader)
        {
            reader.Skip(MessageWireFormat.IdHeaderSize);
            return new DelegatesRegisteredFirstMessage { Value = reader.ReadInt32() };
        }

        public static void Populate(ref MessageBufferReader reader, DelegatesRegisteredFirstMessage target)
        {
            reader.Skip(MessageWireFormat.IdHeaderSize);
            target.Value = reader.ReadInt32();
        }
    }

    /// <summary>Hand-written type whose registered populate delegate throws <see cref="ArgumentException"/> (MP-ARCH-010 fixture).</summary>
    public sealed class ThrowingPopulateMessage
    {
        public int Value { get; set; }
    }

    /// <summary>
    /// F02 — <see cref="MessageSerializer.DeserializeInto{T}(MessageBufferReader, T)"/> / <see cref="MessageSerializer.TryDeserializeInto{T}"/>.
    /// The contract under test (Feature-Spec F12): complete overwrite, no leftovers from the previous payload; List
    /// members that already hold a List instance are cleared and refilled; the guards of the typed entry
    /// (<c>MessageSerializer.Deserialize&lt;T&gt;</c>) are reused, not re-implemented; a rejected frame never advances the
    /// caller's reader and never mutates the target before the header has been accepted.
    /// </summary>
    public sealed class DeserializeIntoTests
    {
        static byte[] Frame(int id, string? label, List<int>? values, PlainPoco? poco)
        {
            var message = new PoolReuseMessage { Id = id, Label = label, Values = values, Poco = poco };
            return PoolReuseMessage.Serialize(message);
        }

        [Fact]
        public void Reuse_Overwrites_Every_Reference_Member_Instead_Of_Keeping_Previous_Values()
        {
            var target = new PoolReuseMessage
            {
                Id = 1,
                Label = "previous",
                Values = new List<int> { 1, 2, 3 },
                Poco = new PlainPoco { Number = 7, Name = "old" },
            };

            var reader = new MessageBufferReader(Frame(2, null, null, null));
            reader.DeserializeInto(target);

            Assert.Equal(2, target.Id);
            Assert.Null(target.Label);
            Assert.Null(target.Values);
            Assert.Null(target.Poco);
        }

        [Fact]
        public void Reuse_Clears_And_Refills_An_Existing_List_Instance()
        {
            var existing = new List<int> { 1, 2, 3, 4 };
            var target = new PoolReuseMessage { Values = existing };

            var reader = new MessageBufferReader(Frame(3, "x", new List<int> { 9, 8 }, null));
            reader.DeserializeInto(target);

            // Instance identity is the documented, tested contract: List members are refilled, not replaced.
            Assert.Same(existing, target.Values);
            Assert.Equal(new[] { 9, 8 }, target.Values);
        }

        [Fact]
        public void Reuse_Matches_A_Fresh_Deserialize_Byte_For_Byte()
        {
            var payload = Frame(4, "reused", new List<int> { 5, 6, 7 }, new PlainPoco { Number = 11, Name = "poco" });

            var reused = new PoolReuseMessage { Id = 99, Label = "stale", Values = new List<int> { -1 }, Poco = new PlainPoco() };
            new MessageBufferReader(payload).DeserializeInto(reused);

            var fresh = MessageSerializer.Deserialize<PoolReuseMessage>(payload);
            Assert.Equal(PoolReuseMessage.Serialize(fresh), PoolReuseMessage.Serialize(reused));
        }

        [Fact]
        public void TryDeserializeInto_Rejects_A_Frame_Of_Another_Type_And_Leaves_The_Target_Untouched()
        {
            var target = new PoolReuseMessage { Id = 41, Label = "keep" };
            var reader = new MessageBufferReader(GraphMessage.Serialize(new GraphMessage { Label = "other" }));

            Assert.False(MessageSerializer.TryDeserializeInto(ref reader, target, out string? error));
            Assert.NotNull(error);
            Assert.Contains("does not match PoolReuseMessage", error);
            Assert.Equal(0, reader.Position);
            Assert.Equal(41, target.Id);
            Assert.Equal("keep", target.Label);
        }

        [Fact]
        public void TryDeserializeInto_Reports_A_Truncated_Payload_Without_Advancing_The_Reader()
        {
            // Header only: nothing of the payload has been applied, so the target must still hold its previous state.
            var payload = Frame(5, "value", new List<int> { 1 }, null);
            var target = new PoolReuseMessage { Id = 42, Label = "unchanged" };
            var reader = new MessageBufferReader(payload.AsSpan(0, 4));

            Assert.False(MessageSerializer.TryDeserializeInto(ref reader, target, out string? error));
            Assert.NotNull(error);
            Assert.Equal(0, reader.Position);
            Assert.Equal(42, target.Id);
            Assert.Equal("unchanged", target.Label);
        }

        [Fact]
        public void DeserializeInto_Rejects_NonId_Trailing_Bytes_After_Applying_The_Payload()
        {
            // A wider NonId frame fed to a narrower NonId type: the typed entry rejects the trailing bytes (KI-5), so the
            // reuse path must reject them with the same exception text instead of silently leaving them in the buffer.
            byte[] wide = NonIdWideMessage.Serialize(new NonIdWideMessage { First = 1, Second = 2 });
            var target = new NonIdNarrowMessage { Value = 5 };

            var exception = Assert.Throws<System.IO.InvalidDataException>(
                () => new MessageBufferReader(wide).DeserializeInto(target));

            Assert.Contains("trailing byte(s) remain", exception.Message);
            // Rejection is not a rollback (documented on TryDeserializeInto): the payload was already applied when the frame
            // boundary check ran, so a caller that keeps the instance after a failure must rebuild it.
            Assert.Equal(1, target.Value);
        }

        [Fact]
        public void DeserializeInto_Throws_For_A_Type_Without_A_Registered_Populate_Delegate()
        {
            // ManualStandalone is hand-written and registers no populate delegate — the failure must name the type and point
            // at the generator instead of silently deserializing nothing.
            var target = new ManualStandalone();

            var exception = Assert.Throws<InvalidOperationException>(
                () => new MessageBufferReader(new byte[] { 0x10 }).DeserializeInto(target));

            Assert.Contains("ManualStandalone", exception.Message);
        }

        [Fact]
        public void DeserializeInto_Is_Unavailable_For_Closed_Generic_Constructions()
        {
            // Documented limitation (Feature-Spec F12): a generic declaration emits no [ModuleInitializer] — its closed
            // constructions register through the construction carrier — so no populate delegate exists for reuse. The failure
            // must say so instead of silently reading into a new instance.
            var payload = GenericEnvelope<FlatMessage>.Serialize(new GenericEnvelope<FlatMessage> { Note = "g" });
            var target = new GenericEnvelope<FlatMessage>();

            var exception = Assert.Throws<InvalidOperationException>(
                () => new MessageBufferReader(payload).DeserializeInto(target));

            Assert.Contains("GenericEnvelope", exception.Message);
        }

        [Fact]
        public void DeserializeInto_Rejects_A_Null_Target()
        {
            PoolReuseMessage? target = null;

            Assert.Throws<ArgumentNullException>(() => new MessageBufferReader(Frame(6, null, null, null)).DeserializeInto(target!));
        }

        [Fact]
        public void Reuse_Keeps_A_NonWire_Member_That_The_Wire_Cannot_Carry()
        {
            var target = new MemberControlMessage { Kept = 1, Excluded = 42 };
            byte[] frame = MemberControlMessage.Serialize(new MemberControlMessage { Kept = 9, Excluded = -1 });

            new MessageBufferReader(frame).DeserializeInto(target);

            Assert.Equal(9, target.Kept);
            // [MessageIgnore] has no wire slot, so nothing is written to it: the documented contract is that the
            // previous value survives a reuse (F02).
            Assert.Equal(42, target.Excluded);
        }

        [Fact]
        public void TryDeserializeInto_Throws_For_Configuration_Errors_And_Returns_False_Only_For_Bad_Frames()
        {
            // Documented split (Public-API · F02): a rejected frame is `false`; a caller or configuration error throws.
            byte[] payload = Frame(8, null, null, null);

            PoolReuseMessage? nullTarget = null;
            Assert.Throws<ArgumentNullException>(() =>
            {
                var nullTargetReader = new MessageBufferReader(payload);
                MessageSerializer.TryDeserializeInto(ref nullTargetReader, nullTarget!, out _);
            });

            // ManualStandalone holds no populate delegate anywhere in this suite, so this is configuration, not a bad frame.
            var missingPopulate = new ManualStandalone();
            Assert.Throws<InvalidOperationException>(() =>
            {
                var standaloneReader = new MessageBufferReader(payload);
                MessageSerializer.TryDeserializeInto(ref standaloneReader, missingPopulate, out _);
            });
        }

        [Fact]
        public void TryDeserializeInto_Reports_A_Throwing_Populate_Delegate_As_A_Configuration_Error()
        {
            // A hand-written delegate that throws ArgumentException used to be swallowed by IsFrameRejection, so a valid
            // frame was reported as "rejected" and silently dropped (MP-ARCH-010). It is a receiver defect: throw, with the
            // delegate as the reason, exactly like a missing populate method.
            MessageSerializer.RegisterPopulate<ThrowingPopulateMessage>(
                static (ref MessageBufferReader reader, ThrowingPopulateMessage target) =>
                    throw new ArgumentException("delegate bug"));

            var target = new ThrowingPopulateMessage();
            byte[] payload = Frame(9, null, null, null);

            // A ref struct reader cannot be captured by a lambda, so it is constructed inside it.
            var exception = Assert.Throws<InvalidOperationException>(() =>
            {
                var throwingReader = new MessageBufferReader(payload);
                MessageSerializer.TryDeserializeInto(ref throwingReader, target, out _);
            });

            Assert.Contains("populate delegate for", exception.Message);
            Assert.Contains("delegate bug", exception.Message);
            Assert.IsType<ArgumentException>(exception.InnerException);
        }

        [Fact]
        public void RegisterPopulate_Makes_A_HandWritten_Type_Reusable()
        {
            MessageSerializer.RegisterPopulate<ManualRuntimeMessage>(ManualRuntimeMessage.Populate);
            byte[] frame = ManualRuntimeMessage.Serialize(new ManualRuntimeMessage { Value = 7 });
            var target = new ManualRuntimeMessage { Value = 0 };

            new MessageBufferReader(frame).DeserializeInto(target);

            Assert.Equal(7, target.Value);
        }

        [Fact]
        public void RegisterPopulate_Rejects_ADifferent_Delegate_For_The_Same_Type()
        {
            MessageSerializer.RegisterPopulate<ManualRuntimeMessage>(ManualRuntimeMessage.Populate);
            // The same delegate twice is idempotent: a module initializer may run again after a reload.
            MessageSerializer.RegisterPopulate<ManualRuntimeMessage>(ManualRuntimeMessage.Populate);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                MessageSerializer.RegisterPopulate<ManualRuntimeMessage>(
                    static (ref MessageBufferReader reader, ManualRuntimeMessage target) => { }));

            Assert.Contains("already registered a different populate delegate", exception.Message);
        }

        [Fact]
        public void RegisterPopulate_Before_Delegate_Registration_Keeps_The_Registered_Populate()
        {
            // MP-ARCH-006: RegisterPopulate runs first and triggers the cache's static constructor without a populate
            // method, so the later delegate registration's prefill recovery block must not overwrite the delegate with null.
            MessageSerializer.RegisterPopulate<PopulateRegisteredFirstMessage>(PopulateRegisteredFirstMessage.Populate);
            MessageSerializer.RegisterHasIdMessage<PopulateRegisteredFirstMessage>(
                PopulateRegisteredFirstMessage.Write,
                PopulateRegisteredFirstMessage.Read,
                PopulateRegisteredFirstMessage.MessageId);

            byte[] frame = MessageSerializer.Serialize(new PopulateRegisteredFirstMessage { Value = 7 });
            var target = new PopulateRegisteredFirstMessage();

            new MessageBufferReader(frame).DeserializeInto(target);

            Assert.Equal(7, target.Value);
        }

        [Fact]
        public void Delegate_Registration_Before_RegisterPopulate_Keeps_The_Registered_Populate()
        {
            MessageSerializer.RegisterHasIdMessage<DelegatesRegisteredFirstMessage>(
                DelegatesRegisteredFirstMessage.Write,
                DelegatesRegisteredFirstMessage.Read,
                DelegatesRegisteredFirstMessage.MessageId);
            MessageSerializer.RegisterPopulate<DelegatesRegisteredFirstMessage>(DelegatesRegisteredFirstMessage.Populate);

            byte[] frame = MessageSerializer.Serialize(new DelegatesRegisteredFirstMessage { Value = 7 });
            var target = new DelegatesRegisteredFirstMessage();

            new MessageBufferReader(frame).DeserializeInto(target);

            Assert.Equal(7, target.Value);
        }

        [Fact]
        public void Reuse_Allocates_No_New_Root_Instance()
        {
            // Nested objects are always new instances, so the payload keeps Poco null: what remains is the root allocation
            // the reuse path must avoid, plus the List refill that Clear() makes allocation-free.
            byte[] payload = Frame(7, null, new List<int> { 1, 2, 3 }, null);
            var target = new PoolReuseMessage { Values = new List<int> { 0, 0, 0 } };

            // Warm up every lazy path (reader caches, List capacity) before measuring.
            for (int i = 0; i < 3; i++)
            {
                new MessageBufferReader(payload).DeserializeInto(target);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                new MessageBufferReader(payload).DeserializeInto(target);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(0, allocated);
            Assert.Equal(new[] { 1, 2, 3 }, target.Values);
        }

        [Fact]
        public void TryDeserializeInto_Rejects_Truncation_Inside_Nested_Dispatch_As_A_Frame()
        {
            // MP-ARCH-014 regression: the nested runtime-dispatch reader reported a truncated frame as ArgumentException,
            // so the MP-ARCH-010 populate wrapper reclassified wire corruption as a configuration error and TryDeserializeInto
            // threw instead of returning false. Every proper prefix of a frame with runtime-dispatched members must be rejected.
            byte[] commandEnvelope = CommandEnvelope.Serialize(new CommandEnvelope
            {
                Command = new StartCommand { Target = "nested" },
                History = new List<AbstractCommand> { new StopCommand { Code = 1 }, new StartCommand { Target = "tail" } },
            });
            byte[] sharedDispatch = SharedDispatchConcreteHost.Serialize(new SharedDispatchConcreteHost
            {
                Command = new StartCommand { Target = "command" },
                Concrete = new StartCommand { Target = "concrete" },
            });

            AssertTruncationsAreFrameRejections(commandEnvelope, static () => new CommandEnvelope());
            AssertTruncationsAreFrameRejections(sharedDispatch, static () => new SharedDispatchConcreteHost());
        }

        static void AssertTruncationsAreFrameRejections<T>(byte[] frame, Func<T> createTarget) where T : class
        {
            for (int length = 0; length < frame.Length; length++)
            {
                var reader = new MessageBufferReader(frame.AsSpan(0, length));
                Assert.False(
                    MessageSerializer.TryDeserializeInto(ref reader, createTarget(), out _),
                    $"truncated frame of {length}/{frame.Length} bytes must be rejected, not accepted");
                Assert.Equal(0, reader.Position);

                // An empty frame stays the documented caller-side ArgumentException; any longer proper prefix is wire
                // corruption from either entry point.
                if (length == 0)
                {
                    continue;
                }

                var exception = Record.Exception(() =>
                    new MessageBufferReader(frame.AsSpan(0, length)).DeserializeInto(createTarget()));
                Assert.True(
                    exception is System.IO.InvalidDataException or System.IO.EndOfStreamException,
                    $"truncated frame of {length}/{frame.Length} bytes threw {exception?.GetType().Name ?? "nothing"}: {exception?.Message}");
            }
        }

        [Fact]
        public void DeserializeFromReader_Classifies_A_Short_Header_As_A_Bad_Frame()
        {
            // MP-ARCH-014: a header cut short by the wire is corruption, not a caller argument bug, so nested dispatch no
            // longer hands ArgumentException to the populate wrapper (which would report it as a configuration error).
            byte[] shortId = [MessageWireFormat.ComposeHeaderByte(MessageFlag.Standalone, 0), 0x00];
            Assert.Throws<System.IO.InvalidDataException>(() =>
            {
                var reader = new MessageBufferReader(shortId);
                MessageSerializer.DeserializeFromReader(ref reader);
            });

            byte[] shortGeneric =
            [
                MessageWireFormat.ComposeHeaderByte(MessageFlag.Generic, 0),
                0x00, 0x00, 0x01, // MessageId
                0x00, 0x00,       // only 2 of the 3 ClassId bytes
            ];
            Assert.Throws<System.IO.InvalidDataException>(() =>
            {
                var reader = new MessageBufferReader(shortGeneric);
                MessageSerializer.DeserializeFromReader(ref reader);
            });

            Assert.Throws<System.IO.InvalidDataException>(() =>
            {
                var reader = new MessageBufferReader(ReadOnlySpan<byte>.Empty);
                MessageSerializer.DeserializeFromReader(ref reader);
            });
        }
    }
}
