using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WebhookGuard.Api.Data;
using WebhookGuard.Api.Models;
using WebhookGuard.Api.Services;

LoadDotEnvFiles(Directory.GetCurrentDirectory());

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = "VigilHook API";
        return Task.CompletedTask;
    });
});
builder.Services.AddDataProtection();

var configuredOrigins = builder.Configuration.GetSection("AllowedOrigins").Get<string[]>() ?? [];
var allowedOrigins = configuredOrigins
    .Where(o => !string.IsNullOrWhiteSpace(o))
    .Select(o => o.Trim().TrimEnd('/'))
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToArray();

if (allowedOrigins.Length == 0)
{
    allowedOrigins = ["http://localhost:4200"];
}

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

var rawConnectionString = Environment.GetEnvironmentVariable("DATABASE_URL")
    ?? builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Data Source=webhookguard.db";
var usePostgres = rawConnectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
    || rawConnectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
    || rawConnectionString.Contains("Host=", StringComparison.OrdinalIgnoreCase);

var resolvedConnectionString = rawConnectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
    || rawConnectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
    ? BuildNpgsqlConnectionString(rawConnectionString)
    : rawConnectionString;

builder.Services.AddDbContext<WebhookGuardDbContext>(options =>
{
    if (usePostgres)
    {
        options.UseNpgsql(resolvedConnectionString);
    }
    else
    {
        options.UseSqlite(resolvedConnectionString);
    }
});

// Bounded in-memory channel for decoupling fast webhook ingestion from async LLM repair.
var dlqChannel = Channel.CreateBounded<Guid>(new BoundedChannelOptions(1000)
{
    FullMode = BoundedChannelFullMode.Wait,
    SingleReader = true,
    SingleWriter = false
});

builder.Services.AddSingleton(dlqChannel);
builder.Services.AddSingleton(dlqChannel.Writer);
builder.Services.AddSingleton(dlqChannel.Reader);

builder.Services.Configure<OllamaOptions>(builder.Configuration.GetSection(OllamaOptions.SectionName));
builder.Services.Configure<GroqOptions>(builder.Configuration.GetSection(GroqOptions.SectionName));
builder.Services.Configure<OpenRouterOptions>(builder.Configuration.GetSection(OpenRouterOptions.SectionName));

var llmProvider = builder.Configuration["LlmProvider"] ?? "Ollama";
if (string.Equals(llmProvider, "Groq", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHttpClient<ILlmService, GroqService>(client =>
    {
        client.Timeout = TimeSpan.FromSeconds(30);
    });
}
else if (string.Equals(llmProvider, "OpenRouter", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHttpClient<ILlmService, OpenRouterService>(client =>
    {
        client.Timeout = TimeSpan.FromSeconds(120);
    });
}
else
{
    builder.Services.AddHttpClient<ILlmService, OllamaService>(client =>
    {
        client.Timeout = TimeSpan.FromSeconds(90);
    });
}

builder.Services.AddHttpClient("DownstreamForwarder", client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
});

builder.Services.AddSingleton<IPiiSanitizer, PiiSanitizer>();
builder.Services.AddSingleton<ISchemaValidator, SchemaValidator>();
builder.Services.AddHostedService<DlqWorker>();

var app = builder.Build();

// Ensure database and default schemas exist for local SQLite or cloud PostgreSQL.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<WebhookGuardDbContext>();
    db.Database.EnsureCreated();

    if (usePostgres)
    {
        // Idempotently add newer columns to existing Neon PostgreSQL tables without losing data.
        db.Database.ExecuteSqlRaw("""
            ALTER TABLE "IntegrationSchemas" ADD COLUMN IF NOT EXISTS "TargetUrl" text;
            ALTER TABLE "IntegrationSchemas" ADD COLUMN IF NOT EXISTS "SigningSecret" text;
            ALTER TABLE "WebhookEvents" ADD COLUMN IF NOT EXISTS "EncryptedRawPayload" text;
            ALTER TABLE "WebhookEvents" ADD COLUMN IF NOT EXISTS "RepairError" text;
            ALTER TABLE "WebhookEvents" ADD COLUMN IF NOT EXISTS "DownstreamStatusCode" integer;
            """);
    }
    else
    {
        // If an older local SQLite schema exists without new columns, recreate it cleanly.
        try
        {
            _ = db.WebhookEvents.Select(e => new { e.DownstreamStatusCode, e.EncryptedRawPayload, e.RepairError }).FirstOrDefault();
            _ = db.IntegrationSchemas.Select(s => new { s.TargetUrl, s.SigningSecret, s.CreatedAt }).FirstOrDefault();
        }
        catch
        {
            db.Database.EnsureDeleted();
            db.Database.EnsureCreated();
        }
    }

    if (!db.IntegrationSchemas.Any(s => s.SourceName == "Workday"))
    {
        db.IntegrationSchemas.Add(new IntegrationSchema
        {
            SourceName = "Workday",
            RequiredFieldsJson = """["candidate_id","email","job_code"]""",
            MappingRulesJson = "{}"
        });
    }

    if (!db.IntegrationSchemas.Any(s => s.SourceName == "HubSpot"))
    {
        db.IntegrationSchemas.Add(new IntegrationSchema
        {
            SourceName = "HubSpot",
            RequiredFieldsJson = """["contact_id","email","deal_stage"]""",
            MappingRulesJson = "{}"
        });
    }

    db.SaveChanges();
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors();

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthorization();

app.MapControllers();

app.Run();

static string BuildNpgsqlConnectionString(string uriString)
{
    var uri = new Uri(uriString);
    var userInfo = uri.UserInfo.Split(':', 2);
    var csb = new NpgsqlConnectionStringBuilder
    {
        Host = uri.Host,
        Port = uri.Port > 0 ? uri.Port : 5432,
        Database = uri.AbsolutePath.TrimStart('/'),
        Username = Uri.UnescapeDataString(userInfo[0]),
        Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty,
        SslMode = SslMode.Require
    };

    Console.WriteLine($"[DB] Configured Npgsql -> Host={csb.Host}, Port={csb.Port}, Database={csb.Database}");
    return csb.ConnectionString;
}

static void LoadDotEnvFiles(string startDir)
{
    var dir = new DirectoryInfo(startDir);
    var candidates = new[] { dir, dir.Parent };
    foreach (var candidate in candidates)
    {
        if (candidate is null) continue;
        foreach (var fileName in new[] { ".env", ".env.local" })
        {
            var path = Path.Combine(candidate.FullName, fileName);
            if (!File.Exists(path)) continue;

            foreach (var rawLine in File.ReadAllLines(path))
            {
                var line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;

                var idx = line.IndexOf('=');
                if (idx <= 0) continue;

                var key = line[..idx].Trim();
                var value = line[(idx + 1)..].Trim().Trim('"', '\'');
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
                {
                    Environment.SetEnvironmentVariable(key, value);
                }
            }
        }
    }
}
