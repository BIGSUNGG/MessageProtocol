extern alias generator;

using generator::MessageProtocol.CodeGenerator;
using Microsoft.CodeAnalysis;
using System.Reflection;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// F07 — generator IDE experience: diagnostics point at the declaration/argument the developer must change, their
/// messages name the fix, and the descriptor catalog stays in sync with the released-rule documentation. The catalog
/// golden is the rollback probe: a new or renamed descriptor without a release-notes row fails here.
/// </summary>
public class GeneratorIdeExperienceTests
{
    /// <summary>Reflection over the descriptor table — the single source of truth for the emitted diagnostics.</summary>
    static IReadOnlyList<DiagnosticDescriptor> AllDescriptors()
    {
        return typeof(DiagnosticDescriptors)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(static field => field.FieldType == typeof(DiagnosticDescriptor))
            .Select(static field => (DiagnosticDescriptor)field.GetValue(null)!)
            .ToArray();
    }

    static Diagnostic SingleDiagnostic(string source, string id)
    {
        var (diagnostics, _) = GeneratorProbe.Run(source);
        return Assert.Single(diagnostics, diagnostic => diagnostic.Id == id);
    }

    /// <summary>The exact source text of the diagnostic's span — proves where the IDE puts the squiggle.</summary>
    static string LocationText(Diagnostic diagnostic)
    {
        Assert.NotNull(diagnostic.Location.SourceTree);
        return diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan);
    }

    const string ValidBody = """
        {
            public int Value { get; set; }
        }
        """;

    [Fact]
    public void Msgprot001_points_at_the_type_identifier_and_names_the_fix()
    {
        Diagnostic diagnostic = SingleDiagnostic(
            "[Message(MessageKind.Standalone, 200)]\npublic class NotPartial\n" + ValidBody,
            "MSGPROT001");

        Assert.Equal("NotPartial", LocationText(diagnostic));
        Assert.Contains("add the 'partial' modifier", diagnostic.GetMessage());
    }

    [Fact]
    public void Msgprot002_points_at_the_non_partial_containing_type()
    {
        Diagnostic diagnostic = SingleDiagnostic("""
            public class Outer
            {
                [Message(MessageKind.Standalone, 200)]
                public partial class Inner
                {
                    public int Value { get; set; }
                }
            }
            """,
            "MSGPROT002");

        Assert.Equal("Outer", LocationText(diagnostic));
        Assert.Contains("nested inside 'Outer'", diagnostic.GetMessage());
        Assert.Contains("must be partial", diagnostic.GetMessage());
    }

    [Fact]
    public void Msgprot005_points_at_the_out_of_range_id_argument()
    {
        Diagnostic diagnostic = SingleDiagnostic(
            "[Message(MessageKind.Standalone, 16777216)]\npublic partial class BadId\n" + ValidBody,
            "MSGPROT005");

        Assert.Equal("16777216", LocationText(diagnostic));
        Assert.Contains("Allowed range is 0 to 16777215", diagnostic.GetMessage());
    }

    [Fact]
    public void Msgprot005_points_at_a_named_id_argument()
    {
        Diagnostic diagnostic = SingleDiagnostic(
            "[Message(id: 16777216)]\npublic partial class BadNamedId\n" + ValidBody,
            "MSGPROT005");

        string location = LocationText(diagnostic);
        Assert.Contains("id:", location);
        Assert.Contains("16777216", location);
    }
    [Fact]
    public void Msgprot013_points_at_the_out_of_range_category_argument()
    {
        Diagnostic diagnostic = SingleDiagnostic(
            "[Message(MessageKind.Standalone, 5, (MessageCategory)16)]\npublic partial class BadCategory\n" + ValidBody,
            "MSGPROT013");

        Assert.Equal("(MessageCategory)16", LocationText(diagnostic));
    }

    [Fact]
    public void Msgprot018_points_at_the_message_attribute_usage()
    {
        Diagnostic diagnostic = SingleDiagnostic(
            "[Message(MessageKind.NonId, 5)]\npublic partial class NonIdWithId\n" + ValidBody,
            "MSGPROT018");

        string location = LocationText(diagnostic);
        Assert.StartsWith("Message(", location);
        Assert.Contains("NonId", location);
    }

    [Fact]
    public void Msgprot006_keeps_pointing_at_the_offending_member()
    {
        Diagnostic diagnostic = SingleDiagnostic(
            """
            [Message(MessageKind.Standalone, 200)]
            public partial class BadMember
            {
                public object? Value { get; set; }
            }
            """,
            "MSGPROT006");

        Assert.Equal("Value", LocationText(diagnostic));
    }

    [Fact]
    public void Diagnostic_catalog_matches_the_released_rule_documentation()
    {
        var documented = new Dictionary<string, string>(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        ReadReleaseRules("AnalyzerReleases.Shipped.md", documented, removed);
        ReadReleaseRules("AnalyzerReleases.Unshipped.md", documented, removed);
        foreach (string id in removed)
        {
            documented.Remove(id);
        }

        var descriptors = AllDescriptors();
        Assert.Equal(documented.Keys.OrderBy(static id => id, StringComparer.Ordinal),
            descriptors.Select(static descriptor => descriptor.Id).OrderBy(static id => id, StringComparer.Ordinal));

        foreach (DiagnosticDescriptor descriptor in descriptors)
        {
            Assert.Equal("MessageProtocol", descriptor.Category);
            Assert.Equal(documented[descriptor.Id], descriptor.DefaultSeverity.ToString());
        }
    }

    /// <summary>
    /// Reads <c>Rule ID | Category | Severity | Notes</c> rows. Rules listed under a "Removed" section are collected
    /// into <paramref name="removed"/> instead, because a retired rule must not keep a live descriptor.
    /// </summary>
    static void ReadReleaseRules(string fileName, Dictionary<string, string> rules, HashSet<string> removed)
    {
        string path = Path.Combine(RepositoryRoot(), "Source", "MessageProtocol.CodeGenerator", fileName);
        bool inRemovedSection = false;
        foreach (string line in File.ReadLines(path))
        {
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                inRemovedSection = line.Contains("Removed", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!line.StartsWith("MSGPROT", StringComparison.Ordinal))
            {
                continue;
            }

            string[] columns = line.Split('|');
            Assert.Equal(4, columns.Length);
            string id = columns[0].Trim();
            if (inRemovedSection)
            {
                removed.Add(id);
                continue;
            }

            rules[id] = columns[2].Trim();
        }
    }

    static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "MessageProtocol.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory!.FullName;
    }
}
