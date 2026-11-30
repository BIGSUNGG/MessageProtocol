using MessageProtocol;
using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using System.Buffers;
using System.Text;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// F03 — no-copy streaming entry points: <c>IBufferWriter&lt;byte&gt;</c> sink serialization,
/// <c>ReadOnlySequence&lt;byte&gt;</c> frames, and the <see cref="MessageStreamReader"/> partial-read state machine.
/// The byte[] path is asserted unchanged (same wire bytes) next to the new paths.
/// </summary>
public class StreamingSerializationTests
{
    const int OneMegabyte = 1024 * 1024;

    static byte[] SerializeToSink<T>(T message) where T : IMessageSerializable<T>
    {
        var sink = new ArrayBufferWriter<byte>(256);
        MessageSerializer.Serialize(message, sink);
        return sink.WrittenSpan.ToArray();
    }

    static AllTypesMessage NestedMessage() => new()
    {
        Int32 = -7,
        Text = "스트림",
        Blob = new byte[] { 1, 2, 3 },
        Samples = new List<double> { 0.5, 2.25 },
        Tags = new[] { "a", "b" },
        Nested = new FlatMessage { Value = 9 },
    };

    [Fact]
    public void Streaming_serialize_writes_the_same_bytes_as_the_array_path()
    {
        var message = NestedMessage();

        byte[] arrayPath = MessageSerializer.Serialize(message);
        byte[] objectOverloadPath = SerializeToSink<AllTypesMessage>(message);

        var sink = new ArrayBufferWriter<byte>();
        AllTypesMessage.Serialize(message, sink); // generator-emitted IBufferWriter overload
        byte[] generatedPath = sink.WrittenSpan.ToArray();

        Assert.Equal(arrayPath, objectOverloadPath);
        Assert.Equal(arrayPath, generatedPath);
    }

    [Fact]
    public void Streaming_serialize_allocates_no_frame_buffer_for_a_one_megabyte_payload()
    {
        var message = new AllTypesMessage { Text = new string('x', 128), Blob = new byte[OneMegabyte] };
        var sink = new ArrayBufferWriter<byte>(OneMegabyte + 4096);

        MessageSerializer.Serialize(message, sink); // warm up the generic delegate + sink growth
        sink.Clear();
        MessageSerializer.Serialize(message);       // warm up the byte[] path
        byte[] arrayPath = MessageSerializer.Serialize(message);

        long beforeSink = GC.GetAllocatedBytesForCurrentThread();
        MessageSerializer.Serialize(message, sink);
        long sinkAllocations = GC.GetAllocatedBytesForCurrentThread() - beforeSink;

        long beforeArray = GC.GetAllocatedBytesForCurrentThread();
        byte[] measuredArrayPath = MessageSerializer.Serialize(message);
        long arrayAllocations = GC.GetAllocatedBytesForCurrentThread() - beforeArray;

        Assert.Equal(0, sinkAllocations);                                   // no staging array, no copy buffer
        Assert.True(arrayAllocations >= OneMegabyte, $"byte[] path allocated {arrayAllocations} bytes");
        Assert.Equal(arrayPath.Length, sink.WrittenCount);
        Assert.True(sink.WrittenSpan.SequenceEqual(measuredArrayPath));
    }

    [Fact]
    public void Streaming_serialize_leaves_the_sink_untouched_when_serialization_fails()
    {
        // The lone surrogate fails strict UTF-8 encoding only after the payload has crossed several chunk
        // boundaries, so an implementation that commits as it goes would leave a partial frame behind.
        var message = new AllTypesMessage { Blob = new byte[5000], Tags = BadTags() };

        var genericSink = new ArrayBufferWriter<byte>();
        Assert.Throws<EncoderFallbackException>(() => MessageSerializer.Serialize(message, genericSink));
        Assert.Equal(0, genericSink.WrittenCount);

        var objectSink = new ArrayBufferWriter<byte>();
        Assert.Throws<EncoderFallbackException>(() => MessageSerializer.Serialize((object)message, objectSink));
        Assert.Equal(0, objectSink.WrittenCount);

        var generatedSink = new ArrayBufferWriter<byte>();
        Assert.Throws<EncoderFallbackException>(() => AllTypesMessage.Serialize(message, generatedSink));
        Assert.Equal(0, generatedSink.WrittenCount);
    }

