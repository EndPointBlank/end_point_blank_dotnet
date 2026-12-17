using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EndPointBlank.Masking;

namespace EndPointBlank.Tests;

public class MaskingTests
{
    private static string Rr(string pattern, string input, string template) =>
        MaskingEngine.RegexReplaceAll(new Regex(pattern), input, template);

    [Theory]
    [InlineData(@"(\d{3})-(\d{2})-(\d{4})", "123-45-6789", "$1-XX-XXXX", "123-XX-XXXX")]
    [InlineData(@"(\d{4})-\d{4}-\d{4}-(\d{4})", "4111-1111-1111-1234", "$1-****-****-$2", "4111-****-****-1234")]
    [InlineData(@"(\d)", "ab1c2", "[$1]", "ab[1]c[2]")]
    [InlineData(@"(\d+)-(\d+)", "12-34", "$2/$1", "34/12")]
    [InlineData(@"(\d+)", "42", "$3", "")]
    [InlineData(@"\d", "5", "$$", "$")]
    [InlineData(@"\d", "5", "a$b", "a$b")]
    [InlineData(@"(\d)", "7", "$12", "")]
    [InlineData("x*", "abc", "-", "-a-b-c-")]
    public void Backreferences_follow_the_shared_template_rules(string pattern, string input, string template, string expected) =>
        Assert.Equal(expected, Rr(pattern, input, template));

    private static JsonNode? T(string json, string path) =>
        MaskingEngine.Transform(JsonNode.Parse(json), MaskingEngine.ParsePath(path), _ => "X");

