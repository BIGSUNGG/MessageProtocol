using System.IO;
using Xunit;

namespace MessageProtocol.Tests;

/// <summary>
/// Runs the test only when the Unity consumer fixture assembly (<c>Assembly-CSharp.dll</c>) was copied next to
/// the test binaries. xUnit v2 cannot skip at run time, so the decision is made at discovery and the reason is
/// reported with the test result — a missing fixture must never look like a passing test.
/// </summary>
public sealed class UnityConsumerFixtureFactAttribute : FactAttribute
{
    /// <summary>Path of the copied fixture, relative to the test output directory.</summary>
    public const string FixtureRelativePath = "unity-link-fixture/Assembly-CSharp.dll";

    public UnityConsumerFixtureFactAttribute()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, FixtureRelativePath);
        if (!File.Exists(fixture))
        {
            Skip = $"Unity consumer fixture is missing: {fixture}. "
                + "The Tests project copies it from Test/MessageProtocol.UnityConsumerFixture/bin/$(Configuration)/netstandard2.1 — "
                + "build the solution (or that project) with the same configuration and re-run.";
        }
    }
}
