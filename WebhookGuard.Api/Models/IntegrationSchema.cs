namespace WebhookGuard.Api.Models;

/// <summary>
/// Defines the expected payload schema and field mapping rules for a webhook source.
/// </summary>
public class IntegrationSchema
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Identifier of the upstream webhook provider (e.g., "Workday").
    /// </summary>
    public string SourceName { get; set; } = string.Empty;

    /// <summary>
    /// JSON array of required field names (e.g., ["candidate_id", "email", "job_code"]).
    /// </summary>
    public string RequiredFieldsJson { get; set; } = "[]";

    /// <summary>
    /// JSON object describing source-to-target field mapping rules.
    /// </summary>
    public string MappingRulesJson { get; set; } = "{}";

    /// <summary>
    /// Optional downstream endpoint URL to forward validated or replayed payloads.
    /// </summary>
    public string? TargetUrl { get; set; }

    /// <summary>
    /// Optional HMAC-SHA256 secret used to verify incoming <c>X-Signature-256</c> headers.
    /// </summary>
    public string? SigningSecret { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
