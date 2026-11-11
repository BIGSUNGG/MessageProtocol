extern alias generator;

using MessageProtocol.Serialize;
using MessageProtocol.Tests.Fixtures;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// KI-14 regression: nested-object deserialization recursion had no depth limit. A hostile peer could send a small frame of
/// nothing but <c>ReferenceKind.NewObject</c> bytes for a self-referencing message (verified by experiment: 20,005 bytes) and
/// kill the process instantly with a stack overflow (uncatchable — 5,005 bytes survived, 20,005 bytes died).
/// The reader now counts nesting depth, and generated code plus <see cref="MessageSerializer.DeserializeFromReader"/> call
/// Enter/Leave at recursion points, rejecting over-limit input with <see cref="InvalidDataException"/>.
/// </summary>
public class NestingDepthTests
{
    [Fact]
    public void nesting_beyond_the_default_limit_is_rejected_with_invaliddataexception_instead_of_stack_overflow()
    {
        byte[] payload = BuildChainPayload(MessageBufferReader.DefaultMaxNestingDepth + 1);

        var exception = Assert.Throws<InvalidDataException>(
            () => MessageSerializer.Deserialize<ChainMessage>(payload));

        Assert.Contains(MessageBufferReader.DefaultMaxNestingDepth.ToString(), exception.Message);
    }

    [Fact]
    public void object_dispatch_path_applies_the_same_limit()
    {
        byte[] payload = BuildChainPayload(MessageBufferReader.DefaultMaxNestingDepth + 1);

        Assert.Throws<InvalidDataException>(() => MessageSerializer.Deserialize(payload));
    }

    [Fact]
    public void nesting_exactly_at_the_default_limit_decodes_normally()
    {
        int depth = MessageBufferReader.DefaultMaxNestingDepth;
        byte[] payload = BuildChainPayload(depth);

        var roundTrip = MessageSerializer.Deserialize<ChainMessage>(payload);

        Assert.Equal(depth, CountChain(roundTrip));
    }

    [Fact]
    public void raising_the_limit_via_the_reader_constructor_allows_deeper_graphs()
    {
        int depth = 200;
        byte[] payload = BuildChainPayload(depth);
        var reader = new MessageBufferReader(payload, 512);

        var roundTrip = MessageSerializer.Deserialize<ChainMessage>(ref reader);

        Assert.Equal(depth, CountChain(roundTrip));
        // The counter decrements in matching pairs as the recursion unwinds.
        Assert.Equal(0, reader.NestingDepth);
    }

    [Fact]
    public void shallow_but_wide_graphs_do_not_hit_the_limit()
    {
        var message = new WideChainMessage
        {
            Items = Enumerable.Range(0, 500).Select(_ => new ChainMessage()).ToList(),
        };

        var roundTrip = MessageSerializer.Deserialize<WideChainMessage>(MessageSerializer.Serialize(message));

        Assert.Equal(500, roundTrip.Items!.Count);
    }

    [Fact]
    public void existing_self_referencing_graph_round_trips_still_work_after_the_guard()
    {
        var a = new GraphMessage { Label = "a" };
        var b = new GraphMessage { Label = "b" };
        a.Next = b;
        b.Next = a;   // cycle — restored via a back-reference
        a.Other = b;

        var roundTrip = MessageSerializer.Deserialize<GraphMessage>(MessageSerializer.Serialize(a));

        Assert.Equal("b", roundTrip.Next!.Label);
        Assert.True(ReferenceEquals(roundTrip.Next.Next, roundTrip));
        Assert.True(ReferenceEquals(roundTrip.Other, roundTrip.Next));
    }

