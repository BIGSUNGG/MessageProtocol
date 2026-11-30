using System.Xml.Linq;
using MessageProtocol.Tests.Fixtures;
using MessageProtocol.UnityLink;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// Unity 배포 산출물(link.xml)의 정적 검증. 이 저장소에는 Unity 배치모드가 없어 링커를 실제로 돌릴 수 없으므로,
/// 스키마·전수 포함·이름 규약만 여기서 고정하고 실기 검증은 UniNet 샌드박스에 맡긴다
/// (Document/Guides/Unity-Integration.md 의 한계 절).
/// </summary>
public class UnityLinkManifestTests
{
    static System.Reflection.Assembly ConsumerAssembly => typeof(FlatMessage).Assembly;

    [Fact]
    public void shipped_link_xml_is_schema_valid_and_roots_the_runtime_whole()
    {
        var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "link.xml"));

        Assert.Empty(UnityLinkManifest.ValidateRuntimeManifest(xml));

        var runtime = Assert.Single(
            XDocument.Parse(xml).Root!.Elements("assembly"),
            assembly => (string?)assembly.Attribute("fullname") == UnityLinkManifest.CoreAssemblyName);
        Assert.Equal("all", (string?)runtime.Attribute("preserve"));

        // A Core rename must fail here, not pass because the constant was renamed alongside the manifest.
        Assert.Equal(
            UnityLinkManifest.CoreAssemblyName,
            typeof(MessageProtocol.Serialize.MessageSerializer).Assembly.GetName().Name);
    }

    [Fact]
    public void generated_manifest_roots_every_message_type_of_the_consumer_assembly()
    {
        var xml = UnityLinkManifest.Serialize(new[] { ConsumerAssembly });

        Assert.Empty(UnityLinkManifest.ValidateSchema(xml));

        var declared = UnityLinkManifest.FindMessageTypes(ConsumerAssembly);
        Assert.NotEmpty(declared);
        Assert.Contains(UnityLinkManifest.CoreAssemblyName, xml);

        var coverage = UnityLinkManifest.CheckCoverage(new[] { ConsumerAssembly }, xml);
        Assert.True(coverage.RuntimeRooted);
        Assert.True(coverage.IsCovered, string.Join(Environment.NewLine, coverage.Missing));
        Assert.Equal(declared.Count, coverage.Total);

        foreach (var type in declared)
        {
            Assert.Contains(UnityLinkManifest.FormatTypeName(type), xml);
        }
    }

    [Fact]
    public void manifest_spans_several_consumer_assemblies()
    {
        var fixtures = typeof(MessageProtocol.NetStandardFixtures.FallbackCollections).Assembly;
        var xml = UnityLinkManifest.Serialize(new[] { ConsumerAssembly, fixtures, ConsumerAssembly });

        Assert.Empty(UnityLinkManifest.ValidateSchema(xml));

        var coverage = UnityLinkManifest.CheckCoverage(new[] { ConsumerAssembly, fixtures }, xml);
        Assert.True(coverage.IsCovered, string.Join(Environment.NewLine, coverage.Missing));
        Assert.Equal(
            UnityLinkManifest.FindMessageTypes(ConsumerAssembly).Count
            + UnityLinkManifest.FindMessageTypes(fixtures).Count,
            coverage.Total);

        var names = XDocument.Parse(xml).Root!.Elements("assembly")
            .Select(assembly => (string?)assembly.Attribute("fullname"))
            .ToArray();
        Assert.Contains("MessageProtocol.Tests", names);
        Assert.Contains("MessageProtocol.NetStandardFixtures", names);
    }

    [Fact]
    public void bare_assembly_entry_roots_everything_in_it()
    {
        // Unity 규약: 자식 없는 <assembly fullname="X"/> 는 어셈블리 전체 보존. Core 루트는 별도로 필요하다.
        var xml =
            $"<linker><assembly fullname=\"{UnityLinkManifest.CoreAssemblyName}\" preserve=\"all\" />" +
            "<assembly fullname=\"MessageProtocol.Tests\" /></linker>";

        var coverage = UnityLinkManifest.CheckCoverage(new[] { ConsumerAssembly }, xml);
        Assert.True(coverage.RuntimeRooted);
        Assert.True(coverage.IsCovered);
    }

    [Fact]
    public void dropping_a_type_entry_is_reported_as_strippable()
    {
        var target = UnityLinkManifest.FormatTypeName(typeof(FlatMessage));
        var xml = UnityLinkManifest.Serialize(new[] { ConsumerAssembly });
        var mutated = string.Join(
            "\n",
            xml.Split('\n').Where(line => !line.Contains(target, StringComparison.Ordinal)));

        var coverage = UnityLinkManifest.CheckCoverage(new[] { ConsumerAssembly }, mutated);

        Assert.False(coverage.IsCovered);
        Assert.Contains(coverage.Missing, missing => missing.EndsWith($": {target}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<root/>", "root element")]
    [InlineData("<linker><assembly preserve=\"all\" /></linker>", "fullname")]
    [InlineData("<linker><assembly fullname=\"X\" preserve=\"everything\" /></linker>", "preservation level")]
    [InlineData("<linker><assembly fullname=\"X\"><method fullname=\"M\" /></assembly></linker>", "unsupported element")]
    [InlineData("<linker>", "not well-formed")]
    public void schema_check_rejects_malformed_manifests(string xml, string expected)
    {
        var errors = UnityLinkManifest.ValidateSchema(xml);

        Assert.Contains(errors, error => error.Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void type_names_follow_link_xml_il_conventions()
    {
        Assert.Equal(
            "MessageProtocol.Tests.Fixtures.GenericEnvelope`1",
            UnityLinkManifest.FormatTypeName(typeof(GenericEnvelope<>)));

        var nested = UnityLinkManifest.FormatTypeName(typeof(Nested));
        Assert.EndsWith("/Nested", nested, StringComparison.Ordinal);
        Assert.DoesNotContain("+", nested);
        Assert.DoesNotContain("+", UnityLinkManifest.FormatTypeName(typeof(GenericEnvelope<>)));
    }

    // link.xml 은 중첩 타입을 '+' 가 아니라 '/' 로 적는다 — 규약이 뒤집히면 여기서 잡힌다.
    sealed class Nested
    {
    }
}