    [Theory]
    [InlineData("{\"a\":1}", "$", "\"X\"")]
    [InlineData("{\"user\":{\"ssn\":\"abc\"}}", "$.user.ssn", "{\"user\":{\"ssn\":\"X\"}}")]
    [InlineData("{\"a\":{\"b\":1}}", "$['a']['b']", "{\"a\":{\"b\":\"X\"}}")]
    [InlineData("{\"items\":[10,20]}", "$.items[1]", "{\"items\":[10,\"X\"]}")]
    [InlineData("{\"a\":1,\"b\":2}", "$.*", "{\"a\":\"X\",\"b\":\"X\"}")]
    [InlineData("{\"l\":[1,2]}", "$.l[*]", "{\"l\":[\"X\",\"X\"]}")]
    [InlineData("{\"list\":[{\"k\":\"p\"},{\"k\":\"q\"}]}", "$.list[*].k", "{\"list\":[{\"k\":\"X\"},{\"k\":\"X\"}]}")]
    [InlineData("{\"a\":{\"password\":1},\"b\":{\"password\":2}}", "$..password", "{\"a\":{\"password\":\"X\"},\"b\":{\"password\":\"X\"}}")]
    [InlineData("{\"a\":1}", "$.zzz", "{\"a\":1}")]
    [InlineData("{\"l\":[1]}", "$.l[5]", "{\"l\":[1]}")]
    public void Jsonpath_subset(string input, string path, string expected) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), T(input, path)), T(input, path)?.ToJsonString());

    [Theory]
    [InlineData("$.a[?(@.x)]")]
    [InlineData("$.a[1:2]")]
    [InlineData("")]
    [InlineData(null)]
    public void Unsupported_paths_parse_to_null(string? path) => Assert.Null(MaskingEngine.ParsePath(path));

    private static MaskingRule Rule(string target, string? path = null, string? regex = null, string replacement = "...", bool enabled = true) =>
        new() { Target = target, Path = path, Regex = regex, ReplacementValue = replacement, Enabled = enabled };

    private static JsonObject Apply(JsonObject payload, string type, params MaskingRule[] rules) =>
        MaskingEngine.Apply(payload, type, rules, null);

    private static JsonNode? Body(JsonObject payload, string key) => JsonNode.Parse(payload[key]!.GetValue<string>());

    [Fact]
    public void Path_only_on_body()
    {
        var output = Apply(new JsonObject { ["request"] = "{\"user\":{\"ssn\":\"abc\"}}" }, "request", Rule("request_body", "$.user.ssn", replacement: "***"));
        Assert.Equal("***", Body(output, "request")!["user"]!["ssn"]!.GetValue<string>());
    }

    [Fact]
    public void Path_plus_regex_is_scoped()
    {
        var output = Apply(new JsonObject { ["request"] = "{\"note\":\"ssn 123-45-6789\"}" }, "request", Rule("request_body", "$.note", @"\d{3}-\d{2}-\d{4}", "XXX"));
        Assert.Equal("ssn XXX", Body(output, "request")!["note"]!.GetValue<string>());
    }

    [Fact]
    public void Regex_only_masks_every_leaf()
    {
        var output = Apply(new JsonObject { ["request"] = "{\"a\":\"x 123-45-6789\",\"b\":\"y\"}" }, "request", Rule("request_body", regex: @"\d{3}-\d{2}-\d{4}", replacement: "XXX"));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{\"a\":\"x XXX\",\"b\":\"y\"}"), Body(output, "request")));
    }

    [Fact]
    public void Header_target_masks_a_header_value()
    {
        var output = Apply(new JsonObject { ["headers"] = new JsonObject { ["Authorization"] = "secret", ["Accept"] = "json" } }, "request", Rule("request_headers", "$.Authorization", replacement: "***"));
        Assert.Equal("***", output["headers"]!["Authorization"]!.GetValue<string>());
        Assert.Equal("json", output["headers"]!["Accept"]!.GetValue<string>());
    }

    [Fact]
    public void Error_message_regex_with_backreferences()
    {
        var output = Apply(new JsonObject { ["message"] = "card 4111-1111-1111-1234 declined" }, "error", Rule("error_message", regex: @"(\d{4})-\d{4}-\d{4}-(\d{4})", replacement: "$1-****-****-$2"));
        Assert.Equal("card 4111-****-****-1234 declined", output["message"]!.GetValue<string>());
    }

    [Fact]
    public void Non_json_body_is_masked_raw()
    {
        var output = Apply(new JsonObject { ["request"] = "raw 123-45-6789" }, "request", Rule("request_body", regex: @"\d{3}-\d{2}-\d{4}", replacement: "XXX"));
        Assert.Equal("raw XXX", output["request"]!.GetValue<string>());
    }

    [Fact]
    public void A_path_rule_on_a_plain_string_is_a_noop()
    {
        var output = Apply(new JsonObject { ["path"] = "/users/123-45-6789" }, "request", Rule("path", "$.x", replacement: "_"));
        Assert.Equal("/users/123-45-6789", output["path"]!.GetValue<string>());
    }

    [Fact]
    public void A_bad_regex_and_a_disabled_rule_change_nothing()
    {
        var payload = new JsonObject { ["request"] = "{\"a\":\"x\"}" };
        Assert.Equal("x", Body(Apply(payload, "request", Rule("request_body", regex: "(", replacement: "_")), "request")!["a"]!.GetValue<string>());
        Assert.Equal("x", Body(Apply(payload, "request", Rule("request_body", "$.a", replacement: "_", enabled: false)), "request")!["a"]!.GetValue<string>());
    }

    [Fact]
    public void A_rule_for_another_record_type_is_ignored()
    {
        var output = Apply(new JsonObject { ["body"] = "secret", ["message"] = "secret" }, "response", Rule("error_message", regex: "secret", replacement: "x"));
        Assert.Equal("secret", output["message"]!.GetValue<string>());
        output = Apply(new JsonObject { ["body"] = "secret" }, "response", Rule("response_body", regex: "secret", replacement: "x"));
        Assert.Equal("x", output["body"]!.GetValue<string>());
    }

    [Fact]
    public void The_hook_runs_last_and_the_input_is_untouched()
    {
        var payload = new JsonObject { ["request"] = "{\"a\":\"x\"}" };
        var output = MaskingEngine.Apply(payload, "request", new[] { Rule("request_body", "$.a", replacement: "_") }, (p, type) =>
        {
            p["hooked"] = type;
            return p;
        });
        Assert.Equal("request", output["hooked"]!.GetValue<string>());
        Assert.Equal("{\"a\":\"x\"}", payload["request"]!.GetValue<string>());
    }

    [Fact]
    public void Masking_a_path_value_in_the_url_path()
    {
        var output = Apply(new JsonObject { ["path"] = "/users/123-45-6789" }, "request", Rule("path", regex: @"\d{3}-\d{2}-\d{4}", replacement: "XXX"));
        Assert.Equal("/users/XXX", output["path"]!.GetValue<string>());
    }
}
