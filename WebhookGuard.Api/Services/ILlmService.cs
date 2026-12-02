namespace WebhookGuard.Api.Services;

public sealed record LlmRepairResult(
    string SuggestedMappingJson,
    double ConfidenceScore,
    string Explanation,
    bool IsVerified);

/// <summary>
/// Proposes JSON field mappings for drifted webhook payloads using an LLM endpoint.
/// </summary>
public interface ILlmService
{
    Task<LlmRepairResult> ProposeFieldMappingAsync(
        string rawJson,
        IReadOnlyList<string> expectedFields,
        CancellationToken cancellationToken = default);
}
