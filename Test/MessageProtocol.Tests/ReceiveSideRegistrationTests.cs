extern alias generator;

using generator::MessageProtocol.CodeGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using MessageProtocol;
using MessageProtocol.Serialize;
using System.IO;
using System.Reflection;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// The receive side has no lazy registration fallback. The dispatch tables are filled only by the generated
/// <c>[ModuleInitializer]</c>, and the CLR runs a module initializer lazily — just before the first method execution or static
/// field access in that assembly, not when the assembly is loaded. A receive-only process (protocol DLL + server DLL, handler
/// table built from <c>typeof</c>) therefore met its first frame with an empty table and a bare "not registered" exception that
/// named no cause. These tests pin both halves of the fix: the message now carries the wire decomposition plus the recovery step,
/// and <see cref="MessageSerializer.RegisterAssembly"/> runs the protocol assembly's module initializer on demand.
/// </summary>
public class ReceiveSideRegistrationTests
{
    // Dedicated id band (0x7Exxxx): nothing else in the corpus registers these values, so the process-wide dispatch tables stay
    // usable for the parallel test classes even though an Assembly loaded from memory can never be unloaded.
    const uint UnusedMessageIdValue = 0x7EA5A5;
    const uint UnusedGenericMessageIdValue = 0x7EA5A6;
    const uint LateRegisteredMessageIdValue = 0x7F01;

    [Fact]
    public void unregistered_id_failure_names_the_wire_decomposition_and_the_receive_side_recovery()
    {
        uint wireId = MessageWireFormat.ComposeMessageId(MessageFlag.Standalone, (byte)MessageCategory.Category5, UnusedMessageIdValue);
        byte[] frame = new byte[] { (byte)(wireId >> 24), (byte)(wireId >> 16), (byte)(wireId >> 8), (byte)wireId };

        // The exception type is part of the published contract (callers and the fuzz harness expect KeyNotFoundException) — only
        // the text is extended.
        var rejection = Assert.Throws<KeyNotFoundException>(() => MessageSerializer.Deserialize(frame));

        Assert.Contains("RegisterAssembly", rejection.Message);  // the recovery step for a receive-only process
        Assert.Contains("0x257EA5A5", rejection.Message);        // hex wire MessageId (header byte 0x25 + 3 id bytes)
        Assert.Contains("flags Standalone", rejection.Message);  // flags decomposition of the header nibble
        Assert.Contains("category 5", rejection.Message);        // category decomposition of the header nibble
    }

    [Fact]
    public void unregistered_generic_pair_failure_names_the_message_id_and_the_class_id()
    {
        uint wireId = MessageWireFormat.ComposeMessageId(MessageFlag.Generic, (byte)MessageCategory.Category0, UnusedGenericMessageIdValue);
        byte[] frame = new byte[]
        {
            (byte)(wireId >> 24), (byte)(wireId >> 16), (byte)(wireId >> 8), (byte)wireId,
            0x00, 0x00, 0x03,
        };

        var rejection = Assert.Throws<KeyNotFoundException>(() => MessageSerializer.Deserialize(frame));

        Assert.Contains("RegisterAssembly", rejection.Message);
        Assert.Contains("0x007EA5A6", rejection.Message); // wire MessageId
        Assert.Contains("0x000003", rejection.Message);   // wire ClassId
    }

