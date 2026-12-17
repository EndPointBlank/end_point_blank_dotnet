using System.Text;
using System.Text.Json.Nodes;
using EndPointBlank.Truncation;

namespace EndPointBlank.Tests;

public class TruncationTests
{
    [Fact]
    public void String_truncator_leaves_short_values_alone() => Assert.Equal("abc", StringTruncator.Truncate("abc", 10));

    [Fact]
    public void String_truncator_cuts_to_the_byte_limit_and_appends_the_suffix()
    {
        var result = StringTruncator.Truncate(new string('a', 50), 20);
        Assert.Equal("aaaaaaaaa<truncated>", result);
        Assert.Equal("ab|", StringTruncator.Truncate("abcdef", 3, "|"));
    }

    [Fact]
    public void String_truncator_never_splits_a_multibyte_character()
    {
        var result = StringTruncator.Utf8Prefix("ééééé", 5);
        Assert.Equal("éé", result);
    }

    [Fact]
    public void String_truncator_handles_null() => Assert.Equal(string.Empty, StringTruncator.Truncate(null, 10));

    [Fact]
    public void Json_truncator_keeps_small_documents_whole()
    {
        var json = FastJsonTruncator.Truncate("{\"a\": 1, \"b\": [1, 2]}", 1000);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{\"a\":1,\"b\":[1,2]}"), JsonNode.Parse(json)));
    }

    [Fact]
    public void Json_truncator_prunes_structure()
    {
        var deep = JsonNode.Parse("{\"a\":{\"b\":{\"c\":{\"d\":{\"e\":{\"f\":{\"g\":1}}}}}}}");
        Assert.Equal("[truncated]", JsonNode.Parse(FastJsonTruncator.Truncate(deep))!["a"]!["b"]!["c"]!["d"]!["e"]!["f"]!.GetValue<string>());
        var list = JsonNode.Parse(FastJsonTruncator.Truncate(new JsonArray(Enumerable.Range(0, 100).Select(i => (JsonNode?)i).ToArray())))!.AsArray();
        Assert.Equal(20, list.Count);
        var leaf = JsonNode.Parse(FastJsonTruncator.Truncate(new JsonObject { ["body"] = new string('x', 1000) }))!["body"]!.GetValue<string>();
        Assert.EndsWith("...", leaf);
        Assert.True(leaf.Length < 1000);
        Assert.Contains("café", FastJsonTruncator.Truncate(new JsonObject { ["name"] = "café" }));
    }

    [Fact]
    public void Json_truncator_bounds_an_oversized_document_and_keeps_it_valid_json()
    {
        var big = new JsonObject();
        for (var i = 0; i < 200; i++)
        {
            big["key" + i] = new string('x', 100);
        }

        var json = FastJsonTruncator.Truncate(big, 2000);
        // Python's _ensure_limit cut the text and appended a marker, which is not JSON and is one byte over.
        Assert.True(Encoding.UTF8.GetByteCount(json) <= 2000, $"{Encoding.UTF8.GetByteCount(json)} bytes");
        var parsed = Assert.IsType<JsonObject>(JsonNode.Parse(json));
        Assert.Equal("key0", parsed.First().Key);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(18)]
    [InlineData(50)]
    [InlineData(500)]
    [InlineData(10_000)]
    public void Json_truncator_output_is_always_valid_json_within_the_limit(int limit)
    {
        var big = new JsonObject();
        for (var i = 0; i < 50; i++)
        {
            big["k" + i] = new JsonObject
            {
                ["list"] = new JsonArray(Enumerable.Range(0, 50).Select(n => (JsonNode?)("é" + new string('x', 300) + n)).ToArray()),
                ["deep"] = new JsonObject { ["a"] = new JsonObject { ["b"] = new JsonObject { ["c"] = "d" } } },
            };
        }

        var json = FastJsonTruncator.Truncate(big, limit);
        Assert.True(Encoding.UTF8.GetByteCount(json) <= limit, $"{Encoding.UTF8.GetByteCount(json)} bytes for limit {limit}");
        if (json.Length > 0)
        {
            JsonNode.Parse(json);
        }
    }

    [Fact]
    public void Xml_truncator_keeps_small_documents_and_bounds_large_ones()
    {
        Assert.Contains("<a>1</a>", XmlTruncator.Truncate("<root><a>1</a></root>", 1000));
        var big = "<root>" + string.Concat(Enumerable.Range(0, 500).Select(i => $"<item>{new string('x', 50)}</item>")) + "</root>";
        var truncated = XmlTruncator.Truncate(big, 2000);
        Assert.True(Encoding.UTF8.GetByteCount(truncated) <= 2000, $"{truncated.Length}");
    }

    [Fact]
    public void Body_truncator_only_acts_over_the_limit_and_picks_by_content_type()
    {
        Assert.Equal("short", BodyTruncator.Truncate("short", "text/plain", 100));
        Assert.Null(BodyTruncator.Truncate(null, "text/plain", 100));

        var json = "{\"a\":\"" + new string('x', 500) + "\"}";
        var cut = BodyTruncator.Truncate(json, "application/json", 100)!;
        Assert.True(Encoding.UTF8.GetByteCount(cut) <= 100);
        Assert.StartsWith("x", JsonNode.Parse(cut)!["a"]!.GetValue<string>());

        var text = BodyTruncator.Truncate(new string('y', 500), "text/plain", 100)!;
        Assert.True(Encoding.UTF8.GetByteCount(text) <= 100);
    }
}
