namespace EndPointBlank;

/// <summary>
/// The process-wide entry point for code that does not use dependency injection:
/// <see cref="Configure"/> once at startup, then use <see cref="Current"/>.
/// </summary>
/// <remarks>
/// <c>Version</c>, this library's version, is generated at build time from the MSBuild <c>Version</c> property in
/// <c>Directory.Build.props</c>, so the package version and what the SDK reports to intake cannot drift apart.
/// </remarks>
public static partial class EndPointBlankSdk
{
    private static readonly Lazy<EndPointBlankRuntime> Default = new(() => new EndPointBlankRuntime(new EndPointBlankOptions()));

    /// <summary>
    /// The process-wide runtime, created on first use with <c>ENDPOINTBLANK_*</c> environment fallbacks. It is never
    /// disposed: in <see cref="LogMode.Delayed"/>, call <c>await EndPointBlankSdk.Current.FlushAsync()</c> before the
    /// process exits, or reports still queued are lost.
    /// </summary>
    public static EndPointBlankRuntime Current => Default.Value;

    /// <summary>
    /// Changes the process-wide settings. Only what <paramref name="configure"/> sets changes; a setter that
    /// throws (a negative <c>CacheTtl</c>, a base URL ending in <c>/api</c>) applies nothing from the call.
    /// </summary>
    /// <param name="configure">The change.</param>
    public static void Configure(Action<EndPointBlankOptions> configure) => Current.Configure(configure);
}
