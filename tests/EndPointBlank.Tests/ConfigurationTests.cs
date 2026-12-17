using EndPointBlank.Tests.Support;

namespace EndPointBlank.Tests;

public class ConfigurationTests
{
    private static EndPointBlankOptions WithEnv(IDictionary<string, string> env) =>
        new() { EnvironmentReader = name => env.TryGetValue(name, out var v) ? v : null };

    [Fact]
    public void Defaults_point_at_the_production_planes()
    {
        var options = WithEnv(new Dictionary<string, string>());
        Assert.Equal("https://in.endpointblank.com", options.BaseUrl);
        Assert.Equal("https://log.endpointblank.com", options.LogBaseUrl);
        Assert.Equal(300, options.CacheTtl);
        Assert.Equal(4, options.WorkerCount);
        Assert.Equal(LogMode.Direct, options.LogMode);
        Assert.True(options.TrustProxyHeaders);
        Assert.False(options.DeriveBaseUrlFromClientId);
        Assert.Null(options.ClientId);
    }

    [Fact]
    public void Every_setting_falls_back_to_its_environment_variable()
    {
        var options = WithEnv(new Dictionary<string, string>
        {
            ["ENDPOINTBLANK_CLIENT_ID"] = "id",
            ["ENDPOINTBLANK_CLIENT_SECRET"] = "secret",
            ["ENDPOINTBLANK_BASE_URL"] = "https://intake.example/",
            ["ENDPOINTBLANK_LOG_BASE_URL"] = "https://log.example",
            ["ENDPOINTBLANK_APP_NAME"] = "app",
            ["ENDPOINTBLANK_ENV"] = "production",
        });

        Assert.Equal("id", options.ClientId);
        Assert.Equal("secret", options.ClientSecret);
        Assert.Equal("https://intake.example", options.BaseUrl);
        Assert.Equal("https://log.example", options.LogBaseUrl);
        Assert.Equal("app", options.AppName);
        Assert.Equal("production", options.Environment);
    }

    [Fact]
    public void An_explicit_value_wins_over_the_environment()
    {
        var options = WithEnv(new Dictionary<string, string> { ["ENDPOINTBLANK_APP_NAME"] = "env" });
        options.AppName = "explicit";
        Assert.Equal("explicit", options.AppName);
    }

    [Fact]
    public void Urls_are_built_on_the_right_plane()
    {
        var options = TestRuntime.Options();
        Assert.Equal("https://intake.test/api/authorize", options.AuthorizeUrl);
        Assert.Equal("https://intake.test/api/access_token", options.AccessTokenUrl);
        Assert.Equal("https://intake.test/api/application_updates", options.EndpointUpdateUrl);
        Assert.Equal("https://log.test/api/application_logs", options.LogUrl);
        Assert.Equal("https://log.test/api/application_errors", options.ApplicationErrorsUrl);
        Assert.Equal("https://log.test/api/application_requests", options.RequestsUrl);
        Assert.Equal("https://log.test/api/application_responses", options.ResponsesUrl);
    }

    [Theory]
    [InlineData("https://in.endpointblank.com/api")]
    [InlineData("https://in.endpointblank.com/api/")]
    public void A_base_url_ending_in_api_is_refused_on_assignment(string url)
    {
        var options = WithEnv(new Dictionary<string, string>());
        var ex = Assert.Throws<ArgumentException>(() => options.BaseUrl = url);
        Assert.Contains("already ends in '/api'", ex.Message);
        Assert.Throws<ArgumentException>(() => options.LogBaseUrl = url);
    }

    [Fact]
    public void A_base_url_ending_in_api_from_the_environment_is_refused_on_read()
    {
        var options = WithEnv(new Dictionary<string, string> { ["ENDPOINTBLANK_BASE_URL"] = "https://x.test/api" });
        Assert.Throws<ConfigurationException>(() => options.BaseUrl);
    }

    [Fact]
    public void Cache_ttl_accepts_zero_and_refuses_negatives()
    {
        var options = new EndPointBlankOptions { CacheTtl = 0 };
        Assert.Equal(0, options.CacheTtl);
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => options.CacheTtl = -1);
        Assert.Contains("Set it to 0 to disable", ex.Message);
        Assert.Equal(0, options.CacheTtl);
    }

    [Fact]
    public void Worker_count_and_token_ttl_must_be_positive()
    {
        var options = new EndPointBlankOptions();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WorkerCount = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.TokenTtl = 0);
        options.TokenTtl = null;
        Assert.Null(options.TokenTtl);
    }

    [Theory]
    [InlineData("acme-a1b2c3.client", "acme-a1b2c3")]
    [InlineData("a-a1b2c3.x", "a-a1b2c3")]
    [InlineData("my.client", null)]
    [InlineData("acme-a1b2c3.", null)]
    [InlineData("acme-a1b2c3", null)]
    [InlineData("Acme-a1b2c3.client", null)]
    [InlineData("-acme-a1b2c3.client", null)]
    [InlineData("acme-a1b2c.client", null)]
    [InlineData("acme-a1b2c3\n.client", null)]
    [InlineData("abcdefghijklmnopqrstu-a1b2c3.client", null)]
    [InlineData(null, null)]
    public void Client_id_slug_must_have_the_exact_slug_shape(string? clientId, string? slug) =>
        Assert.Equal(slug, EndPointBlankOptions.ClientIdSlug(clientId));

    [Fact]
    public void Base_url_is_derived_from_a_slug_prefixed_client_id_only_when_asked()
    {
        var options = WithEnv(new Dictionary<string, string>());
        options.ClientId = "acme-a1b2c3.client";
        Assert.Equal("https://in.endpointblank.com", options.BaseUrl);

        options.DeriveBaseUrlFromClientId = true;
        Assert.Equal("https://acme-a1b2c3.in.endpointblank.com", options.BaseUrl);
        Assert.Equal("https://log.endpointblank.com", options.LogBaseUrl);

        options.BaseUrl = "https://explicit.test";
        Assert.Equal("https://explicit.test", options.BaseUrl);
    }

    [Fact]
    public void Configure_applies_a_change_atomically()
    {
        using var runtime = TestRuntime.Create(new StubServer());
        runtime.Configure(o => o.AppName = "renamed");
        Assert.Equal("renamed", runtime.Options.AppName);

        Assert.Throws<ArgumentOutOfRangeException>(() => runtime.Configure(o =>
        {
            o.AppName = "half";
            o.CacheTtl = -5;
        }));
        Assert.Equal("renamed", runtime.Options.AppName);
    }

    [Fact]
    public void Clone_copies_masking_rules_independently()
    {
        var options = new EndPointBlankOptions
        {
            MaskingRules = new[] { new Masking.MaskingRule { Target = "path", Regex = "x" } },
        };
        var copy = options.Clone();
        copy.MaskingRules = Array.Empty<Masking.MaskingRule>();
        Assert.Single(options.MaskingRules);
    }
}
