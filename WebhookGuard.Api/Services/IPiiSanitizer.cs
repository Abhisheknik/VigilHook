namespace WebhookGuard.Api.Services;

/// <summary>
/// Deterministically redacts PII and sensitive string values from incoming JSON payloads
/// while preserving exact JSON keys, nesting, and structural types.
/// </summary>
public interface IPiiSanitizer
{
    string Sanitize(string rawJson);
}
