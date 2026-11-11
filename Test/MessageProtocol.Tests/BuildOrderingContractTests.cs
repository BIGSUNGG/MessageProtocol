using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// KI-55: 이 타깃이 사라지거나 조건이 느슨해지면 병렬 빌드에서 생성기 DLL 이 소비 프로젝트의
/// 컴파일보다 늦게 만들어지는 경쟁(CS0006)이 조용히 되돌아온다. 빌드 스크립트 자체를 고정한다.
/// </summary>
public class BuildOrderingContractTests
{
    private static string ReadTargets()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MessageProtocol.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        var path = Path.Combine(dir!.FullName, "Source", "Directory.Build.targets");
        Assert.True(File.Exists(path), $"{path} 가 없다 — KI-55 의 생성기 선행 빌드가 제거됐다");
        return File.ReadAllText(path);
    }

    [Fact]
    public void the_generator_is_built_deterministically_before_every_consumer_compiles()
    {
        var xml = ReadTargets();

        Assert.Contains("EnsureMessageProtocolCodeGeneratorIsBuilt", xml);
        Assert.Contains("BeforeTargets=\"CoreCompile\"", xml);
        Assert.Contains("BuildInParallel=\"false\"", xml);
        Assert.Contains("MessageProtocol.CodeGenerator.csproj", xml);
        // 재진입 빌드로 소비자의 TargetFramework 전역 속성이 새면 NETSDK1005 로 죽는다.
        // 속성 순서·구분자 형태는 자유롭게 두고, 제거 대상 이름만 고정한다.
        Assert.Contains("RemoveProperties=", xml);
        Assert.Contains("TargetFramework", xml);
        Assert.Contains("TargetFrameworks", xml);
        Assert.Contains("RuntimeIdentifier", xml);
    }

    [Fact]
    public void the_generator_itself_and_design_time_builds_are_excluded()
    {
        var xml = ReadTargets();

        // 생성기 자신에게 적용되면 재귀 빌드가 된다.
        Assert.Contains("'$(MSBuildProjectName)' != 'MessageProtocol.CodeGenerator'", xml);
        // 디자인타임 빌드에서 생성기를 실제로 빌드하지 않는다.
        Assert.Contains("'$(DesignTimeBuild)' != 'true'", xml);
    }
}
