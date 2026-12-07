using System.Text.Json;
using WebhookGuard.Api.Services;
using Xunit;

namespace WebhookGuard.Tests;

public class PiiSanitizerTests
{
    private readonly PiiSanitizer _sut = new();

    [Fact]
    public void Sanitize_RedactsEmailsAndPiiKeys_WhilePreservingSafeMetadataAndIds()
    {
        const string raw = """
        {
          "candidate_id": "WD-1042",
          "candidate_email": "alice@example.com",
          "candidate_name": "Alice Smith",
          "phone_number": "+1-555-0199",
          "secret_token": "tok_live_12345",
          "job_code": "ENG-SR-402",
          "event_type": "candidate.hired",
          "notes": "Referred by Bob",
          "portal_id": 88421
        }
        """;

        var sanitized = _sut.Sanitize(raw);
        using var doc = JsonDocument.Parse(sanitized);
        var root = doc.RootElement;

        Assert.Equal("WD-1042", root.GetProperty("candidate_id").GetString());
        Assert.Equal("[REDACTED_EMAIL]", root.GetProperty("candidate_email").GetString());
        Assert.Equal("[REDACTED_PII]", root.GetProperty("candidate_name").GetString());
        Assert.Equal("[REDACTED_PII]", root.GetProperty("phone_number").GetString());
        Assert.Equal("[REDACTED_PII]", root.GetProperty("secret_token").GetString());
        Assert.Equal("ENG-SR-402", root.GetProperty("job_code").GetString());
        Assert.Equal("candidate.hired", root.GetProperty("event_type").GetString());
        Assert.Equal("STR_15_CHARS", root.GetProperty("notes").GetString());
        Assert.Equal(88421, root.GetProperty("portal_id").GetInt32());
    }

    [Fact]
    public void Sanitize_HandlesInvalidJsonWithoutLeakingRawInput()
    {
        var sanitized = _sut.Sanitize("not valid json alice@example.com");
        Assert.DoesNotContain("alice@example.com", sanitized);
        Assert.Equal("""{"_invalid_json":true}""", sanitized);
    }
}
