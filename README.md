# VigilHook

**Zero-PII Self-Healing Webhook Gateway & Dead-Letter Queue (DLQ) Observability Console**

VigilHook decouples high-throughput webhook ingestion from AI-powered schema-drift repair—ensuring customer PII never leaves your trust boundary while broken vendor payloads are automatically diagnosed, verified, and replayed.

---

## Key Capabilities

- **Fast Schema-Validated Ingestion (`POST /api/webhooks/{source}`)**:
  - Checks `X-Idempotency-Key` / `Idempotency-Key` to prevent duplicate processing.
  - Validates incoming JSON against `IntegrationSchema.RequiredFieldsJson` and previously learned `MappingRulesJson`.
  - Valid/auto-healed payloads are forwarded to `TargetUrl` (if configured) and return `200 OK` immediately.
  - Drifted payloads return `202 Accepted` and enqueue `WebhookEvent.Id` into a bounded `Channel<Guid>`.

- **Zero-PII Deterministic Sanitizer (`IPiiSanitizer` / `PiiSanitizer`)**:
  - Traverses JSON via `System.Text.Json.Nodes.JsonNode`, preserving exact keys, nesting, and types while redacting sensitive data before storage or LLM analysis:
    - Email values (`@`) → `"[REDACTED_EMAIL]"`
    - Sensitive keys (`name`, `phone`, `mobile`, `ssn`, `pan`, `aadhaar`, `address`, `token`, `secret`, `password`, `account`) → `"[REDACTED_PII]"`
    - Other non-ID strings → `"STR_<len>_CHARS"` (safe metadata like `event_type`, `status`, `deal_stage`, `job_code`, `currency` remains readable).

- **AES-256 Encrypted Replay Vault (`IDataProtectionProvider`)**:
  - Original unredacted drifted payloads are encrypted via `WebhookGuard.ReplayVault.v1` into `WebhookEvent.EncryptedRawPayload`.
  - On `POST /api/webhooks/{id}/approve-and-replay`, the vault payload is decrypted in memory, transformed with the approved mapping, forwarded to `TargetUrl`, and immediately purged (`EncryptedRawPayload = null`).

- **Async DLQ Worker & Multi-Provider LLM Repair (`DlqWorker`, `ILlmService`)**:
  - `DlqWorker` (`BackgroundService`) consumes `ChannelReader<Guid>` continuously.
  - Supports **Ollama** (`http://localhost:11434`, `qwen2.5:7b`), **Groq** (`qwen/qwen3-32b`), and **OpenRouter** (`openrouter/free`) via `LlmProvider` in `appsettings.json`.
  - **Deterministic Verification Layer**: `JsonDocument` verifies every mapped source key exists in `RawPayloadJson` and every target key exists in `ExpectedFields`—rejecting and retrying once if an LLM hallucinates a key.

- **Angular 19 Observability Console (`webhook-guard-ui`)**:
  - Built with Angular 19 standalone components, `signal()` / `computed()`, and auto-polling via RxJS `interval(1500)`.
  - **DLQ Inspector**: `PII Redacted • AES-256 Vault Protected` badge, AI Diagnosis Card, line-by-line JSON diff (`-` / `+` gutters), `Copy JSON`, `Retry AI Analysis`, and `Approve & Replay` (with rule promotion).
  - **Traffic & Audit Log**: Filterable table (`All`, `Processed`, `Failed_SchemaDrift`) with latency (`ms`), downstream HTTP status pills, and `Auto-Healed` badges.
  - **Integration Sources**: Register dynamic vendors (`POST /api/webhooks/schemas`), inspect promoted rules, and reset learned rules (`POST /api/webhooks/schemas/{source}/reset-rules`).

---

## Local Development

### 1. Backend (`WebhookGuard.Api`)
```powershell
dotnet run --project WebhookGuard.Api --launch-profile https
```
- API listens on `http://localhost:5129` and `https://localhost:7283`.
- OpenAPI spec (Development): `http://localhost:5129/openapi/v1.json`.
- If using OpenRouter or Groq, configure your API key via User Secrets:
  ```powershell
  dotnet user-secrets --project WebhookGuard.Api init
  dotnet user-secrets --project WebhookGuard.Api set "OpenRouter:ApiKey" "<your-key>"
  ```

### 2. Frontend (`webhook-guard-ui`)
```powershell
cd webhook-guard-ui
npm start
```
- Console opens at `http://localhost:4200/`.
