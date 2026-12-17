using System.Reflection;
using System.Text.RegularExpressions;

namespace EndPointBlank.Tests;

/// <summary>The version intake sees (x-epb-sdk, lib_version, User-Agent) is the version the package was built as.</summary>
public class VersionTests
{
    [Fact]
    public void The_reported_version_is_the_assembly_version()
    {
        var assembly = typeof(EndPointBlankSdk).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        // SourceLink appends "+<commit>" to the informational version; the package version is what precedes it.
        Assert.Equal(EndPointBlankSdk.Version, informational.Split('+')[0]);
        Assert.StartsWith(assembly.GetName().Version!.ToString(3), EndPointBlankSdk.Version, StringComparison.Ordinal);
    }

    [Fact]
    public void The_version_is_semver() =>
        Assert.Matches(new Regex(@"\A\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?\z"), EndPointBlankSdk.Version);

    [Fact]
    public void Both_packages_carry_the_same_version()
    {
        var core = typeof(EndPointBlankSdk).Assembly.GetName().Version;
        var aspNetCore = typeof(EndPointBlank.AspNetCore.ReportInteractionMiddleware).Assembly.GetName().Version;
        Assert.Equal(core, aspNetCore);
    }
}
