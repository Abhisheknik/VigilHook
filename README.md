<div align="center">
  <h1>VigilHook</h1>
  <h3>Webhooks break silently. VigilHook heals them before your customers notice—without ever leaking PII.</h3>
  <p>
    <strong>Zero-PII Self-Healing Webhook Gateway • Deterministic Schema-Drift Healing • Ephemeral AES-256 Replay Vault</strong>
  </p>
  <p>
    <a href="https://vigilhook.vercel.app"><strong>Launch Live Console ↗</strong></a>  • 
    <a href="https://vigilhook-api.onrender.com/api/webhooks/dashboard"><strong>Live Telemetry API</strong></a>  • 
    <a href="#the-thesis"><strong>The Thesis</strong></a>  • 
    <a href="#architecture"><strong>Architecture</strong></a>  • 
    <a href="#why-vigilhook"><strong>Why VigilHook</strong></a>  • 
    <a href="#real-world-use-cases"><strong>Use Cases</strong></a>  • 
    <a href="#quickstart"><strong>Quickstart</strong></a>
  </p>
  <p>
    <img src="https://img.shields.io/badge/.NET_9-Web_API-09090B?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 9" />
    <img src="https://img.shields.io/badge/Angular_19-Signals_UI-09090B?style=flat-square&logo=angular&logoColor=white" alt="Angular 19" />
    <img src="https://img.shields.io/badge/PostgreSQL-Neon_Serverless-09090B?style=flat-square&logo=postgresql&logoColor=white" alt="PostgreSQL" />
    <img src="https://img.shields.io/badge/Security-Zero--PII_%7C_AES--256-10B981?style=flat-square" alt="Zero-PII & AES-256" />
  </p>
</div>

---

## Live Production Deployment

* **Observability Console (Vercel):** https://vigilhook.vercel.app
* **Edge Gateway Telemetry API (Render):** https://vigilhook-api.onrender.com/api/webhooks/dashboard
* **Ingestion Endpoint Pattern:** `POST https://vigilhook-api.onrender.com/api/webhooks/{source}`

> **Public Sandbox & Cold-Start Note:** The hosted preview runs on free-tier cloud infrastructure (Vercel + Render + Neon PostgreSQL) as a shared public demo workspace. Render's free tier spins down after 15 minutes of inactivity, so the first request after idle takes ~50 seconds to wake up; all subsequent requests execute in milliseconds.

---

## The Thesis

Modern SaaS backends depend on dozens of third-party webhook producers—Workday, Stripe, Razorpay, HubSpot, Shopify. Transport-level retries are a solved problem. **Silent payload contract drift is not.**

When an upstream vendor updates an API version and renames `"email"` to `"candidate_email"`:
1. **Your backend drops revenue or candidate events** with `400 Bad Request` or `NullReferenceException`.
2. **Existing gateways (Hookdeck, Svix, Convoy) only retry the exact same broken payload**—forcing engineering teams to write, deploy, and maintain brittle per-vendor transformation scripts by hand.
3. **Storing failed payloads or sending them to an LLM leaks customer PII** (emails, phone numbers, names, payment metadata) into gateway logs and external model providers.

### Core Engineering Principles
* **Never drop an event at the edge:** Acknowledge unseen schema drift immediately (`202 Accepted`) and quarantine asynchronously so upstream vendors never time out or flood retries.
* **Zero-PII by construction, not policy:** Redact sensitive values *in memory at ingress* before database persistence or LLM inference—AI models only ever inspect structural JSON keys and `[REDACTED_*]` type markers.
* **AI proposes; deterministic C# disposes:** Never trust raw LLM output blindly in production. Every AI-suggested mapping is verified against actual payload keys in C#, reviewed once in a human-in-the-loop diff console, and compiled into a **zero-token deterministic rule (`< 1 ms`)**.
* **Ephemeral secret retention:** Raw payloads live solely inside an **AES-256 encrypted vault** (`IDataProtectionProvider`) for lossless replay and are **hard-purged (`null`)** the millisecond replay succeeds.