    static string[] BadTags()
    {
        var tags = new string[2000];
        for (int i = 0; i < tags.Length; i++)
        {
            tags[i] = new string('a', 10);
        }

        tags[^1] = "\uD800"; // lone surrogate: strict UTF-8 rejects it mid-frame
        return tags;
    }

    [Fact]
    public void Streaming_writer_commits_a_partial_frame_that_the_caller_discards_at_the_boundary()
    {
        var sink = new DiscardableSink();
        var writer = MessageBufferWriter.Create(sink);

        writer.WriteBytes(new byte[5000]);
        writer.WriteBytes(new byte[9000]); // forces the first chunk to be committed (member-level abort point)
        writer.Dispose();                  // aborted frame

        int partial = sink.WrittenCount;
        Assert.True(partial > 0, "the low-level streaming writer commits chunks as they fill: an aborted frame stays in the sink");

        // The caller owns framing: drop the incomplete frame at the boundary where it began, then keep going.
        sink.DiscardLast(partial);
        MessageSerializer.Serialize(new FlatMessage { Value = 42 }, sink);

        Assert.Equal(42, MessageSerializer.Deserialize<FlatMessage>(sink.WrittenSpan).Value);
    }

    [Fact]
    public void Streaming_writer_rejects_writes_after_complete()
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = MessageBufferWriter.Create(sink);
        writer.WriteByte(1);
        writer.Complete();

