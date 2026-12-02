namespace WebhookGuard.Api.Models;

/// <summary>
/// Stores an AI-generated JSON field mapping proposal for a failed webhook event.
/// </summary>
public class RepairProposal
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid WebhookEventId { get; set; }

    public WebhookEvent? WebhookEvent { get; set; }

    public string SuggestedMappingJson { get; set; } = "{}";

    public double ConfidenceScore { get; set; }

    public string Explanation { get; set; } = string.Empty;

    public bool IsApproved { get; set; }
}
