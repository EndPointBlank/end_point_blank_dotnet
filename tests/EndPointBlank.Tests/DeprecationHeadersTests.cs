using System.Text.Json.Nodes;

namespace EndPointBlank.Tests;

public class DeprecationHeadersTests
{
    [Theory]
    [InlineData("2023-06-30T23:59:59Z", "@1688169599", "Fri, 30 Jun 2023 23:59:59 GMT")]
    [InlineData("2026-01-01T00:00:00Z", "@1767225600", "Thu, 01 Jan 2026 00:00:00 GMT")]
    [InlineData("2026-03-09T05:00:00Z", "@1773032400", "Mon, 09 Mar 2026 05:00:00 GMT")]
    [InlineData("2026-08-01T14:15:16Z", "@1785593716", "Sat, 01 Aug 2026 14:15:16 GMT")]
    [InlineData("2026-11-11T11:11:11Z", "@1794395471", "Wed, 11 Nov 2026 11:11:11 GMT")]
    public void Shared_vectors(string iso, string deprecation, string sunset)
    {
        var headers = DeprecationHeaders.Build(new JsonObject { ["deprecated_at"] = iso, ["sunset_at"] = iso });
        Assert.Equal(deprecation, headers["Deprecation"]);
        Assert.Equal(sunset, headers["Sunset"]);
    }

    [Fact]
    public void Converts_a_non_utc_input_rather_than_relabelling_it() =>
        Assert.Equal("Wed, 31 Dec 2025 22:00:00 GMT", DeprecationHeaders.Build(new JsonObject { ["sunset_at"] = "2026-01-01T00:00:00+02:00" })["Sunset"]);

    [Fact]
    public void Deprecation_drops_subsecond_precision() =>
        Assert.Equal("@1688169599", DeprecationHeaders.Build(new JsonObject { ["deprecated_at"] = "2023-06-30T23:59:59.750Z" })["Deprecation"]);

    [Fact]
    public void Deprecation_alone_when_there_is_no_sunset()
    {
        var headers = DeprecationHeaders.Build(new JsonObject { ["deprecated_at"] = "2026-01-01T00:00:00Z", ["sunset_at"] = null });
        Assert.True(headers.ContainsKey("Deprecation"));
        Assert.False(headers.ContainsKey("Sunset"));
    }

    [Fact]
    public void Returns_nothing_for_nothing_or_bad_values()
    {
        Assert.Empty(DeprecationHeaders.Build(null));
        Assert.Empty(DeprecationHeaders.Build(new JsonObject()));
        Assert.Empty(DeprecationHeaders.Build(new JsonObject { ["deprecated_at"] = 12345 }));
        Assert.Empty(DeprecationHeaders.Build(new JsonObject { ["deprecated_at"] = "not a date" }));
    }

    [Fact]
    public void Still_emits_the_good_half()
    {
        var headers = DeprecationHeaders.Build(new JsonObject { ["deprecated_at"] = "2026-01-01T00:00:00Z", ["sunset_at"] = "garbage" });
        Assert.Equal("@1767225600", headers["Deprecation"]);
        Assert.False(headers.ContainsKey("Sunset"));
    }

    [Fact]
    public void Apply_does_not_override_a_header_the_application_set()
    {
        var existing = new Dictionary<string, string> { ["Sunset"] = "Mon, 01 Jan 2035 00:00:00 GMT" };
        DeprecationHeaders.Apply(
            new JsonObject { ["sunset_at"] = "2026-11-11T11:11:11Z", ["deprecated_at"] = "2026-01-01T00:00:00Z" },
            existing.ContainsKey,
            (k, v) => existing[k] = v);
        Assert.Equal("Mon, 01 Jan 2035 00:00:00 GMT", existing["Sunset"]);
        Assert.Equal("@1767225600", existing["Deprecation"]);
    }

    [Fact]
    public void Value_helpers_format_a_moment()
    {
        var moment = DateTimeOffset.Parse("2026-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("@1767225600", DeprecationHeaders.DeprecationValue(moment));
        Assert.Equal("Thu, 01 Jan 2026 00:00:00 GMT", DeprecationHeaders.SunsetValue(moment));
    }
}
