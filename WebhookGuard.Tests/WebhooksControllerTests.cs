using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using WebhookGuard.Api.Controllers;
using WebhookGuard.Api.Data;
using WebhookGuard.Api.Models;
using WebhookGuard.Api.Services;
using Xunit;

namespace WebhookGuard.Tests;

public sealed class WebhooksControllerTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly WebhookGuardDbContext _db;
    private readonly Channel<Guid> _channel;
    private readonly IDataProtectionProvider _dataProtection;
    private readonly WebhooksController _controller;

    public WebhooksControllerTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<WebhookGuardDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new WebhookGuardDbContext(options);
        _db.Database.EnsureCreated();

        _channel = Channel.CreateBounded<Guid>(10);
        _dataProtection = new EphemeralDataProtectionProvider();

        _controller = new WebhooksController(
            _db,
            new SchemaValidator(),
            new PiiSanitizer(),
            _dataProtection,
            new StubHttpClientFactory(),
            _channel.Writer,
            NullLogger<WebhooksController>.Instance);
    }

    [Fact]
    public async Task IngestAndReplay_RedactsPii_EncryptsVault_PurgesOnReplay_AndAutoHealsNextEvent()
    {
        _db.IntegrationSchemas.Add(new IntegrationSchema
        {
            SourceName = "Workday",
            RequiredFieldsJson = """["candidate_id","email","job_code"]""",
            MappingRulesJson = "{}"
        });
        await _db.SaveChangesAsync();

        // 1. Ingest drifted payload with PII
        const string driftedPayload = """{"candidate_id":"WD-42","candidate_email":"secret.person@corp.com","candidate_name":"Secret Person","job_code":"ENG-9"}""";
        SetHttpRequest(driftedPayload, "idem-1");

        var ingestResult = await _controller.IngestAsync("Workday", CancellationToken.None);
        var accepted = Assert.IsType<AcceptedResult>(ingestResult);

        var storedEvent = await _db.WebhookEvents.SingleAsync();
        Assert.Equal(WebhookEventStatus.Failed_SchemaDrift, storedEvent.Status);
        Assert.DoesNotContain("secret.person@corp.com", storedEvent.RawPayloadJson);
        Assert.DoesNotContain("Secret Person", storedEvent.RawPayloadJson);
        Assert.Contains("[REDACTED_EMAIL]", storedEvent.RawPayloadJson);
        Assert.NotNull(storedEvent.EncryptedRawPayload);
        Assert.True(_channel.Reader.TryRead(out var queuedId));
        Assert.Equal(storedEvent.Id, queuedId);

        // 2. Simulate DlqWorker saving a verified RepairProposal
        _db.RepairProposals.Add(new RepairProposal
        {
            WebhookEventId = storedEvent.Id,
            SuggestedMappingJson = """{"candidate_email":"email"}""",
            ConfidenceScore = 0.98,
            Explanation = "Mapped candidate_email to email.",
            IsApproved = false
        });
        await _db.SaveChangesAsync();

        // 3. Approve & Replay -> decrypts vault, purges EncryptedRawPayload, promotes rule
        var replayResult = await _controller.ApproveAndReplayAsync(
            storedEvent.Id,
            new ApproveReplayRequest(PromoteRule: true),
            CancellationToken.None);

        Assert.IsType<OkObjectResult>(replayResult);

        var updatedEvent = await _db.WebhookEvents.SingleAsync();
        Assert.Equal(WebhookEventStatus.Processed, updatedEvent.Status);
        Assert.Null(updatedEvent.EncryptedRawPayload); // Zero-retention vault purge
        Assert.NotNull(updatedEvent.RepairedPayloadJson);
        Assert.DoesNotContain("secret.person@corp.com", updatedEvent.RepairedPayloadJson);

        // 4. Subsequent drifted payload from Workday auto-heals immediately (200 OK, 0 channel writes)
        SetHttpRequest(driftedPayload, "idem-2");
        var autoHealResult = await _controller.IngestAsync("Workday", CancellationToken.None);
        Assert.IsType<OkObjectResult>(autoHealResult);
        Assert.False(_channel.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Ingest_WithSigningSecret_RejectsInvalidSignatureAndAcceptsValidHmac()
    {
        const string secret = "whsec_test_secret_123";
        _db.IntegrationSchemas.Add(new IntegrationSchema
        {
            SourceName = "Stripe",
            RequiredFieldsJson = """["event_id","email"]""",
            MappingRulesJson = "{}",
            SigningSecret = secret
        });
        await _db.SaveChangesAsync();

        const string payload = """{"event_id":"evt_1","email":"buyer@example.com"}""";

        // Invalid signature -> 401 Unauthorized
        SetHttpRequest(payload, "stripe-1", "sha256=deadbeef");
        var unauthorized = await _controller.IngestAsync("Stripe", CancellationToken.None);
        Assert.IsType<UnauthorizedObjectResult>(unauthorized);

        // Valid HMAC-SHA256 signature -> 200 OK
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var validSig = "sha256=" + Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));
        SetHttpRequest(payload, "stripe-2", validSig);

        var ok = await _controller.IngestAsync("Stripe", CancellationToken.None);
        Assert.IsType<OkObjectResult>(ok);
    }

    private void SetHttpRequest(string body, string idempotencyKey, string? signature = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Request.Headers["X-Idempotency-Key"] = idempotencyKey;
        if (signature is not null)
        {
            context.Request.Headers["X-Signature-256"] = signature;
        }
        _controller.ControllerContext = new ControllerContext { HttpContext = context };
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
