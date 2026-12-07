using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WebhookGuard.Api.Data;
using WebhookGuard.Api.Models;
using WebhookGuard.Api.Services;

namespace WebhookGuard.Api.Controllers;

public sealed record ApproveReplayRequest(bool PromoteRule = true);

public sealed record CreateIntegrationSchemaRequest(
    string SourceName,
    List<string> RequiredFields,
    string? TargetUrl = null,
    string? SigningSecret = null);

[ApiController]
[Route("api/[controller]")]
public class WebhooksController(
    WebhookGuardDbContext db,
    ISchemaValidator schemaValidator,
    IPiiSanitizer piiSanitizer,
    IDataProtectionProvider dataProtectionProvider,
    IHttpClientFactory httpClientFactory,
    ChannelWriter<Guid> dlqChannelWriter,
    ILogger<WebhooksController> logger) : ControllerBase
{
    private const string VaultPurpose = "WebhookGuard.ReplayVault.v1";
    private static readonly ConcurrentQueue<double> RecentLatenciesMs = new();
    private static readonly ConcurrentDictionary<Guid, double> EventLatenciesMs = new();
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    private readonly IDataProtector _vaultProtector = dataProtectionProvider.CreateProtector(VaultPurpose);

    [HttpPost("{source}")]
    public async Task<IActionResult> IngestAsync(
        [FromRoute] string source,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();

        var idempotencyKey = Request.Headers["X-Idempotency-Key"].FirstOrDefault()
            ?? Request.Headers["Idempotency-Key"].FirstOrDefault()
            ?? Guid.NewGuid().ToString("N");

        var existingEvent = await db.WebhookEvents
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.IdempotencyKey == idempotencyKey, cancellationToken);

        if (existingEvent is not null)
        {
            RecordLatency(null, sw.Elapsed.TotalMilliseconds);
            return Ok(new
            {
                existingEvent.Id,
                Status = existingEvent.Status.ToString(),
                Duplicate = true
            });
        }

        var schema = await db.IntegrationSchemas
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SourceName.ToLower() == source.ToLower(), cancellationToken);

        if (schema is null)
        {
            return NotFound(new { Error = $"No IntegrationSchema configured for source '{source}'." });
        }

        using var reader = new StreamReader(Request.Body);
        var originalRawPayloadJson = await reader.ReadToEndAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(schema.SigningSecret))
        {
            var signatureHeader = Request.Headers["X-Signature-256"].FirstOrDefault();
            if (!VerifyHmacSignature(originalRawPayloadJson, schema.SigningSecret, signatureHeader))
            {
                return Unauthorized(new { Error = "Invalid or missing X-Signature-256 HMAC signature." });
            }
        }

        var sanitizedPayloadJson = piiSanitizer.Sanitize(originalRawPayloadJson);

        var validation = schemaValidator.Validate(originalRawPayloadJson, schema);

        if (validation.IsValid)
        {
            var payloadToForward = validation.NormalizedPayloadJson ?? originalRawPayloadJson;
            var downstreamStatus = await ForwardIfConfiguredAsync(schema.TargetUrl, payloadToForward, cancellationToken);

            var processedEvent = new WebhookEvent
            {
                IdempotencyKey = idempotencyKey,
                SourceName = schema.SourceName,
                RawPayloadJson = sanitizedPayloadJson,
                RepairedPayloadJson = validation.NormalizedPayloadJson is not null
                    ? piiSanitizer.Sanitize(validation.NormalizedPayloadJson)
                    : null,
                Status = WebhookEventStatus.Processed,
                DownstreamStatusCode = downstreamStatus,
                CreatedAt = DateTimeOffset.UtcNow
            };

            db.WebhookEvents.Add(processedEvent);
            await db.SaveChangesAsync(cancellationToken);

            RecordLatency(processedEvent.Id, sw.Elapsed.TotalMilliseconds);
            return Ok(new
            {
                processedEvent.Id,
                Status = processedEvent.Status.ToString(),
                processedEvent.DownstreamStatusCode
            });
        }

        var driftedEvent = new WebhookEvent
        {
            IdempotencyKey = idempotencyKey,
            SourceName = schema.SourceName,
            RawPayloadJson = sanitizedPayloadJson,
            EncryptedRawPayload = _vaultProtector.Protect(originalRawPayloadJson),
            Status = WebhookEventStatus.Failed_SchemaDrift,
            ErrorReason = validation.ErrorReason,
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.WebhookEvents.Add(driftedEvent);
        await db.SaveChangesAsync(cancellationToken);

        await dlqChannelWriter.WriteAsync(driftedEvent.Id, cancellationToken);

        RecordLatency(driftedEvent.Id, sw.Elapsed.TotalMilliseconds);
        return Accepted(new
        {
            driftedEvent.Id,
            Status = driftedEvent.Status.ToString(),
            driftedEvent.ErrorReason
        });
    }

    [HttpGet("events")]
    public async Task<IActionResult> GetEventsAsync(CancellationToken cancellationToken)
    {
        var events = await db.WebhookEvents
            .AsNoTracking()
            .OrderByDescending(e => e.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);

        var result = events.Select(e => new
        {
            e.Id,
            e.IdempotencyKey,
            e.SourceName,
            Status = e.Status.ToString(),
            IsAutoHealed = e.Status == WebhookEventStatus.Processed && e.RepairedPayloadJson != null,
            e.ErrorReason,
            e.RepairError,
            e.DownstreamStatusCode,
            e.CreatedAt,
            LatencyMs = EventLatenciesMs.TryGetValue(e.Id, out var ms) ? Math.Round(ms, 1) : (double?)null
        });

        return Ok(result);
    }

    [HttpGet("schemas")]
    public async Task<IActionResult> GetSchemasAsync(CancellationToken cancellationToken)
    {
        var schemas = await db.IntegrationSchemas
            .AsNoTracking()
            .OrderBy(s => s.SourceName)
            .Select(s => new
            {
                s.Id,
                s.SourceName,
                s.RequiredFieldsJson,
                s.MappingRulesJson,
                s.TargetUrl,
                HasSigningSecret = !string.IsNullOrWhiteSpace(s.SigningSecret),
                s.CreatedAt
            })
            .ToListAsync(cancellationToken);

        return Ok(schemas);
    }

    [HttpPost("schemas")]
    public async Task<IActionResult> CreateSchemaAsync(
        [FromBody] CreateIntegrationSchemaRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.SourceName))
        {
            return BadRequest(new { Error = "SourceName is required." });
        }

        var normalizedSource = request.SourceName.Trim();
        var exists = await db.IntegrationSchemas
            .AnyAsync(s => s.SourceName.ToLower() == normalizedSource.ToLower(), cancellationToken);

        if (exists)
        {
            return Conflict(new { Error = $"IntegrationSchema '{normalizedSource}' already exists." });
        }

        var fields = request.RequiredFields
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (fields.Count == 0)
        {
            return BadRequest(new { Error = "At least one required field must be specified." });
        }

        var schema = new IntegrationSchema
        {
            SourceName = normalizedSource,
            RequiredFieldsJson = JsonSerializer.Serialize(fields),
            MappingRulesJson = "{}",
            TargetUrl = string.IsNullOrWhiteSpace(request.TargetUrl) ? null : request.TargetUrl.Trim(),
            SigningSecret = string.IsNullOrWhiteSpace(request.SigningSecret) ? null : request.SigningSecret.Trim(),
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.IntegrationSchemas.Add(schema);
        await db.SaveChangesAsync(cancellationToken);

        return Created($"/api/webhooks/schemas/{schema.SourceName}", new
        {
            schema.Id,
            schema.SourceName,
            schema.RequiredFieldsJson,
            schema.MappingRulesJson,
            schema.TargetUrl,
            schema.CreatedAt
        });
    }

    [HttpPost("schemas/{source}/reset-rules")]
    public async Task<IActionResult> ResetSchemaRulesAsync(
        [FromRoute] string source,
        CancellationToken cancellationToken)
    {
        var schema = await db.IntegrationSchemas
            .FirstOrDefaultAsync(s => s.SourceName.ToLower() == source.ToLower(), cancellationToken);

        if (schema is null)
        {
            return NotFound(new { Error = $"No IntegrationSchema configured for source '{source}'." });
        }

        schema.MappingRulesJson = "{}";
        await db.SaveChangesAsync(cancellationToken);

        return Ok(new
        {
            schema.Id,
            schema.SourceName,
            schema.RequiredFieldsJson,
            schema.MappingRulesJson,
            schema.TargetUrl
        });
    }

    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboardAsync(CancellationToken cancellationToken)
    {
        var totalWebhooks = await db.WebhookEvents.CountAsync(cancellationToken);
        var pendingDlqRepairs = await db.WebhookEvents
            .CountAsync(e => e.Status == WebhookEventStatus.Failed_SchemaDrift, cancellationToken);

        var autoHealedCount = await db.WebhookEvents
            .CountAsync(
                e => e.Status == WebhookEventStatus.Processed && e.RepairedPayloadJson != null,
                cancellationToken);

        var autoHealedPercent = totalWebhooks == 0
            ? 0.0
            : Math.Round((double)autoHealedCount / totalWebhooks * 100.0, 1);

        var avgLatencyMs = RecentLatenciesMs.IsEmpty
            ? 0.0
            : Math.Round(RecentLatenciesMs.Average(), 1);

        var driftedEvents = await db.WebhookEvents
            .AsNoTracking()
            .Include(e => e.RepairProposals)
            .Where(e => e.Status == WebhookEventStatus.Failed_SchemaDrift)
            .OrderByDescending(e => e.CreatedAt)
            .ToListAsync(cancellationToken);

        var dlqEvents = driftedEvents.Select(e =>
        {
            var proposal = e.RepairProposals.FirstOrDefault();
            var previewRepaired = proposal is not null
                ? ApplyMappings(e.RawPayloadJson, proposal.SuggestedMappingJson)
                : null;

            return new
            {
                e.Id,
                e.IdempotencyKey,
                e.SourceName,
                e.RawPayloadJson,
                e.ErrorReason,
                e.RepairError,
                e.CreatedAt,
                RepairProposal = proposal is null
                    ? null
                    : new
                    {
                        proposal.Id,
                        proposal.SuggestedMappingJson,
                        proposal.ConfidenceScore,
                        proposal.Explanation,
                        proposal.IsApproved,
                        PreviewRepairedPayloadJson = previewRepaired
                    }
            };
        });

        return Ok(new
        {
            Stats = new
            {
                TotalWebhooks = totalWebhooks,
                AutoHealedPercent = autoHealedPercent,
                PendingDlqRepairs = pendingDlqRepairs,
                AvgLatencyMs = avgLatencyMs
            },
            DlqEvents = dlqEvents
        });
    }

    [HttpPost("{id:guid}/retry-repair")]
    public async Task<IActionResult> RetryRepairAsync(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var webhookEvent = await db.WebhookEvents
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

        if (webhookEvent is null)
        {
            return NotFound(new { Error = $"WebhookEvent '{id}' not found." });
        }

        webhookEvent.RepairError = null;
        await db.SaveChangesAsync(cancellationToken);

        await dlqChannelWriter.WriteAsync(webhookEvent.Id, cancellationToken);

        return Accepted(new
        {
            webhookEvent.Id,
            Status = webhookEvent.Status.ToString()
        });
    }

    [HttpPost("{id:guid}/approve-and-replay")]
    public async Task<IActionResult> ApproveAndReplayAsync(
        [FromRoute] Guid id,
        [FromBody] ApproveReplayRequest? request,
        CancellationToken cancellationToken)
    {
        var promoteRule = request?.PromoteRule ?? true;

        var webhookEvent = await db.WebhookEvents
            .Include(e => e.RepairProposals)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

        if (webhookEvent is null)
        {
            return NotFound(new { Error = $"WebhookEvent '{id}' not found." });
        }

        var proposal = webhookEvent.RepairProposals.FirstOrDefault();
        if (proposal is null)
        {
            return BadRequest(new { Error = "No RepairProposal is available yet for this WebhookEvent." });
        }

        var decryptedPayload = !string.IsNullOrEmpty(webhookEvent.EncryptedRawPayload)
            ? _vaultProtector.Unprotect(webhookEvent.EncryptedRawPayload)
            : webhookEvent.RawPayloadJson;

        var repairedRealPayload = ApplyMappings(decryptedPayload, proposal.SuggestedMappingJson);
        if (repairedRealPayload is null)
        {
            return BadRequest(new { Error = "Unable to apply suggested field mappings to payload." });
        }

        var schema = await db.IntegrationSchemas
            .FirstOrDefaultAsync(s => s.SourceName == webhookEvent.SourceName, cancellationToken);

        var downstreamStatus = await ForwardIfConfiguredAsync(schema?.TargetUrl, repairedRealPayload, cancellationToken);

        webhookEvent.RepairedPayloadJson = piiSanitizer.Sanitize(repairedRealPayload);
        webhookEvent.EncryptedRawPayload = null; // Zero-retention purge after replay.
        webhookEvent.DownstreamStatusCode = downstreamStatus;
        webhookEvent.Status = WebhookEventStatus.Processed;
        proposal.IsApproved = true;

        if (promoteRule && schema is not null)
        {
            var existingRules = JsonSerializer.Deserialize<Dictionary<string, string>>(schema.MappingRulesJson)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var newMappings = JsonSerializer.Deserialize<Dictionary<string, string>>(proposal.SuggestedMappingJson)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (sourceKey, targetKey) in newMappings)
            {
                existingRules[sourceKey] = targetKey;
            }

            schema.MappingRulesJson = JsonSerializer.Serialize(existingRules);
        }

        await db.SaveChangesAsync(cancellationToken);

        return Ok(new
        {
            webhookEvent.Id,
            Status = webhookEvent.Status.ToString(),
            webhookEvent.RepairedPayloadJson,
            webhookEvent.DownstreamStatusCode,
            PromotedToSchema = promoteRule
        });
    }

    private async Task<int?> ForwardIfConfiguredAsync(
        string? targetUrl,
        string jsonPayload,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(targetUrl))
        {
            return null;
        }

        try
        {
            var client = httpClientFactory.CreateClient("DownstreamForwarder");
            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(targetUrl, content, cancellationToken);
            return (int)response.StatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            logger.LogWarning(ex, "Downstream forwarding to {TargetUrl} failed.", targetUrl);
            return 502;
        }
    }

    private static bool VerifyHmacSignature(string payload, string secret, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader))
        {
            return false;
        }

        const string prefix = "sha256=";
        var hexSignature = signatureHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? signatureHeader[prefix.Length..]
            : signatureHeader;

        if (!TryHexToBytes(hexSignature, out var providedBytes))
        {
            return false;
        }

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var computedBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return CryptographicOperations.FixedTimeEquals(computedBytes, providedBytes);
    }

    private static bool TryHexToBytes(string hex, out byte[] bytes)
    {
        try
        {
            bytes = Convert.FromHexString(hex);
            return true;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }

    private static string? ApplyMappings(string rawPayloadJson, string suggestedMappingJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawPayloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var mappings = JsonSerializer.Deserialize<Dictionary<string, string>>(suggestedMappingJson)
                ?? new Dictionary<string, string>();

            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (mappings.TryGetValue(prop.Name, out var targetKey))
                {
                    result[targetKey] = prop.Value.Clone();
                }
                else
                {
                    result[prop.Name] = prop.Value.Clone();
                }
            }

            return JsonSerializer.Serialize(result, IndentedJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void RecordLatency(Guid? eventId, double ms)
    {
        if (eventId.HasValue)
        {
            EventLatenciesMs[eventId.Value] = ms;
        }

        RecentLatenciesMs.Enqueue(ms);
        while (RecentLatenciesMs.Count > 100)
        {
            RecentLatenciesMs.TryDequeue(out _);
        }
    }
}
