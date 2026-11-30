using System.IO.Compression;
using System.Reflection;
using System.Xml.Linq;
using MessageProtocol.Tests.Fixtures;
using MessageProtocol.UnityLink;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// 리뷰(lwave4-MP)가 공격한 거짓 통과 5종과 패키징 회귀를 고정한다. 검증기가 약해지면 여기서 실패한다.
/// 실기 IL2CPP 링커 실행은 이 저장소 범위 밖이다 (Document/Guides/Unity-Integration.md 의 한계 절).
/// </summary>
public class UnityLinkManifestVerifierTests
{
    static Assembly Consumer => typeof(FlatMessage).Assembly;

    static Assembly FixtureAssembly => typeof(MessageProtocol.NetStandardFixtures.FallbackCollections).Assembly;

    static string ConsumerName => Consumer.GetName().Name!;

    static string FixtureType => UnityLinkManifest.FormatTypeName(typeof(FlatMessage));

    static string ValidManifest() => UnityLinkManifest.Serialize(new[] { Consumer, FixtureAssembly });

    [Theory]
    [InlineData("nothing")]
    [InlineData("fields")]
    [InlineData("methods")]
    public void type_preservation_below_all_does_not_root_the_type(string level)
    {
        var document = XDocument.Parse(ValidManifest());
        var entry = Assert.Single(
            document.Descendants("type"),
            type => (string?)type.Attribute("fullname") == FixtureType);
        entry.SetAttributeValue("preserve", level);

        var coverage = UnityLinkManifest.CheckCoverage(new[] { Consumer }, document.ToString());

        Assert.False(coverage.IsCovered);
        Assert.Contains(coverage.Missing, missing => missing == $"{ConsumerName}: {FixtureType}");
    }

    [Fact]
    public void renamed_container_does_not_root_its_children()
    {
        var document = XDocument.Parse(ValidManifest());
        var container = Assert.Single(
            document.Root!.Elements("assembly"),
            assembly => (string?)assembly.Attribute("fullname") == ConsumerName);
        container.SetAttributeValue("fullname", "Renamed.Consumer.Assembly");

        var coverage = UnityLinkManifest.CheckCoverage(new[] { Consumer }, document.ToString());

        Assert.False(coverage.IsCovered);
        Assert.Contains(coverage.Missing, missing => missing == $"{ConsumerName}: {FixtureType}");
    }

    [Fact]
    public void type_entry_in_the_wrong_container_does_not_root_it()
    {
        var document = XDocument.Parse(ValidManifest());
        var container = Assert.Single(
            document.Root!.Elements("assembly"),
            assembly => (string?)assembly.Attribute("fullname") == ConsumerName);
        var entry = Assert.Single(
            container.Elements("type"),
            type => (string?)type.Attribute("fullname") == FixtureType);
        entry.Remove();

        var other = Assert.Single(
            document.Root!.Elements("assembly"),
            assembly => (string?)assembly.Attribute("fullname") == FixtureAssembly.GetName().Name);
        other.Add(entry);

        var coverage = UnityLinkManifest.CheckCoverage(new[] { Consumer }, document.ToString());

        Assert.False(coverage.IsCovered);
        Assert.Contains(coverage.Missing, missing => missing == $"{ConsumerName}: {FixtureType}");
    }

    [Fact]
    public void root_level_type_is_a_schema_error_and_does_not_root_anything()
    {
        var document = XDocument.Parse(ValidManifest());
        var container = Assert.Single(
            document.Root!.Elements("assembly"),
            assembly => (string?)assembly.Attribute("fullname") == ConsumerName);
        var entry = Assert.Single(
            container.Elements("type"),
            type => (string?)type.Attribute("fullname") == FixtureType);
        entry.Remove();
        document.Root!.AddFirst(
            new XElement("type", new XAttribute("fullname", FixtureType), new XAttribute("preserve", "all")));

        var text = document.ToString();
        var errors = UnityLinkManifest.ValidateSchema(text);
        Assert.Contains(errors, error => error.Contains("under <linker>", StringComparison.Ordinal));

        var coverage = UnityLinkManifest.CheckCoverage(new[] { Consumer }, text);
        Assert.False(coverage.IsCovered);
        Assert.Contains(coverage.Missing, missing => missing == $"{ConsumerName}: {FixtureType}");
    }

    [Fact]
    public void runtime_assembly_must_be_rooted_by_its_exact_name()
    {
        var renamed = XDocument.Parse(ValidManifest());
        var core = Assert.Single(
            renamed.Root!.Elements("assembly"),
            assembly => (string?)assembly.Attribute("fullname") == UnityLinkManifest.CoreAssemblyName);
        core.SetAttributeValue("fullname", "MessageProtocol.Runtime");

        var renamedCoverage = UnityLinkManifest.CheckCoverage(new[] { Consumer }, renamed.ToString());
        Assert.False(renamedCoverage.RuntimeRooted);
        Assert.False(renamedCoverage.IsCovered);

        var removed = XDocument.Parse(ValidManifest());
        Assert.Single(
                removed.Root!.Elements("assembly"),
                assembly => (string?)assembly.Attribute("fullname") == UnityLinkManifest.CoreAssemblyName)
            .Remove();

        var removedCoverage = UnityLinkManifest.CheckCoverage(new[] { Consumer }, removed.ToString());
        Assert.False(removedCoverage.RuntimeRooted);
        Assert.False(removedCoverage.IsCovered);
    }