    [Fact]
    public void register_assembly_publishes_the_generated_registrations_of_a_loaded_protocol_assembly()
    {
        const string Source = """
            using MessageProtocol;

            namespace LateProtocol
            {
                [Message(MessageKind.Standalone, 0x7F01)]
                public partial class LateRegisteredMessage
                {
                    public int Value { get; set; }
                }
            }
            """;

        byte[] assemblyImage = EmitProtocolAssembly(Source);

        uint wireId = MessageWireFormat.ComposeMessageId(MessageFlag.Standalone, (byte)MessageCategory.Category0, LateRegisteredMessageIdValue);
        byte[] frame = new byte[]
        {
            (byte)(wireId >> 24), (byte)(wireId >> 16), (byte)(wireId >> 8), (byte)wireId,
            0x15, 0x00, 0x00, 0x00, // payload: Value = 21 (little-endian)
        };

        // Nothing of the emitted protocol exists in the process yet, so the id cannot be registered: this is the receive-only
        // state the hint is about.
        var rejection = Assert.Throws<KeyNotFoundException>(() => MessageSerializer.Deserialize(frame));
        Assert.Contains("RegisterAssembly", rejection.Message);

        // Loading an assembly executes nothing inside it — the module initializer is still pending, so loading alone would leave
        // the first client frame failing. This is why the API exists instead of "just load the assembly".
        var protocol = Assembly.Load(assemblyImage);

        // Pin the premise with an assertion, not just prose: loading alone must still be unregistered, otherwise the
        // recovery call below would pass even if nothing were actually wired.
        var stillUnregistered = Assert.Throws<KeyNotFoundException>(() => MessageSerializer.Deserialize(frame));
        Assert.Contains("RegisterAssembly", stillUnregistered.Message);

        MessageSerializer.RegisterAssembly(protocol);

        var decoded = MessageSerializer.Deserialize(frame);
        Assert.Equal("LateProtocol.LateRegisteredMessage", decoded.GetType().FullName);
        Assert.Equal(21, (int)decoded.GetType().GetProperty("Value")!.GetValue(decoded)!);

        // Idempotent: a module initializer runs at most once, so a second call must not attempt to register the types again
        // (the registration path rejects duplicates with "already registered").
        MessageSerializer.RegisterAssembly(protocol);
        var decodedAgain = MessageSerializer.Deserialize(frame);
        Assert.Equal(21, (int)decodedAgain.GetType().GetProperty("Value")!.GetValue(decodedAgain)!);

        // The registration above is process-wide, so the contract drift gate must not see this in-memory assembly:
        // otherwise the golden snapshot would match or fail depending on which test class xUnit ran first.
        string golden = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Contracts", "message-catalog.json")).Replace("\r\n", "\n");
        string reviewed = MessageProtocol.ContractSnapshot.ContractSnapshotFile.Serialize(
            MessageProtocol.Tests.Contracts.ReviewedContracts.Filter(MessageProtocol.MessageCatalog.Snapshot()));
        Assert.Equal(golden, reviewed);
    }

    [Fact]
    public void a_throwing_module_initializer_surfaces_as_type_initialization_exception()
    {
        // Documented contract check: RegisterAssembly adds no catch/rethrow layer of its own, but the CLR still wraps an
        // exception escaping <Module>..cctor in TypeInitializationException with the original as InnerException - the same
        // shape Known-Issues KI-27 recorded for the lazy module-initializer path. A consumer catching a specific type must
        // therefore inspect the inner exception, and the documentation has to say so rather than promise the raw exception.
        byte[] image = EmitProtocolAssembly("""
            namespace ProbeNs
            {
                internal static class ThrowingInitializer
                {
                    [System.Runtime.CompilerServices.ModuleInitializer]
                    internal static void Initialize() => throw new System.InvalidOperationException("probe-boom");
                }
            }
            """);

        var assembly = Assembly.Load(image);
        var thrown = Assert.Throws<TypeInitializationException>(() => MessageSerializer.RegisterAssembly(assembly));
        var inner = Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.Equal("probe-boom", inner.Message);
        Assert.Contains("<Module>", thrown.Message);
    }

    /// <summary>
    /// Compiles <paramref name="source"/> with the generator into an in-memory assembly image (emit only, no load). Mirrors the
    /// harness used by <see cref="GeneratorDiagnosticTests"/> (TPA references + the runtime assembly): the emitted assembly binds to
    /// the same MessageProtocol.Core instance the tests use, so its <c>[ModuleInitializer]</c> writes into the process-wide
    /// dispatch tables.
    /// </summary>
    static byte[] EmitProtocolAssembly(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(MessageSerializer).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            "LateProtocolAssembly",
            new[] { CSharpSyntaxTree.ParseText(source) },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver.Create(new MessageCodeGenerator().AsSourceGenerator());
        driver = (CSharpGeneratorDriver)driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);

        // A generator crash (AD0001) leaves the compilation unchanged, so the error check below would pass vacuously.
        Assert.DoesNotContain(generatorDiagnostics, d => d.Id == "AD0001");
        var generatorErrors = generatorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(generatorErrors.Length == 0, string.Join(Environment.NewLine, generatorErrors.Select(d => d.ToString())));

        var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(d => d.ToString())));

        using var peStream = new MemoryStream();
        var emitResult = updated.Emit(peStream);
        Assert.True(emitResult.Success, string.Join("\n", emitResult.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return peStream.ToArray();
    }
}
