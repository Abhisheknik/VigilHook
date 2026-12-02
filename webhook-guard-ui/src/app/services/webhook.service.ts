import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';

export interface DashboardStats {
  totalWebhooks: number;
  autoHealedPercent: number;
  pendingDlqRepairs: number;
  avgLatencyMs: number;
}

export interface RepairProposalDto {
  id: string;
  suggestedMappingJson: string;
  confidenceScore: number;
  explanation: string;
  isApproved: boolean;
  previewRepairedPayloadJson: string | null;
}

export interface DlqEventDto {
  id: string;
  idempotencyKey: string;
  sourceName: string;
  rawPayloadJson: string;
  errorReason: string | null;
  repairError: string | null;
  createdAt: string;
  repairProposal: RepairProposalDto | null;
}

export interface DashboardResponse {
  stats: DashboardStats;
  dlqEvents: DlqEventDto[];
}

export interface AuditEventDto {
  id: string;
  idempotencyKey: string;
  sourceName: string;
  status: string;
  isAutoHealed: boolean;
  errorReason: string | null;
  repairError: string | null;
  downstreamStatusCode: number | null;
  createdAt: string;
  latencyMs: number | null;
}

export interface IntegrationSchemaDto {
  id: string;
  sourceName: string;
  requiredFieldsJson: string;
  mappingRulesJson: string;
  targetUrl: string | null;
  createdAt: string;
}

export interface IngestWebhookResponse {
  id: string;
  status: string;
  errorReason?: string;
  downstreamStatusCode?: number | null;
}

@Injectable({ providedIn: 'root' })
export class WebhookService {
  private readonly http = inject(HttpClient);
  private readonly apiBase = environment.apiUrl;

  getDashboard(): Observable<DashboardResponse> {
    return this.http.get<DashboardResponse>(`${this.apiBase}/dashboard`);
  }

  getEvents(): Observable<AuditEventDto[]> {
    return this.http.get<AuditEventDto[]>(`${this.apiBase}/events`);
  }

  getSchemas(): Observable<IntegrationSchemaDto[]> {
    return this.http.get<IntegrationSchemaDto[]>(`${this.apiBase}/schemas`);
  }

  createSchema(
    sourceName: string,
    requiredFields: string[],
    targetUrl: string | null
  ): Observable<IntegrationSchemaDto> {
    return this.http.post<IntegrationSchemaDto>(`${this.apiBase}/schemas`, {
      sourceName,
      requiredFields,
      targetUrl
    });
  }

  resetSchemaRules(source: string): Observable<IntegrationSchemaDto> {
    return this.http.post<IntegrationSchemaDto>(`${this.apiBase}/schemas/${source}/reset-rules`, {});
  }

  simulateDriftWebhook(source: 'Workday' | 'HubSpot'): Observable<IngestWebhookResponse> {
    const payload =
      source === 'Workday'
        ? {
            candidate_id: `WD-${Math.floor(1000 + Math.random() * 9000)}`,
            candidate_email: 'alex.rivera@example.com',
            candidate_name: 'Alex Rivera',
            job_code: 'ENG-SR-402',
            event_type: 'candidate.hired'
          }
        : {
            contact_id: `HS-${Math.floor(1000 + Math.random() * 9000)}`,
            primary_email: 'jordan.lee@acme.io',
            phone_number: '+1-555-0192',
            deal_stage: 'closedwon',
            portal_id: 88421
          };

    return this.sendCustomWebhook(source, payload);
  }

  testAutoHeal(): Observable<IngestWebhookResponse> {
    const payload = {
      candidate_id: `WD-${Math.floor(1000 + Math.random() * 9000)}`,
      email: 'verified.candidate@example.com',
      job_code: 'ENG-SR-402',
      event_type: 'candidate.hired'
    };
    return this.sendCustomWebhook('Workday', payload);
  }

  sendCustomWebhook(source: string, payload: unknown): Observable<IngestWebhookResponse> {
    const idempotencyKey = `evt-${source.toLowerCase()}-${Date.now()}-${Math.floor(Math.random() * 1000)}`;
    const headers = new HttpHeaders({ 'X-Idempotency-Key': idempotencyKey });
    return this.http.post<IngestWebhookResponse>(`${this.apiBase}/${source}`, payload, { headers });
  }

  retryRepair(id: string): Observable<unknown> {
    return this.http.post(`${this.apiBase}/${id}/retry-repair`, {});
  }

  approveAndReplay(id: string, promoteRule: boolean): Observable<unknown> {
    return this.http.post(`${this.apiBase}/${id}/approve-and-replay`, { promoteRule });
  }
}
