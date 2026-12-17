namespace EndPointBlank.Tests;

public class SensitiveHeadersTests
{
    [Theory]
    [InlineData("Authorization")]
    [InlineData("authorization")]
    [InlineData("Cookie")]
    [InlineData("Set-Cookie")]
    [InlineData("Proxy-Authorization")]
    [InlineData("X-Api-Key")]
    public void Credential_headers_are_sensitive(string name) => Assert.True(SensitiveHeaders.IsSensitive(name));

    [Theory]
    [InlineData("Accept")]
    [InlineData("Content-Type")]
    [InlineData("X-Request-Id")]
    [InlineData(null)]
    public void Ordinary_headers_are_not(string? name) => Assert.False(SensitiveHeaders.IsSensitive(name));

    [Fact]
    public void Without_drops_them_and_keeps_order()
    {
        var kept = SensitiveHeaders.Without(new[]
        {
            new KeyValuePair<string, string>("Accept", "json"),
            new KeyValuePair<string, string>("Authorization", "Bearer x"),
            new KeyValuePair<string, string>("X-Trace", "1"),
        });
        Assert.Equal(new[] { "Accept", "X-Trace" }, kept.Select(h => h.Key));
        Assert.Empty(SensitiveHeaders.Without(null));
    }
}