    [Fact]
    public void core_assembly_constant_matches_the_loaded_runtime()
    {
        Assert.Equal(
            UnityLinkManifest.CoreAssemblyName,
            typeof(MessageProtocol.Serialize.MessageSerializer).Assembly.GetName().Name);
    }

    [Fact]
    public void package_validation_requires_the_unity_tilde_entry()
    {
        var shipped = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "link.xml"));
        var path = Path.Combine(Path.GetTempPath(), "messageprotocol-linkxml-" + Guid.NewGuid().ToString("N") + ".nupkg");
        try
        {
            WritePackage(path, (UnityLinkManifest.PackageEntryName, shipped));
            Assert.Empty(UnityLinkManifest.ValidatePackage(path));

            WritePackage(path, ("unity/link.xml", shipped));
            Assert.Contains(
                UnityLinkManifest.ValidatePackage(path),
                error => error.Contains(UnityLinkManifest.PackageEntryName, StringComparison.Ordinal));

            WritePackage(path, ("lib/netstandard2.1/MessageProtocol.Core.dll", "not a real assembly"));
            Assert.Contains(
                UnityLinkManifest.ValidatePackage(path),
                error => error.Contains(UnityLinkManifest.PackageEntryName, StringComparison.Ordinal));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void package_projects_pack_link_xml_under_unity_tilde()
    {
        var root = FindRepositoryRoot();
        foreach (var relative in new[]
                 {
                     "Source/MessageProtocol/MessageProtocol.csproj",
                     "Source/MessageProtocol.Core/MessageProtocol.Core.csproj",
                 })
        {
            var document = XDocument.Load(Path.Combine(root, relative));
            var item = Assert.Single(
                document.Descendants("None"),
                element =>
                {
                    var include = (string?)element.Attribute("Include") ?? (string?)element.Attribute("Update") ?? string.Empty;
                    return include.EndsWith("link.xml", StringComparison.OrdinalIgnoreCase);
                });

            Assert.Equal("true", (string?)item.Attribute("Pack"));
            Assert.StartsWith("unity~", (string?)item.Attribute("PackagePath") ?? string.Empty, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void out_file_name_must_be_exactly_link_xml()
    {
        Assert.True(UnityLinkManifest.IsLinkXmlFileName("Assets/MessageProtocol.Consumer/link.xml"));
        Assert.False(UnityLinkManifest.IsLinkXmlFileName("Assets/MessageProtocol.Consumer/messages.link.xml"));

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = UnityLinkCli.Run(
            new[]
            {
                "--assembly", Consumer.Location,
                "--out", Path.Combine(Path.GetTempPath(), "messages.link.xml"),
            },
            stdout,
            stderr);

        Assert.Equal(UnityLinkCli.UsageError, exit);
        Assert.Contains("link.xml", stderr.ToString(), StringComparison.Ordinal);
    }

    // Skips with a stated reason when the fixture assembly is absent, so a missing artifact can never pass silently.
    [UnityConsumerFixtureFact]
    public void consumer_with_a_missing_dependency_is_reported_as_cannot_verify()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, UnityConsumerFixtureFactAttribute.FixtureRelativePath);
        // The attribute already skipped when the file is absent; keep the hard check so a fixture lost mid-run fails.
        Assert.True(File.Exists(fixture), fixture);
        Assert.False(
            File.Exists(Path.Combine(AppContext.BaseDirectory, "UnityEngine.CoreModule.dll")),
            "the UnityEngine stub must not be copied into the test output");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = UnityLinkCli.Run(new[] { "--assembly", fixture }, stdout, stderr);

        Assert.Equal(UnityLinkCli.CannotVerify, exit);
        var message = stderr.ToString();
        Assert.Contains("cannot verify", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("UnityEngine.CoreModule", message, StringComparison.Ordinal);
    }

    [Fact]
    public void verifier_self_check_rejects_all_five_review_mutations()
    {
        var mutations = UnityLinkManifest.VerifyMutations(new[] { Consumer, FixtureAssembly }, ValidManifest());

        Assert.Equal(
            new[]
            {
                "preserve-nothing",
                "wrong-container-name",
                "root-level-type",
                "core-assembly-name",
                "missing-type",
            },
            mutations.Select(mutation => mutation.Name));
        Assert.All(mutations, mutation => Assert.True(mutation.Rejected, $"{mutation.Name}: {mutation.Observed}"));
    }

    static void WritePackage(string path, params (string Name, string Content)[] entries)
    {
        File.Delete(path);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(content);
        }
    }

    static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MessageProtocol.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("MessageProtocol.sln was not found above the test output directory.");
    }
}
