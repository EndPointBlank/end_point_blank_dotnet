namespace EndPointBlank;

/// <summary>An answer from EndPointBlank's intake: its status and body text.</summary>
/// <param name="StatusCode">The HTTP status.</param>
/// <param name="Body">The body text, or <c>null</c> (an authorization served from the cache has none).</param>
public sealed record IntakeResponse(int StatusCode, string? Body);
