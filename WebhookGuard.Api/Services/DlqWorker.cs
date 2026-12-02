using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using WebhookGuard.Api.Data;
using WebhookGuard.Api.Models;

namespace WebhookGuard.Api.Services;

/// <summary>
/// Continuously reads failed webhook event IDs from the bounded DLQ channel,
/// invokes <see cref="ILlmService"/> to propose field mappings, and persists
/// a <see cref="RepairProposal"/> for human review.
/// </summary>
public sealed class DlqWorker(
    ChannelReader<Guid> channelReader,
    IServiceScopeFactory scopeFactory,
    ILogger<DlqWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("DLQ worker started.");

        await foreach (var webhookEventId in channelReader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ProcessEventAsync(webhookEventId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error processing DLQ repair for WebhookEvent {WebhookEventId}.", webhookEventId);
            }
        }
    }

    private async Task ProcessEventAsync(Guid webhookEventId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WebhookGuardDbContext>();
        var llmService = scope.ServiceProvider.GetRequiredService<ILlmService>();

        var webhookEvent = await db.WebhookEvents
            .FirstOrDefaultAsync(w => w.Id == webhookEventId, cancellationToken);

        if (webhookEvent is null)
        {
            logger.LogWarning("WebhookEvent {WebhookEventId} not found in database.", webhookEventId);
            return;
        }

        var schema = await db.IntegrationSchemas
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SourceName == webhookEvent.SourceName, cancellationToken);

        var expectedFields = schema is not null
            ? JsonSerializer.Deserialize<List<string>>(schema.RequiredFieldsJson) ?? []
            : [];

        var repairResult = await llmService.ProposeFieldMappingAsync(
            webhookEvent.RawPayloadJson,
            expectedFields,
            cancellationToken);

        if (!repairResult.IsVerified)
        {
            webhookEvent.RepairError = repairResult.Explanation;
            await db.SaveChangesAsync(cancellationToken);

            logger.LogWarning(
                "Rejected AI repair proposal for WebhookEvent {WebhookEventId}: {Reason}",
                webhookEvent.Id,
                repairResult.Explanation);
            return;
        }

        webhookEvent.RepairError = null;
        var proposal = new RepairProposal
        {
            WebhookEventId = webhookEvent.Id,
            SuggestedMappingJson = repairResult.SuggestedMappingJson,
            ConfidenceScore = repairResult.ConfidenceScore,
            Explanation = repairResult.Explanation,
            IsApproved = false
        };

        db.RepairProposals.Add(proposal);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Saved RepairProposal {ProposalId} for WebhookEvent {WebhookEventId} (Confidence: {Confidence:P0}).",
            proposal.Id,
            webhookEvent.Id,
            proposal.ConfidenceScore);
    }
}