---

## See It in Action

```diff
// Incoming Drifted Payload from Workday (v2 update)
{
  "candidate_id": "WD-9042",
- "email": "priya.sharma@enterprise.io",          // Expected by your backend contract
+ "candidate_email": "priya.sharma@enterprise.io", // Silently renamed by upstream vendor
  "job_code": "STAFF-NET-01"
}
```

1. **VigilHook intercepts & redacts:** Persists `"candidate_email": "[REDACTED_EMAIL]"` in audit logs while locking the original payload in the AES-256 vault.
2. **AI diagnoses & C# verifies:** Proposes `candidate_email → email` (`99%` confidence) and verifies both keys exist in the payload and target schema.
3. **One-click Approve & Replay:** Decrypts the vault payload in memory, patches the JSON key, forwards `200 OK` to your backend `TargetUrl`, purges `EncryptedRawPayload = null`, and promotes the rule.
4. **Autonomous production healing:** Every subsequent drifted event heals deterministically in **`< 1 ms` with 0 LLM tokens**.

---

## Architecture

```mermaid
flowchart TD
    subgraph S1["1 · Edge Ingress & Zero-PII Boundary"]
        V["External Producer<br/>POST /api/webhooks/{source}"] --> ID["Idempotency Guard<br/>(X-Idempotency-Key)"]
        ID --> PII["PiiSanitizer<br/>[REDACTED_EMAIL] · [REDACTED_PII]"]
        ID --> VAULT["AES-256 Replay Vault<br/>(IDataProtectionProvider)"]
    end

    subgraph S2["2 · Deterministic Fast Path vs. Quarantine"]
        PII --> VAL{"Contract & Rule Engine<br/>(RequiredFields + MappingRules)"}
        VAL -->|"Valid or Promoted Rule<br/>(< 1 ms · 0 LLM Tokens)"| FAST["Downstream Forwarder<br/>200 OK → TargetUrl"]
        VAL -->|"Unseen Schema Drift"| DLQ["Quarantine Event<br/>202 Accepted → Channel<Guid>"]
    end

    subgraph S3["3 · Zero-PII AI Diagnosis"]
        DLQ --> WORKER["Bounded Channel Worker<br/>(DlqWorker)"]
        WORKER -->|"Redacted Shape Only"| LLM["Pluggable LLM Engine<br/>(OpenRouter / Groq / Ollama)"]
        LLM --> VERIFY["Deterministic C# Verifier<br/>Rejects Hallucinated Keys"]
        VERIFY --> PROP["RepairProposal"]
    end

    subgraph S4["4 · Human-in-the-Loop & Rule Promotion"]
        PROP --> UI["Obsidian Studio Console<br/>(Angular 19 Signals Split Diff)"]
        UI --> REPLAY["Decrypt Vault → Patch JSON<br/>Deliver to TargetUrl"]
        REPLAY --> PURGE["Purge Vault (null)<br/>Promote Rule to IntegrationSchema"]
    end
```

### End-to-End Request Lifecycle
1. **Edge Ingress & Zero-PII Boundary:** Every `POST /api/webhooks/{source}` checks `X-Idempotency-Key` to block duplicate vendor retries. `PiiSanitizer` strips emails, phones, names, and tokens into `[REDACTED_EMAIL]` / `[REDACTED_PII]` before disk writes, while `IDataProtectionProvider` encrypts the raw payload with AES-256 for replay.
2. **Deterministic Fast Path vs. Quarantine:** Payloads matching `IntegrationSchema.RequiredFields` (or previously promoted `MappingRules`) forward straight to your backend `TargetUrl` (`200 OK`, **0 LLM tokens**). Unseen schema drift returns `202 Accepted` immediately and pushes `WebhookEvent.Id` into a bounded `System.Threading.Channels.Channel<Guid>`.
3. **Zero-PII AI Diagnosis:** The background `DlqWorker` sends *only* the PII-redacted JSON structure to OpenRouter, Groq, or local Ollama, then runs a deterministic `JsonDocument` check to reject hallucinated field names before saving a `RepairProposal`.
4. **One-Click Approval & Auto-Heal:** Engineers review the line-by-line Split Diff in the Angular 19 console and click **Approve & Replay ↗**. VigilHook decrypts the vault in memory, applies the key patch, forwards the intact event to `TargetUrl`, hard-purges the encrypted vault (`null`), and promotes the rule for instant `< 1 ms` auto-healing on all future traffic.