        Assert.Equal(1, sink.WrittenCount);
        Assert.IsType<InvalidOperationException>(CatchWriteAfterComplete(ref writer));
        writer.Dispose();
    }

    [Fact]
    public void Streaming_writer_has_no_frame_buffer_surface()
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = MessageBufferWriter.Create(sink);

        Assert.True(writer.IsStreaming);
        Assert.IsType<NotSupportedException>(CatchWrittenSpan(ref writer));
        Assert.IsType<NotSupportedException>(CatchGetSpan(ref writer));
        Assert.IsType<NotSupportedException>(CatchPatchInt32(ref writer));
        Assert.IsType<NotSupportedException>(CatchToArray(ref writer));
        Assert.IsType<NotSupportedException>(CatchCapacity(ref writer));

        writer.WriteByte(7);
        writer.Complete();
        writer.Dispose();
        Assert.Equal(1, sink.WrittenCount);
    }

    static Exception? CatchWriteAfterComplete(ref MessageBufferWriter writer)
    {
        try { writer.WriteByte(2); return null; }
        catch (Exception exception) { return exception; }
    }

    static Exception? CatchWrittenSpan(ref MessageBufferWriter writer)
    {
        try { _ = writer.WrittenSpan.Length; return null; }
        catch (Exception exception) { return exception; }
    }

    static Exception? CatchCapacity(ref MessageBufferWriter writer)
    {
        try { _ = writer.Capacity; return null; }
        catch (Exception exception) { return exception; }
    }

    static Exception? CatchGetSpan(ref MessageBufferWriter writer)
    {
        try { writer.GetSpan(4); return null; }
        catch (Exception exception) { return exception; }
    }

    static Exception? CatchPatchInt32(ref MessageBufferWriter writer)
    {
        try { writer.PatchInt32(0, 1); return null; }
        catch (Exception exception) { return exception; }
    }

    static Exception? CatchToArray(ref MessageBufferWriter writer)
    {
        try { writer.ToArray(); return null; }
        catch (Exception exception) { return exception; }
    }

    [Fact]
    public void Default_writer_keeps_the_frame_buffer_surface()
    {
        var writer = MessageBufferWriter.Create();
        writer.WriteByte(0xAB);
        writer.WriteInt32(0);
        writer.PatchInt32(1, 7);

        Assert.False(writer.IsStreaming);
        Assert.Equal(5, writer.Length);
        Assert.Equal(new byte[] { 0xAB, 7, 0, 0, 0 }, writer.ToArray());
        writer.Dispose();
    }

    [Fact]
    public void ByteArray_path_wire_bytes_are_unchanged()
    {
        // Contract: Standalone header 0x20, 24-bit id 100 (3 bytes), int32 42 little-endian.
        byte[] expected = { 0x20, 0x00, 0x00, 0x64, 42, 0, 0, 0 };
        var message = new FlatMessage { Value = 42 };

        Assert.Equal(expected, MessageSerializer.Serialize(message));
        Assert.Equal(expected, FlatMessage.Serialize(message));
    }

    [Fact]
    public void ReadOnlySequence_deserialize_reads_a_single_segment_frame()
    {
        // The in-place read of a single segment is a code-path property (both paths return the same bytes and
        // allocate from the pool), so this fixes the behavior, not an observable "no linearization" claim.
        var message = NestedMessage();
        byte[] frame = MessageSerializer.Serialize(message);

        var single = new ReadOnlySequence<byte>(frame);
        AllTypesMessage? roundTrip = MessageSerializer.Deserialize<AllTypesMessage>(single);

        Assert.NotNull(roundTrip);
        Assert.Equal(message.Text, roundTrip!.Text);
        Assert.Equal(message.Nested!.Value, roundTrip.Nested!.Value);
    }

    [Fact]
    public void ReadOnlySequence_deserialize_reassembles_multiple_segments()
    {
        var message = NestedMessage();
        byte[] frame = MessageSerializer.Serialize(message);
        ReadOnlySequence<byte> segmented = Segments(frame, 1, 4, frame.Length - 1);

        AllTypesMessage? roundTrip = MessageSerializer.Deserialize<AllTypesMessage>(segmented);

        Assert.NotNull(roundTrip);
        Assert.Equal(message.Text, roundTrip!.Text);
        Assert.Equal(message.Blob, roundTrip.Blob);
    }

    [Fact]
    public void ReadOnlySequence_deserialize_rejects_an_empty_sequence()
    {
        Assert.Throws<ArgumentException>(() => MessageSerializer.Deserialize<FlatMessage>(ReadOnlySequence<byte>.Empty));
    }

    [Fact]
    public void TryDeserialize_reports_need_more_data_without_parsing()
    {
        byte[] frame = MessageSerializer.Serialize(new FlatMessage { Value = 42 });
        ReadOnlySequence<byte> truncated = new(frame.AsSpan(0, frame.Length - 3).ToArray());

        var status = MessageSerializer.TryDeserialize<FlatMessage>(truncated, frame.Length, out FlatMessage? message, out long bytesNeeded);

        Assert.Equal(DeserializeStatus.NeedMoreData, status);
        Assert.Null(message);
        Assert.Equal(3, bytesNeeded);
    }

    [Fact]
    public void TryDeserialize_returns_need_more_data_even_for_an_unparseable_header()
    {
        // 0xFF is not a valid header; a partial frame must still short-circuit before parsing (no exception flow control).
        ReadOnlySequence<byte> hostile = new(new byte[] { 0xFF });

        var status = MessageSerializer.TryDeserialize<FlatMessage>(hostile, 9, out _, out long bytesNeeded);

        Assert.Equal(DeserializeStatus.NeedMoreData, status);
        Assert.Equal(8, bytesNeeded);
    }

    [Fact]
    public void TryDeserialize_parses_only_the_declared_frame_length()
    {
        byte[] frame = MessageSerializer.Serialize(new NoIdMessage { Flag = 3, Note = "n" });
        byte[] padded = frame.Concat(new byte[] { 0xFF, 0xFF }).ToArray();

        var status = MessageSerializer.TryDeserialize<NoIdMessage>(new ReadOnlySequence<byte>(padded), frame.Length, out NoIdMessage? message, out long bytesNeeded);

        Assert.Equal(DeserializeStatus.Success, status);
        Assert.Equal(0, bytesNeeded);
        Assert.NotNull(message);
        Assert.Equal((byte)3, message!.Flag);

        // The union of both bytes is a NonId frame with trailing garbage — the full-span path must still reject it.
        Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize<NoIdMessage>(new ReadOnlySequence<byte>(padded)));
    }

    [Fact]
    public void TryDeserialize_rejects_a_frame_length_that_does_not_cover_the_frame()
    {
        byte[] frame = MessageSerializer.Serialize(new FlatMessage { Value = 42 });

        Assert.Throws<EndOfStreamException>(
            () => MessageSerializer.TryDeserialize<FlatMessage>(new ReadOnlySequence<byte>(frame), frame.Length - 1, out _, out _));
    }

    [Fact]
    public void TryDeserialize_rejects_a_frame_length_above_the_maximum_frame_size()
    {
        byte[] frame = MessageSerializer.Serialize(new FlatMessage { Value = 42 });
        var sequence = new ReadOnlySequence<byte>(frame);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => MessageSerializer.TryDeserialize<FlatMessage>(sequence, int.MaxValue, out _, out _));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => MessageSerializer.TryDeserialize(sequence, int.MaxValue, out object? _, out _));
    }

    [Fact]
    public void TryDeserialize_object_overload_dispatches_by_header()
    {
        byte[] frame = MessageSerializer.Serialize(new AllTypesMessage { Text = "dispatch" });

        var status = MessageSerializer.TryDeserialize(new ReadOnlySequence<byte>(frame), frame.Length, out object? message, out _);

        Assert.Equal(DeserializeStatus.Success, status);
        Assert.IsType<AllTypesMessage>(message);
        Assert.Equal("dispatch", ((AllTypesMessage)message!).Text);
    }

    [Fact]
    public void Stream_reader_returns_need_more_data_until_the_frame_arrives()
    {
        var message = new AllTypesMessage { Text = "partial", Blob = new byte[] { 9, 8, 7 } };
        byte[] frame = MessageSerializer.Serialize(message);
        var feed = new FeedStream { MaxReadPerCall = 4 };
        feed.Feed(frame.AsSpan(0, frame.Length - 1));

        using var reader = new MessageStreamReader(feed);

        Assert.Equal(DeserializeStatus.NeedMoreData, reader.TryReadFrame<AllTypesMessage>(frame.Length, out AllTypesMessage? partial));
        Assert.Null(partial);
        Assert.True(reader.BufferedBytes > 0);
        Assert.Equal(1, reader.NeededBytes);

        feed.Feed(frame.AsSpan(frame.Length - 1));

        Assert.Equal(DeserializeStatus.Success, reader.TryReadFrame<AllTypesMessage>(frame.Length, out AllTypesMessage? complete));
        Assert.NotNull(complete);
        Assert.Equal("partial", complete!.Text);
        Assert.Equal(new byte[] { 9, 8, 7 }, complete.Blob);
        Assert.Equal(0, reader.BufferedBytes);
        Assert.Equal(0, reader.NeededBytes);
    }

    [Fact]
    public void Stream_reader_object_overload_dispatches_by_header()
    {
        byte[] frame = MessageSerializer.Serialize(new AllTypesMessage { Text = "stream-object" });
        var feed = new FeedStream();
        feed.Feed(frame);
        using var reader = new MessageStreamReader(feed);

        Assert.Equal(DeserializeStatus.Success, reader.TryReadFrame(frame.Length, out object? message));

        Assert.IsType<AllTypesMessage>(message);
        Assert.Equal("stream-object", ((AllTypesMessage)message!).Text);
    }

    [Fact]
    public void Stream_reader_rejects_a_changed_frame_length_while_partial()
    {
        byte[] frame = MessageSerializer.Serialize(new FlatMessage { Value = 1 });
        var feed = new FeedStream { MaxReadPerCall = 2 };
        feed.Feed(frame.AsSpan(0, 3));
        using var reader = new MessageStreamReader(feed);

        Assert.Equal(DeserializeStatus.NeedMoreData, reader.TryReadFrame<FlatMessage>(frame.Length, out _));
        Assert.Throws<InvalidOperationException>(() => reader.TryReadFrame<FlatMessage>(frame.Length - 1, out _));
    }

    [Fact]
    public void Stream_reader_dispose_releases_the_stream_only_when_not_leave_open()
    {
        var owned = new MemoryStream(MessageSerializer.Serialize(new FlatMessage { Value = 3 }));
        new MessageStreamReader(owned).Dispose();
        Assert.False(owned.CanRead);

        var borrowed = new MemoryStream(MessageSerializer.Serialize(new FlatMessage { Value = 4 }));
        using (new MessageStreamReader(borrowed, leaveOpen: true))
        {
        }

        Assert.True(borrowed.CanRead);
        borrowed.Dispose();
    }

    [Fact]
    public void DeserializeFromStream_reads_exactly_one_frame_and_leaves_the_next()
    {
        byte[] first = MessageSerializer.Serialize(new FlatMessage { Value = 1 });
        byte[] second = MessageSerializer.Serialize(new FlatMessage { Value = 2 });
        using var stream = new MemoryStream(first.Concat(second).ToArray());

        Assert.Equal(1, MessageSerializer.DeserializeFromStream<FlatMessage>(stream, first.Length).Value);
        Assert.Equal(2, MessageSerializer.DeserializeFromStream<FlatMessage>(stream, second.Length).Value);
        Assert.Equal(second.Length, stream.Position - first.Length);
    }

    [Fact]
    public void DeserializeFromStream_reads_to_the_end_when_the_length_is_omitted()
    {
        using var stream = new MemoryStream(MessageSerializer.Serialize(new FlatMessage { Value = 3 }));

        Assert.Equal(3, MessageSerializer.DeserializeFromStream<FlatMessage>(stream).Value);
    }

    [Fact]
    public void DeserializeFromStream_throws_EndOfStream_when_the_stream_ends_mid_frame()
    {
        byte[] frame = MessageSerializer.Serialize(new FlatMessage { Value = 5 });
        using var stream = new MemoryStream(frame, 0, frame.Length - 1);

        Assert.Throws<EndOfStreamException>(() => MessageSerializer.DeserializeFromStream<FlatMessage>(stream, frame.Length));
    }

    [Fact]
    public void Generated_message_exposes_both_streaming_entry_points()
    {
        var (diagnostics, generated) = GeneratorProbe.Run("""
            [Message(MessageKind.Standalone, 201)]
            public partial class StreamProbe
            {
                public int Value { get; set; }
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Contains("Serialize(StreamProbe message, global::System.Buffers.IBufferWriter<byte> bufferWriter)", generated);
        Assert.Contains("Deserialize(global::System.Buffers.ReadOnlySequence<byte> data)", generated);
    }

    /// <summary>Lays one frame out across the given segment boundaries (byte counts before each new segment).</summary>
    static ReadOnlySequence<byte> Segments(byte[] data, params int[] boundaries)
    {
        var first = new Segment(data.AsMemory(0, boundaries[0]));
        Segment last = first;
        int offset = boundaries[0];
        for (int i = 1; i < boundaries.Length; i++)
        {
            last = last.Append(data.AsMemory(offset, boundaries[i] - offset));
            offset = boundaries[i];
        }

        last = last.Append(data.AsMemory(offset));
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        internal Segment(ReadOnlyMemory<byte> memory) => Memory = memory;

        internal Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    /// <summary>A sink that can drop its tail again, standing in for a transport discarding an aborted frame.</summary>
    sealed class DiscardableSink : IBufferWriter<byte>
    {
        byte[] _buffer = new byte[256];
        int _written;

        internal int WrittenCount => _written;
        internal ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _written);
        internal void DiscardLast(int count) => _written -= count;

        public void Advance(int count) => _written += count;

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            int available = Ensure(sizeHint);
            return _buffer.AsMemory(_written, available);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            int available = Ensure(sizeHint);
            return _buffer.AsSpan(_written, available);
        }

        int Ensure(int sizeHint)
        {
            int needed = Math.Max(sizeHint, 1);
            int size = _buffer.Length;
            while (size - _written < needed)
            {
                size *= 2;
            }

            if (size != _buffer.Length)
            {
                Array.Resize(ref _buffer, size);
            }

            return _buffer.Length - _written;
        }
    }

    /// <summary>A stream that hands out only the bytes fed so far and returns 0 (not EOF) when empty.</summary>
    sealed class FeedStream : Stream
    {
        readonly Queue<byte> _pending = new();
        internal int MaxReadPerCall { get; init; } = int.MaxValue;

        internal void Feed(ReadOnlySpan<byte> bytes)
        {
            foreach (byte value in bytes)
            {
                _pending.Enqueue(value);
            }
        }

        public override int Read(Span<byte> buffer)
        {
            int count = Math.Min(Math.Min(MaxReadPerCall, buffer.Length), _pending.Count);
            for (int i = 0; i < count; i++)
            {
                buffer[i] = _pending.Dequeue();
            }

            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
