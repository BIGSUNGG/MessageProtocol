extern alias generator;

using generator::MessageProtocol.CodeGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Collections.Immutable;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// Drives the real generator over an in-memory compilation so a diagnostic or a generated constant can be asserted
/// without a fixture message existing in this assembly.
/// </summary>
static class GeneratorProbe
{
    const string Header = """
        using MessageProtocol;
        using MessageProtocol.Serialize;
        using System.Collections.Generic;
        namespace ProbeNs
        {
        """;

    const string Footer = """
        }
        """;

    public static (ImmutableArray<Diagnostic> Diagnostics, string Generated) Run(string source)
    {
        var compilation = CreateCompilation(Header + source + Footer);
        var driver = CSharpGeneratorDriver.Create(new MessageCodeGenerator().AsSourceGenerator());
        driver = (CSharpGeneratorDriver)driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

        // AD0001 is a generator crash, which Roslyn reports as a Warning — never let it pass as a normal diagnostic.
        Assert.DoesNotContain(diagnostics, static d => d.Id == "AD0001");

        string generated = string.Concat(
            driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()));

        var compileErrors = updated.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToImmutableArray();
        Assert.Empty(compileErrors);

        return (diagnostics, generated);
    }

    static CSharpCompilation CreateCompilation(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(static p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(Serialize.MessageSerializer).Assembly.Location));

        return CSharpCompilation.Create(
            "ProbeTest",
            new[] { CSharpSyntaxTree.ParseText(source) },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }
}