---

## Why VigilHook?

| Capability | Hookdeck / Svix / Convoy | **VigilHook** |
| :--- | :--- | :--- |
| **Schema Drift Recovery** | Manual payload inspection, custom JS glue scripts, and manual DLQ retries | **Autonomous Diagnosis + Deterministic C# Rule Promotion** |
| **PII & Compliance Posture** | Full customer payloads persisted in plaintext across gateway logs | **Zero-PII Architecture:** Masked in memory before DB write or LLM call |
| **Replay Vault Security** | Unencrypted payload retention throughout the replay window | **AES-256 Encrypted Vault** (`IDataProtectionProvider`) purged (`null`) on replay |
| **AI Runtime Economics** | N/A (no autonomous schema healing) | **One-Time Learning:** `0` LLM tokens & `< 1 ms` after first approval |
| **Deployment Footprint** | Managed SaaS lock-in or heavy multi-broker clusters | Single **.NET 9 + Angular 19** stack (SQLite local / Neon Postgres cloud) |

---

## Real-World Use Cases

* **HR Tech & ATS Integrations (Workday / Greenhouse / Lever):** Enterprise HR systems frequently emit client-specific field variations (`candidate_email` vs. `primary_email` vs. `email`). VigilHook sits in front of candidate-ingestion APIs so client schema updates never drop applicants while candidate PII remains redacted in audit logs.
* **Fintech & Payment Pipelines (Razorpay / Stripe):** During API version upgrades or traffic spikes, payment webhooks cannot be dropped and compliance teams prohibit storing unmasked customer data in third-party logs. VigilHook absorbs bursts (`202 Accepted`), redacts PII, and replays patched payloads safely.
* **Zero-Code Proxy Onboarding:** Teams register an integration contract in 30 seconds (`Source Name`, `Required Fields`, `TargetUrl`), swap their vendor's webhook URL to `.../api/webhooks/{source}`, and gain instant drift protection with zero changes to existing backend code.

---

## Tech Stack & Architectural Decisions

