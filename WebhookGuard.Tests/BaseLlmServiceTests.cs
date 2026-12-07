using WebhookGuard.Api.Services;
using Xunit;

namespace WebhookGuard.Tests;

public class BaseLlmServiceTests
{
    private const string RawJson = """{"candidate_id":"WD-1","candidate_email":"[REDACTED_EMAIL]","job_code":"ENG-1"}""";
    private static readonly string[] ExpectedFields = ["candidate_id", "email", "job_code"];

    [Fact]
    public void VerifyMappings_AcceptsValidKeysPresentInPayloadAndExpectedFields()
    {
        var mappings = new Dictionary<string, string> { ["candidate_email"] = "email" };
        var error = BaseLlmService.VerifyMappings(RawJson, ExpectedFields, mappings);
        Assert.Null(error);
    }

    [Fact]
    public void VerifyMappings_RejectsHallucinatedSourceKey()
    {
        var mappings = new Dictionary<string, string> { ["ghost_email"] = "email" };
        var error = BaseLlmService.VerifyMappings(RawJson, ExpectedFields, mappings);
        Assert.NotNull(error);
        Assert.Contains("Hallucinated source key", error);
    }

    [Fact]
    public void VerifyMappings_RejectsHallucinatedTargetKey()
    {
        var mappings = new Dictionary<string, string> { ["candidate_email"] = "non_existent_target" };
        var error = BaseLlmService.VerifyMappings(RawJson, ExpectedFields, mappings);
        Assert.NotNull(error);
        Assert.Contains("Hallucinated target key", error);
    }

    [Fact]
    public void StripMarkdownCodeFences_RemovesJsonFenceMarkers()
    {
        const string fenced = "```json\n{\"fieldMappings\":{\"candidate_email\":\"email\"}}\n```";
        var cleaned = BaseLlmService.StripMarkdownCodeFences(fenced);
        Assert.Equal("{\"fieldMappings\":{\"candidate_email\":\"email\"}}", cleaned);
    }
}
