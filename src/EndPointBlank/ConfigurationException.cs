namespace EndPointBlank;

/// <summary>
/// Raised when a setting the SDK cannot work without is missing or malformed: an unset or empty
/// <c>ClientId</c> or <c>ClientSecret</c> when the SDK builds the Basic header for a call to its own
/// intake, a base URL that already ends in <c>/api</c>, or a management key that is not one.
/// </summary>
/// <remarks>
/// Loud on purpose. Interpolating missing credentials would quietly send <c>Basic Og==</c> on every
/// call, which intake rejects with a 401: a misconfiguration dressed up as a revoked credential.
/// Nothing is sent when this is raised.
/// </remarks>
public sealed class ConfigurationException : Exception
{
    /// <summary>Creates the exception with its message.</summary>
    /// <param name="message">What is missing and how to set it.</param>
    public ConfigurationException(string message) : base(message)
    {
    }
}