* **Backend (`.NET 9 Web API`, C# 13):** High-throughput minimal/controller pipeline with bounded `System.Threading.Channels` background workers decoupling HTTP acknowledgment from LLM latency.
* **Dual-Provider Storage (`EF Core 9`):** Runs zero-config **SQLite** (`webhookguard.db`) locally and switches automatically to serverless **Neon PostgreSQL** (`Npgsql`) in cloud production via URI parsing.
* **Security & Cryptography (`Microsoft.AspNetCore.DataProtection`):** AES-256 encryption at rest for raw replay payloads with immediate post-replay memory/column purging.
* **Frontend (`Angular 19`, Standalone + Signals, RxJS):** **Obsidian Studio** high-contrast operator console featuring side-by-side diffs, keyboard shortcuts (`J`/`K`, `⌘K`), dynamic source onboarding, and live audit telemetry.
* **Pluggable AI Layer (`ILlmService`):** Supports cloud inference (**OpenRouter**, **Groq**) or air-gapped local inference (**Ollama** `qwen2.5:7b` / `qwen3-32b`).

---

## Repository Structure

```text
WebhookGuardAI/
├── WebhookGuard.Api/              # .NET 9 Web API, EF Core DbContext, PiiSanitizer, DlqWorker, Dockerfile
├── webhook-guard-ui/              # Angular 19 Obsidian Studio SPA, Signals state, Split Diff inspector
├── WebhookGuard.sln               # .NET solution file
└── README.md                      # Complete product & engineering documentation
```

---

## Quickstart & Local Installation

### Prerequisites
* [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
* [Node.js 20+](https://nodejs.org/) & npm

### 1. Start the Edge Gateway (`http://localhost:5129`)
By default, `WebhookGuard.Api` runs against local **SQLite** (`webhookguard.db`) with zero external database setup required.

```powershell
# From the repository root
dotnet run --project WebhookGuard.Api
```

#### Optional Configuration
* **PostgreSQL / Neon Cloud DB:** Set `DATABASE_URL` in `.env.local` (or `ConnectionStrings:DefaultConnection` in `appsettings.Development.json`), and `Program.cs` will automatically switch to `UseNpgsql(...)`.
* **LLM Provider (`OpenRouter` / `Groq` / `Ollama`):**
  ```powershell
  dotnet user-secrets --project WebhookGuard.Api init
  dotnet user-secrets --project WebhookGuard.Api set "OpenRouter:ApiKey" "<your-openrouter-api-key>"
  ```
  *(Or set `"LlmProvider": "Ollama"` in `WebhookGuard.Api/appsettings.Development.json` to run completely offline with local Ollama at `http://localhost:11434`.)*

### 2. Start the Observability Console (`http://localhost:4200`)
```powershell
cd webhook-guard-ui
npm install
npm start
```
Open `http://localhost:4200` in your browser.

---

## 3-Minute End-to-End Verification Guide

At startup, VigilHook automatically seeds two integration contracts:
* **`Workday`** → Required fields: `["candidate_id", "email", "job_code"]`
* **`HubSpot`** → Required fields: `["contact_id", "email", "deal_stage"]`

*(You can also register custom sources like **Razorpay** or **Stripe** directly in the UI via **Integration Sources → + New Integration Source** using `https://httpbin.org/post` as a live echo `TargetUrl`.)*

### Step 1: Send a Valid Payload (`200 OK` Fast Path)
```powershell
Invoke-RestMethod -Method Post -Uri "http://localhost:5129/api/webhooks/Workday" `
  -Headers @{ "X-Idempotency-Key" = "wd-valid-001" } `
  -ContentType "application/json" `
  -Body '{"candidate_id":"WD-1001","email":"jane.doe@example.com","job_code":"ENG-101","event_type":"candidate.hired"}'
```
*Result:* Returns `200 OK` (`status: "Processed"`) with **0 LLM tokens** used.

### Step 2: Trigger Silent Schema Drift (`202 Accepted` → Quarantine)
Simulate Workday renaming `"email"` to `"candidate_email"` (or click **+ Simulate Drift** in the console):
```powershell
Invoke-RestMethod -Method Post -Uri "http://localhost:5129/api/webhooks/Workday" `
  -Headers @{ "X-Idempotency-Key" = "wd-drift-001" } `
  -ContentType "application/json" `
  -Body '{"candidate_id":"WD-1002","candidate_email":"alex.rivera@example.com","candidate_name":"Alex Rivera","job_code":"ENG-SR-402","event_type":"candidate.hired"}'
```
*Result:* Returns `202 Accepted` (`status: "Failed_SchemaDrift"`).

### Step 3: Inspect Redacted Diff, Approve & Verify Auto-Healing
1. Open **DLQ Inspector** (`http://localhost:4200`) and verify `"candidate_email"` is masked as `"[REDACTED_EMAIL]"` and `"candidate_name"` as `"[REDACTED_PII]"`.
2. Review the AI's `candidate_email → email` mapping chip and side-by-side Split Diff.
3. Keep **Promote mapping rule to IntegrationSchema** checked and click **Approve & Replay ↗**.
4. Re-send a drifted payload containing `"candidate_email"` (with a new `X-Idempotency-Key`)—VigilHook immediately returns `200 OK` and logs it as **Auto-Healed** with **0 LLM tokens**.

---

## Author

**Abhishek Nikam** — Full-Stack .NET & Angular Engineer  
[GitHub](https://github.com/Abhisheknik)  •  [LinkedIn](https://linkedin.com/in/abhisheknikamdev)
