extern alias generator;

using generator::MessageProtocol.CodeGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Xunit;

namespace MessageProtocol.Tests.Contracts;

/// <summary>
/// The layout fingerprint exists to catch wire drift (ADR-0010). These tests drive the generator directly and read
/// the emitted constant, so the two halves of that promise are pinned: a wire-identical refactor (rename, field vs
/// property, comment, extra method) keeps the fingerprint, and a wire change (order, type, removal) breaks it.
/// </summary>
public sealed class LayoutFingerprintTests
{
    const string Header = """
        using MessageProtocol;
        using MessageProtocol.Serialize;
        namespace FingerprintNs
        {
        """;

    const string Footer = """
        }
        """;

    static readonly Regex FingerprintPattern = new(
        "const string LayoutFingerprint = \"([0-9a-f]{16})\";",
        RegexOptions.CultureInvariant);

    [Fact]
    public void wire_identical_refactors_keep_the_fingerprint()
    {
        string properties = Fingerprint("""
            [Message(MessageKind.Standalone, 5000)]
            public partial class Shape
            {
                public int First { get; set; }
                public short Second { get; set; }
            }
            """);

        Assert.Equal(properties, Fingerprint("""
            [Message(MessageKind.Standalone, 5000)]
            public partial class Shape
            {
                public int First;
                public short Second;
            }
            """));

        Assert.Equal(properties, Fingerprint("""
            // A comment changes nothing on the wire.
            [Message(MessageKind.Standalone, 5000)]
            public partial class Shape
            {
                public int RenamedFirst { get; set; }
                public short RenamedSecond { get; set; }

                public int Helper() => RenamedFirst + RenamedSecond;
            }
            """));
    }

    [Fact]
    public void wire_changes_alter_the_fingerprint()
    {
        string baseline = Fingerprint("""
            [Message(MessageKind.Standalone, 5000)]
            public partial class Shape
            {
                public int First { get; set; }
                public short Second { get; set; }
            }
            """);

        string reordered = Fingerprint("""
            [Message(MessageKind.Standalone, 5000)]
            public partial class Shape
            {
                public short Second { get; set; }
                public int First { get; set; }
            }
            """);

        string retyped = Fingerprint("""
            [Message(MessageKind.Standalone, 5000)]
            public partial class Shape
            {
                public long First { get; set; }
                public short Second { get; set; }
            }
            """);

        string removed = Fingerprint("""
            [Message(MessageKind.Standalone, 5000)]
            public partial class Shape
            {
                public int First { get; set; }
            }
            """);

        Assert.NotEqual(baseline, reordered);
        Assert.NotEqual(baseline, retyped);
        Assert.NotEqual(baseline, removed);
        Assert.NotEqual(reordered, retyped);
    }

    [Fact]
    public void a_nested_type_change_reaches_the_root_fingerprint()
    {
        const string withInt = """
            public partial class Node
            {
                public int Value { get; set; }
            }

            [Message(MessageKind.Standalone, 5000)]
            public partial class Root
            {
                public Node? Child { get; set; }
            }
            """;

        const string withLong = """
            public partial class Node
            {
                public long Value { get; set; }
            }

            [Message(MessageKind.Standalone, 5000)]
            public partial class Root
            {
                public Node? Child { get; set; }
            }
            """;

        Assert.NotEqual(Fingerprint(withInt), Fingerprint(withLong));
    }

    static string Fingerprint(string source)
    {
        var compilation = CreateCompilation(Header + source + Footer);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new MessageCodeGenerator().AsSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out ImmutableArray<Diagnostic> diagnostics);

        Assert.DoesNotContain(diagnostics, static d => d.Id == "AD0001");
        Assert.Empty(diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(updated.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        string generated = string.Concat(
            driver.GetRunResult().Results
                .SelectMany(static result => result.GeneratedSources)
                .Select(static generatedSource => generatedSource.SourceText.ToString()));

        Match match = FingerprintPattern.Match(generated);
        Assert.True(match.Success, $"No LayoutFingerprint constant was emitted for:\n{source}");
        return match.Groups[1].Value;
    }

    static CSharpCompilation CreateCompilation(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(Serialize.MessageSerializer).Assembly.Location));

        return CSharpCompilation.Create(
            "FingerprintTest",
            new[] { CSharpSyntaxTree.ParseText(source) },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }
}
