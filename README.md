<div align="center">
  <h1>VigilHook</h1>
  <p><strong>Zero-PII, Self-Healing Webhook Gateway & Dead-Letter Queue (DLQ) Observability Console</strong></p>
  <p>
    <a href="https://vigilhook.vercel.app"><strong>Live Console</strong></a> •
    <a href="https://vigilhook-api.onrender.com/api/webhooks/dashboard"><strong>Live API Telemetry</strong></a> •
    <a href="#architecture"><strong>Architecture</strong></a> •
    <a href="#why-vigilhook"><strong>Why VigilHook</strong></a>
  </p>
  <p>
    <img src="https://img.shields.io/badge/.NET-9.0-512BD4?style=flat-square&logo=dotnet" alt=".NET 9" />
    <img src="https://img.shields.io/badge/Angular-19-DD0031?style=flat-square&logo=angular" alt="Angular 19" />
    <img src="https://img.shields.io/badge/PostgreSQL-Neon-336791?style=flat-square&logo=postgresql" alt="PostgreSQL" />
    <img src="https://img.shields.io/badge/Security-Zero--PII%20%7C%20AES--256-10B981?style=flat-square" alt="Zero-PII & AES-256" />
  </p>
</div>

---

## Overview

**VigilHook** sits as an intelligent reverse-proxy gateway between third-party webhook providers (Workday, HubSpot, Razorpay, Stripe) and your internal backend services.

Instead of letting silent upstream payload changes (`"email"` renamed to `"candidate_email"`) drop events or flood your backend with `400/422` errors, VigilHook quarantines schema drift asynchronously (`202 Accepted`), redacts PII before storage or LLM inference, proposes deterministic JSON key mappings, and promotes human-approved fixes into **zero-token, sub-millisecond auto-healing rules**.

> **Live Demo Note:** The hosted preview runs on free-tier infrastructure (Render + Neon + Vercel). The first API request after 15 minutes of inactivity may take ~50 seconds for container cold start.

---

## Why VigilHook

Commercial webhook gateways focus on transport retries, leaving schema changes and PII compliance to manual developer glue code.

| Capability | Hookdeck / Svix / Convoy | **VigilHook** |
| :--- | :--- | :--- |
| **Schema Drift Handling** | Manual JavaScript transformation scripts written and maintained per vendor by hand. | **Autonomous AI-Assisted Repair:** Detects missing/renamed keys, proposes validated JSON mapping patches, and promotes approved rules to C# auto-healing. |
| **PII & Data Privacy** | Full raw payloads and customer emails stored in plaintext gateway logs for 3–30 days. | **Zero-PII by Design:** `PiiSanitizer` masks emails, phones, and IDs (`[REDACTED_EMAIL]`) *before* DB persistence or LLM calls. |
| **Replay Vault Security** | Replays directly from unencrypted historical payload logs. | **Ephemeral AES-256 Vault:** Raw payloads are encrypted via ASP.NET Core Data Protection (`EncryptedRawPayload`) and **auto-purged immediately** after replay. |
| **Ongoing AI Latency & Cost** | N/A (or per-event LLM proxy overhead). | **One-Time Learning:** AI runs *once* on unseen drift; after one approval, future traffic heals deterministically in C# (`<1ms`, **0 LLM tokens**). |
| **Deployment Footprint** | SaaS lock-in or heavy multi-service self-hosted clusters. | Single-container **.NET 9 + Angular 19** stack supporting **Neon PostgreSQL**, **SQLite**, and pluggable LLMs (**Ollama**, **OpenRouter**, **Groq**). |

---

## Architecture

```mermaid
flowchart LR
    Vendor["External Vendor<br/>(Workday / HubSpot / Razorpay)"] -->|"POST /api/webhooks/{source}"| Ingress["VigilHook Ingress Edge<br/>(.NET 9 Web API)"]

    subgraph Security["Zero-PII & Security Boundary"]
        Ingress --> Idem["Idempotency Guard"]
        Idem --> Sanitizer["PiiSanitizer<br/>([REDACTED_EMAIL])"]
        Idem --> Vault["AES-256 Replay Vault<br/>(EncryptedRawPayload)"]
    end

    Sanitizer --> Validator{"Contract & Rule Engine<br/>(IntegrationSchema)"}

    Validator -->|"Valid or Known Rule<br/>(200 OK • 0 LLM tokens)"| Forwarder["Downstream HTTP Forwarder"]
    Forwarder --> Target["Your Backend API<br/>(TargetUrl)"]

    Validator -->|"Unseen Schema Drift<br/>(202 Accepted)"| Channel["System.Threading.Channels<br/>Async DLQ Worker"]
    Channel -->|"Redacted Shape Only"| LLM["Multi-Provider LLM<br/>(OpenRouter / Groq / Ollama)"]
    LLM --> DB[("Neon PostgreSQL / SQLite")]
    Vault --> DB

    DB <--> UI["Obsidian Studio Console<br/>(Angular 19 Signals)"]
    UI -->|"Approve & Replay ↗"| Replay["Decrypt → Patch → Forward<br/>→ Purge Vault & Promote Rule"]
    Replay --> Target
