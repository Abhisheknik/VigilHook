# VigilHook

**Zero-PII Self-Healing Webhook Gateway & Dead-Letter Queue (DLQ) Observability Console**

VigilHook decouples high-throughput webhook ingestion from AI-powered schema-drift repair. When an upstream vendor silently renames a JSON field, VigilHook quarantines the event, strips all customer PII before any LLM call, verifies the AI's proposed key mapping deterministically in C#, and lets engineers approve, replay, and promote the rule so future payloads auto-heal at **0 LLM cost**.

### Live Demo
- **Observability Console (Vercel):** https://vigilhook.vercel.app
- **Live API Telemetry (Render):** https://vigilhook-api.onrender.com/api/webhooks/dashboard

> **Note on Cold Starts:** The backend runs on Render's free tier and spins down after 15 minutes of inactivity. The first request after idle may take ~50 seconds to wake up; subsequent requests respond in milliseconds.

---

## Architecture

```mermaid
flowchart TD
    subgraph S1["1. Ingress & Zero-PII Boundary"]
        V["Vendor Webhook<br/>POST /api/webhooks/{source}"] --> ID["Idempotency Check<br/>(X-Idempotency-Key)"]
        ID --> PII["PiiSanitizer<br/>[REDACTED_EMAIL] / [REDACTED_PII]"]
        ID --> VAULT["AES-256 Data Protection<br/>Encrypt Raw Payload"]
    end

    subgraph S2["2. Fast Path vs. Quarantine"]
        PII --> VAL{"SchemaValidator<br/>(RequiredFields + MappingRules)"}
        VAL -->|"Valid / Auto-Healed"| FAST["Forward to TargetUrl<br/>200 OK · 0 LLM Tokens"]
        VAL -->|"Schema Drift"| DLQ["Save Failed_SchemaDrift<br/>202 Accepted → Channel&lt;Guid&gt;"]
    end

    subgraph S3["3. Zero-PII AI Repair"]
        DLQ --> WORKER["DlqWorker<br/>(BackgroundService)"]
        WORKER -->|"Redacted JSON Only"| LLM["ILlmService<br/>(OpenRouter / Groq / Ollama)"]
        LLM --> VERIFY["Deterministic JsonDocument Check<br/>Reject &amp; Retry on Hallucination"]
        VERIFY --> PROP["Save RepairProposal"]
    end

    subgraph S4["4. One-Click Approval & Auto-Heal"]
        PROP --> UI["Angular 19 Split Diff<br/>(Approve &amp; Replay)"]
        UI --> REPLAY["Decrypt Vault → Patch Keys<br/>Forward to TargetUrl"]
        REPLAY --> PURGE["Purge Vault (null)<br/>Promote Rule to IntegrationSchema"]
    end
```

### How It Works
1. **Ingress & Zero-PII Boundary:** Every incoming `POST /api/webhooks/{source}` passes an idempotency check. `PiiSanitizer` redacts emails, phones, names, and secrets (`[REDACTED_EMAIL]`, `[REDACTED_PII]`) for logs and AI analysis, while `IDataProtectionProvider` encrypts the original payload with AES-256 for safe replay.
2. **Fast Path vs. Quarantine:** Valid payloads (and payloads matching previously learned rules) forward immediately to `TargetUrl` with `200 OK` and **0 LLM tokens**. Unseen schema drift returns `202 Accepted` in milliseconds and enqueues `WebhookEvent.Id` into a bounded `System.Threading.Channels.Channel<Guid>`.
3. **Zero-PII AI Repair:** `DlqWorker` sends only the redacted JSON shape to OpenRouter, Groq, or local Ollama, then runs a deterministic `JsonDocument` check to verify every mapped key exists in the raw payload and expected schema.
4. **One-Click Approval & Auto-Heal:** Engineers inspect the line-by-line Split Diff in the Angular 19 console and click **Approve & Replay**—VigilHook decrypts the vault payload in memory, applies the mapping, forwards to `TargetUrl`, purges `EncryptedRawPayload = null`, and promotes the rule so future events auto-heal in `< 1 ms`.

---

## Why VigilHook?