    [Fact]
    public void enter_is_rejected_at_the_limit_and_leave_never_goes_below_zero()
    {
        var reader = new MessageBufferReader(new byte[8], 2);

        reader.EnterNestedObject();
        reader.EnterNestedObject();
        Assert.Equal(2, reader.NestingDepth);

        // ref struct locals cannot be captured in lambdas, so this verifies directly via try/catch.
        Exception? thrown = null;
        try
        {
            reader.EnterNestedObject();
        }
        catch (Exception exception)
        {
            thrown = exception;
        }

        Assert.IsType<InvalidDataException>(thrown);
        Assert.Equal(2, reader.NestingDepth);   // a rejected Enter does not raise the depth

        reader.LeaveNestedObject();
        reader.LeaveNestedObject();
        reader.LeaveNestedObject();             // unpaired call — a negative depth must not disarm the guard
        Assert.Equal(0, reader.NestingDepth);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void non_positive_limit_is_rejected_at_reader_construction(int maxNestingDepth)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new MessageBufferReader(new byte[4], maxNestingDepth));
    }

    // ---------- Write path (KI-25) ----------

    [Fact]
    public void writer_and_reader_default_limits_are_intentionally_identical()
    {
        // With an asymmetry, a frame the sender wrote successfully could not be read by the receiver at default settings.
        Assert.Equal(MessageBufferReader.DefaultMaxNestingDepth, MessageBufferWriter.DefaultMaxNestingDepth);
    }

    [Fact]
    public void deep_chain_serialization_is_rejected_with_invalidoperationexception_instead_of_stack_overflow()
    {
        ChainMessage head = BuildChain(MessageBufferReader.DefaultMaxNestingDepth + 1);

        var exception = Assert.Throws<InvalidOperationException>(() => MessageSerializer.Serialize(head));

        Assert.Contains(MessageBufferWriter.DefaultMaxNestingDepth.ToString(), exception.Message);
    }

    [Fact]
    public void dispatch_member_cyclic_graph_is_written_finitely_via_back_references()
    {
        // Before the KI-9 resolution, dispatch members did not track back-references, so this cycle made write recursion infinitely
        // deep (process death); the KI-25 depth guard only converted that into InvalidOperationException.
        // The caller-side SerializeContext's object-id tracking now propagates into dispatch writes, terminating the cycle's second
        // visit with a back-reference — reference identity is restored with finite wire instead of an exception.
        var envelope = new CommandEnvelope();
        envelope.Command = new WrapCommand { Seq = 1, Inner = envelope };

        byte[] bytes = MessageSerializer.Serialize(envelope);
        var back = MessageSerializer.Deserialize<CommandEnvelope>(bytes)!;

        var wrap = Assert.IsType<WrapCommand>(back.Command);
        Assert.Equal(1L, wrap.Seq);
        // The wrap instance reached via both paths (directly from the root, and around through Inner.Command) is identical.
        Assert.Same(wrap, Assert.IsType<WrapCommand>(wrap.Inner!.Command));
        // Being a cycle, deserializing again yields the same shape (finite and stable).
        var again = MessageSerializer.Deserialize<CommandEnvelope>(MessageSerializer.Serialize(back));
        Assert.IsType<WrapCommand>(again!.Command);
    }

    [Fact]
    public void deep_dispatch_chain_is_rejected_with_invalidoperationexception_instead_of_stack_overflow()
    {
        // The KI-25 guard remains valid: back-reference termination only works for "revisiting an already-registered instance",
        // so a deep dispatch chain where every level is a new instance (no sharing) is still rejected by the depth limit.
        var head = BuildDispatchChain(MessageBufferReader.DefaultMaxNestingDepth + 1);

        var exception = Assert.Throws<InvalidOperationException>(() => MessageSerializer.Serialize(head));

        Assert.Contains(MessageBufferWriter.DefaultMaxNestingDepth.ToString(), exception.Message);
    }

    static CommandEnvelope BuildDispatchChain(int depth)
    {
        // envelope → wrap (dispatch) → envelope → … a new instance per level — a deep chain with no sharing or cycles.
        var tail = new CommandEnvelope();
        for (int i = 0; i < depth; i++)
        {
            tail = new CommandEnvelope { Command = new WrapCommand { Seq = depth - i, Inner = tail } };
        }
        return tail;
    }

    [Fact]
    public void raising_the_writer_limit_writes_deep_chains_and_rereads_with_a_matching_reader_limit()
    {
        int links = 200;
        ChainMessage head = BuildChain(links);

        var writer = MessageBufferWriter.Create(256, 512);
        byte[] bytes;
        try
        {
            MessageSerializer.Serialize(head, ref writer);
            bytes = writer.ToArray();
            Assert.Equal(0, writer.NestingDepth);   // decrements in matching pairs as the recursion unwinds
        }
        finally
        {
            writer.Dispose();
        }

        var reader = new MessageBufferReader(bytes, 512);
        var roundTrip = MessageSerializer.Deserialize<ChainMessage>(ref reader);

        Assert.Equal(links, CountChain(roundTrip));
    }

    [Fact]
    public void shallow_but_wide_graph_serialization_does_not_hit_the_write_limit()
    {
        var message = new WideChainMessage
        {
            Items = Enumerable.Range(0, 500).Select(_ => new ChainMessage()).ToList(),
        };

        var roundTrip = MessageSerializer.Deserialize<WideChainMessage>(MessageSerializer.Serialize(message));

        Assert.Equal(500, roundTrip.Items!.Count);
    }

    [Fact]
    public void writer_enter_is_rejected_at_the_limit_and_leave_never_goes_below_zero()
    {
        var writer = MessageBufferWriter.Create(8, 2);

        writer.EnterNestedObject();
        writer.EnterNestedObject();
        Assert.Equal(2, writer.NestingDepth);

        // ref struct locals cannot be captured in lambdas, so this verifies directly via try/catch.
        Exception? thrown = null;
        try
        {
            writer.EnterNestedObject();
        }
        catch (Exception exception)
        {
            thrown = exception;
        }

        Assert.IsType<InvalidOperationException>(thrown);
        Assert.Equal(2, writer.NestingDepth);   // a rejected Enter does not raise the depth

        writer.LeaveNestedObject();
        writer.LeaveNestedObject();
        writer.LeaveNestedObject();             // unpaired call — a negative depth must not disarm the guard
        Assert.Equal(0, writer.NestingDepth);
        writer.Dispose();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void non_positive_limit_is_rejected_at_writer_construction(int maxNestingDepth)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => MessageBufferWriter.Create(16, maxNestingDepth));
    }

    // ---------- Value-type recursion (KI-14) ----------
    //
    // The original KI-14 analysis concluded a struct can never recurse because "a struct cannot contain itself". It can — through
    // a collection: RecursiveNode[] re-enters __ReadPayload_RecursiveNode once per element, so the depth counter never saw those
    // frames. A few hundred KB of untrusted frame therefore recursed to tens of thousands of levels and killed the process with an
    // uncatchable stack overflow instead of raising InvalidDataException. The generator now wraps only self-reaching structs.

    [Fact]
    public void recursive_struct_read_beyond_the_default_limit_is_rejected_with_invaliddataexception()
    {
        // Written by a trusted writer with raised limits, so the frame is legal bytes; only the default reader limit rejects it.
        byte[] frame = SerializeNodeChain(200);

        var exception = Assert.Throws<InvalidDataException>(
            () => MessageSerializer.Deserialize<RecursiveTreeMessage>(frame));

        Assert.Contains(MessageBufferReader.DefaultMaxNestingDepth.ToString(), exception.Message);
    }

    [Fact]
    public void recursive_struct_read_at_a_raised_limit_succeeds()
    {
        // Reverse guard: the new guard must not reject legitimate deep value-type graphs.
        int links = 200;
        byte[] frame = SerializeNodeChain(links);
        var reader = new MessageBufferReader(frame, 1024);

        var roundTrip = MessageSerializer.Deserialize<RecursiveTreeMessage>(ref reader);

        var node = roundTrip.Root;
        var children = node.Children;
        int decodedLinks = 0;
        while (children is { Length: > 0 })
        {
            Assert.Equal(decodedLinks, node.Id);   // the id chain survives in order
            node = Assert.Single(children);
            decodedLinks++;
            children = node.Children;
        }

        Assert.Equal(links, decodedLinks);
        Assert.Equal(links, node.Id);
        Assert.Equal(0, reader.NestingDepth);      // Enter/Leave stayed paired while unwinding
    }

    [Fact]
    public void recursive_struct_write_beyond_the_write_limit_is_rejected_with_invalidoperationexception()
    {
        // Symmetric with KI-25 on the class path: the sender side must fail loudly rather than mirror an unbounded recursion.
        var tree = new RecursiveTreeMessage
        {
            Root = BuildNodeChain(MessageBufferWriter.DefaultMaxNestingDepth + 1),
        };

        var exception = Assert.Throws<InvalidOperationException>(() => MessageSerializer.Serialize(tree));

        Assert.Contains(MessageBufferWriter.DefaultMaxNestingDepth.ToString(), exception.Message);
    }

    [Fact]
    public void non_recursive_struct_payload_does_not_emit_depth_guards()
    {
        // Each generated text holds exactly one host message plus one struct payload, so any Enter/Leave pair in it can only come
        // from that payload's helper. Guarding a flat payload would burn depth (and hit limits) for nothing, so the discrimination
        // has to be exact in both directions.
        string flat = GenerateSource("""
            [Message(MessageKind.Standalone, 1)]
            public partial class FlatHostMessage { public FlatPoint P; }

            public struct FlatPoint { public int X; public int Y; }
            """);

        string recursive = GenerateSource("""
            [Message(MessageKind.Standalone, 1)]
            public partial class TreeHostMessage { public RecursiveNode Root; }

            public struct RecursiveNode { public int Id; public RecursiveNode[] Children; }
            """);

        Assert.DoesNotContain("EnterNestedObject", flat);
        Assert.DoesNotContain("LeaveNestedObject", flat);
        Assert.Contains("__WritePayload_", flat);   // the payload helper itself is still emitted (flat, just unguarded)

        // Two guard pairs per direction: the host member re-entry and the self re-entry inside the struct's own helper.
        Assert.Equal(2, CountOccurrences(recursive, "writer.EnterNestedObject();"));
        Assert.Equal(2, CountOccurrences(recursive, "writer.LeaveNestedObject();"));
        Assert.Equal(2, CountOccurrences(recursive, "reader.EnterNestedObject();"));
        Assert.Equal(2, CountOccurrences(recursive, "reader.LeaveNestedObject();"));

        // Executed end to end in this very assembly: the flat struct payload (the same shape the test above saw unguarded) round-trips.
        var flatRoundTrip = MessageSerializer.Deserialize<FlatPointMessage>(
            MessageSerializer.Serialize(new FlatPointMessage { P = new FlatPoint { X = 3, Y = 4 } }));
        Assert.Equal(3, flatRoundTrip.P.X);
        Assert.Equal(4, flatRoundTrip.P.Y);
    }

    /// <summary>Builds a single-child chain of value-type nodes links long (node count is links + 1), assembled iteratively.</summary>
    static RecursiveNode BuildNodeChain(int links)
    {
        var node = new RecursiveNode { Id = links };
        for (int i = links - 1; i >= 0; i--)
        {
            node = new RecursiveNode { Id = i, Children = new[] { node } };
        }

        return node;
    }

    /// <summary>Serializes a links-long node chain with raised write limits, so a rejected frame can only be the reader's doing.</summary>
    static byte[] SerializeNodeChain(int links)
    {
        var tree = new RecursiveTreeMessage { Root = BuildNodeChain(links) };
        var writer = MessageBufferWriter.Create(256, 1024);
        try
        {
            MessageSerializer.Serialize(tree, ref writer);
            return writer.ToArray();
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>
    /// Minimal generator harness following the GeneratorDiagnosticTests pattern (that file's helpers are private to it): parse the
    /// source, run the source generator, and concatenate every generated file into one string.
    /// </summary>
    static string GenerateSource(string body)
    {
        string source = "using MessageProtocol;\nnamespace DepthGuardNs\n{\n" + body + "\n}\n";
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(System.IO.Path.PathSeparator)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(MessageSerializer).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            "NestingDepthGeneratorTest",
            new[] { CSharpSyntaxTree.ParseText(source) },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        // Fully qualified through the `generator` alias, so importing the generator namespace cannot introduce extension
        // methods or type names that clash with this assembly's contracts.
        var driver = CSharpGeneratorDriver.Create(
            new generator::MessageProtocol.CodeGenerator.MessageCodeGenerator().AsSourceGenerator());
        driver = (CSharpGeneratorDriver)driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);

        // The text assertions below only mean something if the generator actually ran clean and its output compiles: a
        // swallowed AD0001 or a generated compile error would let "the emitted text lacks X" pass for the wrong reason.
        // A generator crash surfaces as AD0001, which Roslyn reports as a *Warning*, so the severity filter below
        // would miss it; check the id explicitly as well.
        Assert.DoesNotContain(generatorDiagnostics, static d => d.Id == "AD0001");
        var generatorErrors = generatorDiagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(generatorErrors.Length == 0, string.Join(Environment.NewLine, generatorErrors.Select(static d => d.ToString())));

        var compileErrors = updated.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(compileErrors.Length == 0, string.Join(Environment.NewLine, compileErrors.Select(static d => d.ToString())));

        return string.Concat(
            driver.GetRunResult().Results.SelectMany(static result => result.GeneratedSources).Select(static generated => generated.SourceText.ToString()));
    }

    static int CountOccurrences(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    /// <summary>Builds a chain of self-references links long (node count is links + 1). Assembled iteratively, without recursion.</summary>
    static ChainMessage BuildChain(int links)
    {
        var head = new ChainMessage();
        var tail = head;
        for (int i = 0; i < links; i++)
        {
            tail.Next = new ChainMessage();
            tail = tail.Next;
        }

        return head;
    }

    /// <summary>
    /// Assembles the hostile frame directly as bytes — building an object graph and serializing it would make the write side
    /// recurse just as deep first, so verifying only the receive path requires raw wire bytes.
    /// 4-byte header + 1 NewObject byte per level + 1 terminating Null byte.
    /// </summary>
    static byte[] BuildChainPayload(int depth)
    {
        byte[] serialized = MessageSerializer.Serialize(new ChainMessage());
        var payload = new byte[MessageWireFormat.IdHeaderSize + depth + 1];
        Array.Copy(serialized, payload, MessageWireFormat.IdHeaderSize);

        int position = MessageWireFormat.IdHeaderSize;
        for (int i = 0; i < depth; i++)
        {
            payload[position++] = (byte)MessageSerializer.ReferenceKind.NewObject;
        }

        payload[position] = (byte)MessageSerializer.ReferenceKind.Null;
        return payload;
    }

    /// <summary>Decoded chain length. Counted iteratively rather than recursively, so the verification itself uses no stack.</summary>
    static int CountChain(ChainMessage? head)
    {
        int count = 0;
        while (head?.Next is not null)
        {
            head = head.Next;
            count++;
        }

        return count;
    }
}
