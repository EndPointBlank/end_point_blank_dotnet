namespace EndPointBlank.Tests;

public class TargetUrlTests
{
    [Theory]
    [InlineData("https://user:pass@api.example.com/v1/students?token=x#frag", "https://api.example.com/v1/students")]
    [InlineData("https://api.example.com:8443/v1", "https://api.example.com:8443/v1")]
    [InlineData("https://api.example.com", "https://api.example.com")]
    [InlineData("http://api.example.com/a?b=c", "http://api.example.com/a")]
    public void Strips_userinfo_query_and_fragment(string input, string expected) =>
        Assert.Equal(expected, TargetUrl.Strip(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    public void Answers_null_for_what_it_cannot_parse(string? input) => Assert.Null(TargetUrl.Strip(input));
}
