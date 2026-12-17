namespace EndPointBlank.Tests;

public class BaseUrlResolverTests
{
    private static InboundRequest Request(string? host = "API.Example.com:8443", string scheme = "https", int port = 8443, string? serverName = "api.example.com", IDictionary<string, string>? extra = null)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (host is not null)
        {
            headers["Host"] = host;
        }

        foreach (var (k, v) in extra ?? new Dictionary<string, string>())
        {
            headers[k] = v;
        }

        return new InboundRequest("GET", "/", headers) { Scheme = scheme, ServerName = serverName, ServerPort = port };
    }

    [Fact]
    public void Resolves_scheme_host_and_port_from_a_direct_request() =>
        Assert.Equal(new ReportedBaseUrl("https", "api.example.com", 8443), BaseUrlResolver.Resolve(Request()));

    [Fact]
    public void Omits_the_port_when_it_is_the_scheme_default() =>
        Assert.Equal(new ReportedBaseUrl("https", "api.example.com", null), BaseUrlResolver.Resolve(Request(host: "api.example.com", port: 443)));

    [Fact]
    public void Reports_what_the_caller_used_not_what_the_process_sees()
    {
        var request = Request("internal.svc:8080", "http", 8080, extra: new Dictionary<string, string>
        {
            ["X-Forwarded-Proto"] = "https",
            ["X-Forwarded-Host"] = "api.example.com",
            ["X-Forwarded-Port"] = "443",
        });
        Assert.Equal(new ReportedBaseUrl("https", "api.example.com", null), BaseUrlResolver.Resolve(request));
    }

    [Fact]
    public void Omits_the_connection_port_once_a_proxy_is_in_front()
    {
        var request = Request("api.example.com", "http", 8080, extra: new Dictionary<string, string> { ["X-Forwarded-Proto"] = "https" });
        Assert.Equal(new ReportedBaseUrl("https", "api.example.com", null), BaseUrlResolver.Resolve(request));
    }

    [Fact]
    public void Takes_the_last_forwarded_hop()
    {
        var resolved = BaseUrlResolver.Resolve(Request(extra: new Dictionary<string, string>
        {
            ["X-Forwarded-Proto"] = "https, http",
            ["X-Forwarded-Host"] = "evil.example, api.example.com",
        }));
        Assert.Equal("http", resolved.Scheme);
        Assert.Equal("api.example.com", resolved.Host);
    }

    [Fact]
    public void Omits_what_it_cannot_resolve() =>
        Assert.Equal(new ReportedBaseUrl(null, null, null), BaseUrlResolver.Resolve(new InboundRequest("GET", "/")));

    [Fact]
    public void Drops_a_host_not_shaped_like_a_hostname() =>
        Assert.Equal(new ReportedBaseUrl("https", null, 8443), BaseUrlResolver.Resolve(Request(host: "api.example.com/../evil", serverName: null)));

    [Fact]
    public void Ignores_forwarded_headers_when_they_are_not_trusted()
    {
        var request = Request("internal.svc:8080", "http", 8080, extra: new Dictionary<string, string>
        {
            ["X-Forwarded-Proto"] = "https",
            ["X-Forwarded-Host"] = "api.example.com",
        });
        Assert.Equal(new ReportedBaseUrl("https", "api.example.com", null), BaseUrlResolver.Resolve(request, true));
        Assert.Equal(new ReportedBaseUrl("http", "internal.svc", 8080), BaseUrlResolver.Resolve(request, false));
    }

    [Theory]
    [InlineData("HTTPS")]
    [InlineData("https:")]
    public void Normalizes_the_scheme(string proto) =>
        Assert.Equal("https", BaseUrlResolver.Resolve(Request(extra: new Dictionary<string, string> { ["X-Forwarded-Proto"] = proto })).Scheme);

    [Fact]
    public void Keeps_an_ipv6_literal_whole() =>
        Assert.Equal(new ReportedBaseUrl("https", "[2001:db8::1]", 8443), BaseUrlResolver.Resolve(Request(host: "[2001:DB8::1]:8443")));

    [Fact]
    public void Omits_scheme_and_port_when_only_host_and_port_are_forwarded() =>
        Assert.Equal(
            new ReportedBaseUrl(null, "api.example.com", null),
            BaseUrlResolver.Resolve(Request(extra: new Dictionary<string, string> { ["X-Forwarded-Host"] = "api.example.com", ["X-Forwarded-Port"] = "443" })));

    [Fact]
    public void Ignores_a_malformed_forwarded_port() =>
        Assert.Equal(
            new ReportedBaseUrl("https", "api.example.com", 9000),
            BaseUrlResolver.Resolve(Request("api.example.com:9000", "https", 8080, extra: new Dictionary<string, string> { ["X-Forwarded-Port"] = "not-a-port" })));

    [Fact]
    public void Keeps_a_host_at_the_dns_cap_and_drops_one_over()
    {
        var atCap = string.Join(".", Enumerable.Repeat(new string('a', 63), 3)) + "." + new string('b', 61);
        Assert.Equal(253, atCap.Length);
        Assert.Equal(atCap, BaseUrlResolver.Resolve(Request(host: atCap)).Host);
        Assert.Null(BaseUrlResolver.Resolve(Request(host: atCap + "c", serverName: null)).Host);
    }

    [Fact]
    public void Hostname_lowercases_and_strips_the_port()
    {
        Assert.Equal("api.example.com", BaseUrlResolver.HostnameOf(Request()));
        Assert.Equal("[2001:db8::1]", BaseUrlResolver.HostnameOf(Request(host: "[2001:DB8::1]:8443")));
    }

    [Fact]
    public void Hostname_ignores_forwarded_host()
    {
        var request = Request("internal.svc", extra: new Dictionary<string, string> { ["X-Forwarded-Host"] = "api.example.com" });
        Assert.Equal("internal.svc", BaseUrlResolver.HostnameOf(request));
        Assert.Equal("api.example.com", BaseUrlResolver.Resolve(request).Host);
    }

    [Fact]
    public void Hostname_falls_back_to_the_server_name()
    {
        Assert.Equal("api.example.com", BaseUrlResolver.HostnameOf(Request(host: null)));
        Assert.Equal("api.example.com", BaseUrlResolver.HostnameOf(Request(host: "")));
        Assert.Null(BaseUrlResolver.HostnameOf(Request(host: "", serverName: null)));
        Assert.Null(BaseUrlResolver.HostnameOf(Request(host: "api.example.com/../evil")));
        Assert.Null(BaseUrlResolver.HostnameOf(null));
    }
}