| Capability | VigilHook | Hookdeck / Svix / Convoy |
| :--- | :--- | :--- |
| **Schema Drift Handling** | AI-diagnosed key mapping + deterministic C# verification + one-click replay | Manual payload inspection, code deploy, and manual DLQ retry |
| **PII Privacy** | Zero-PII guarantee: deterministic `JsonNode` redaction before storage or LLM calls | Full raw payloads stored in gateway logs & dashboards |
| **Replay Vault Security** | AES-256 (`IDataProtectionProvider`) encrypted payload purged (`null`) on replay | Plaintext payload retention for replay window |
| **Ongoing AI Cost / Latency** | **0 LLM tokens** & `< 1 ms` after first rule promotion to `IntegrationSchema` | N/A (no autonomous schema healing) |
| **Deployment Footprint** | Single .NET 9 Web API + Angular 19 SPA (SQLite locally, Neon PostgreSQL + Render/Vercel in cloud) | Multi-service broker / managed SaaS |

---

## Local Installation & Setup

### Prerequisites
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- [Node.js 20+](https://nodejs.org/) & npm

### 1. Backend (`WebhookGuard.Api` on `http://localhost:5129`)
By default, `WebhookGuard.Api` uses local **SQLite** (`webhookguard.db`) with zero external database setup required.

```powershell
# From the repository root
dotnet run --project WebhookGuard.Api
```

**Optional Configuration:**
- **Neon / PostgreSQL:** Set `DATABASE_URL` in `.env.local` (or `ConnectionStrings:DefaultConnection`), and `Program.cs` will automatically switch to `UseNpgsql(...)`.
- **LLM Provider (`OpenRouter` / `Groq` / `Ollama`):**
  ```powershell
  dotnet user-secrets --project WebhookGuard.Api init
  dotnet user-secrets --project WebhookGuard.Api set "OpenRouter:ApiKey" "<your-openrouter-api-key>"
  ```
  *(Or set `"LlmProvider": "Ollama"` in `WebhookGuard.Api/appsettings.Development.json` to use local Ollama at `http://localhost:11434`.)*

### 2. Frontend (`webhook-guard-ui` on `http://localhost:4200`)
```powershell
cd webhook-guard-ui
npm install
npm start
```
Open `http://localhost:4200` in your browser.

---

## 3-Minute End-to-End Test Walkthrough

The API seeds `Workday` (`["candidate_id", "email", "job_code"]`) and `HubSpot` (`["contact_id", "email", "deal_stage"]`) schemas automatically at startup.

### Step 1: Send a Valid Payload (`200 OK`)
```powershell
Invoke-RestMethod -Method Post -Uri "http://localhost:5129/api/webhooks/Workday" `
  -Headers @{ "X-Idempotency-Key" = "wd-valid-001" } `
  -ContentType "application/json" `
  -Body '{"candidate_id":"WD-1001","email":"jane.doe@example.com","job_code":"ENG-101","event_type":"candidate.hired"}'
```
Expected: `200 OK` with `status: "Processed"`.

### Step 2: Trigger Schema Drift (`202 Accepted` → DLQ)
Simulate Workday renaming `email` to `candidate_email` (or click **+ Simulate Drift** in the UI):
```powershell
Invoke-RestMethod -Method Post -Uri "http://localhost:5129/api/webhooks/Workday" `
  -Headers @{ "X-Idempotency-Key" = "wd-drift-001" } `
  -ContentType "application/json" `
  -Body '{"candidate_id":"WD-1002","candidate_email":"alex.rivera@example.com","candidate_name":"Alex Rivera","job_code":"ENG-SR-402","event_type":"candidate.hired"}'
```
Expected: `202 Accepted` with `status: "Failed_SchemaDrift"`.

### Step 3: Inspect, Approve & Auto-Heal
1. In the **DLQ Inspector** tab (`http://localhost:4200`), notice `candidate_email` is redacted to `"[REDACTED_EMAIL]"` and `candidate_name` to `"[REDACTED_PII]"`.
2. Review the AI's `candidate_email → email` mapping chip and side-by-side Split Diff.
3. Keep **Promote mapping rule to IntegrationSchema** checked and click **Approve & Replay ↗**.
4. Re-send a drifted payload with `candidate_email` (or click **+ Simulate Drift** again)—it now returns `200 OK` immediately and shows as **Auto-Healed** in the **Traffic & Audit Log** with **0 LLM tokens** used.
