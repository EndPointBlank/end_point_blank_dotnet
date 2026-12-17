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
    public void Json_truncator_cuts_an_oversized_document_with_the_python_marker()
    {
        var big = new JsonObject();
        for (var i = 0; i < 200; i++)
        {
            big["key" + i] = new string('x', 100);
        }

        var json = FastJsonTruncator.Truncate(big, 2000);
        // Same cut as Python's _ensure_limit: limit - 20 bytes, then the marker (not valid JSON).
        Assert.EndsWith("...,\"truncated\":true}", json);
        Assert.Equal(2000 - 20 + 21, Encoding.UTF8.GetByteCount(json));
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
        Assert.EndsWith("\"truncated\":true}", cut);

        var text = BodyTruncator.Truncate(new string('y', 500), "text/plain", 100)!;
        Assert.True(Encoding.UTF8.GetByteCount(text) <= 100);
    }
}
