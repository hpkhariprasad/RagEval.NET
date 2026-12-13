using RagEval.Judges;
using Xunit;

namespace RagEval.Tests.Judges;

public class JudgeJsonTests
{
    private sealed record Verdict(bool Supported, string? Reason);

    [Theory]
    [InlineData("""{"supported":true,"reason":"ok"}""")]
    [InlineData("```json\n{\"supported\":true,\"reason\":\"ok\"}\n```")]
    [InlineData("```\n{\"supported\":true,\"reason\":\"ok\"}\n```")]
    [InlineData("Here is my verdict:\n```json\n{\"supported\":true,\"reason\":\"ok\"}\n```\nHope that helps.")]
    [InlineData("Sure! {\"supported\":true,\"reason\":\"ok\"} Let me know if you need more.")]
    [InlineData("{\"supported\":true,\"reason\":\"braces } and \\\" quotes in a string\"}")]
    [InlineData("{\"Supported\":true,\"reason\":\"ok\",}")]
    public void TryDeserialize_RecoversJsonFromCommonResponseShapes(string response)
    {
        bool ok = JudgeJson.TryDeserialize(response, out Verdict? verdict, out string? error);

        Assert.True(ok, error);
        Assert.True(verdict!.Supported);
    }

    [Fact]
    public void TryDeserialize_NumberAsString_IsAccepted()
    {
        bool ok = JudgeJson.TryDeserialize("""{"similarity":"0.75"}""", out SimilarityResponse? value, out _);

        Assert.True(ok);
        Assert.Equal(0.75, value!.Similarity);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("{\"supported\": tru")]
    public void TryDeserialize_Garbage_ReturnsFalseWithError(string response)
    {
        bool ok = JudgeJson.TryDeserialize(response, out Verdict? verdict, out string? error);

        Assert.False(ok);
        Assert.Null(verdict);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void ExtractJson_Array_IsExtracted()
    {
        Assert.Equal("[1,2]", JudgeJson.ExtractJson("The values are [1,2]."));
    }

    private sealed record SimilarityResponse(double Similarity);
}
