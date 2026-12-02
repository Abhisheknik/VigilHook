namespace WebhookGuard.Api.Models;

public enum WebhookEventStatus
{
    Received,
    Processed,
    Failed_SchemaDrift,
    Repaired_Ready
}

/// <summary>
/// Stores an incoming webhook payload, its processing status, and any repaired payload.
/// </summary>
public class WebhookEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string IdempotencyKey { get; set; } = string.Empty;

    public string SourceName { get; set; } = string.Empty;

    public string RawPayloadJson { get; set; } = string.Empty;

    public string? EncryptedRawPayload { get; set; }

    public string? RepairedPayloadJson { get; set; }

    public WebhookEventStatus Status { get; set; } = WebhookEventStatus.Received;

    public string? ErrorReason { get; set; }

    public string? RepairError { get; set; }

    public int? DownstreamStatusCode { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<RepairProposal> RepairProposals { get; set; } = [];
}
