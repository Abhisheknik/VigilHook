import { Component, DestroyRef, HostListener, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe, DecimalPipe } from '@angular/common';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription, interval } from 'rxjs';
import {
  AuditEventDto,
  DashboardStats,
  DlqEventDto,
  IntegrationSchemaDto,
  WebhookService
} from './services/webhook.service';
import { PayloadModalComponent } from './components/payload-modal.component';
import { SchemaModalComponent } from './components/schema-modal.component';

export type ActiveTab = 'inspector' | 'audit' | 'schemas';
export type AuditFilter = 'All' | 'Processed' | 'Failed_SchemaDrift';

export interface DiffRow {
  lineNumber: number;
  rawLine: string;
  repairedLine: string;
  rawChanged: boolean;
  repairedChanged: boolean;
}

export interface ToastMessage {
  id: number;
  title: string;
  detail: string;
  kind: 'success' | 'info' | 'error';
}

export interface ParsedSchemaView {
  id: string;
  sourceName: string;
  requiredFields: string[];
  mappingRules: Array<{ from: string; to: string }>;
  targetUrl: string | null;
}

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [DatePipe, DecimalPipe, PayloadModalComponent, SchemaModalComponent],
  templateUrl: './app.component.html',
  styleUrl: './app.component.scss'
})
export class AppComponent implements OnInit {
  private readonly api = inject(WebhookService);
  private readonly destroyRef = inject(DestroyRef);
  private pollingSub: Subscription | null = null;
  private toastSeq = 0;

  readonly activeTab = signal<ActiveTab>('inspector');
  readonly inspectorViewMode = signal<'diff' | 'rule'>('diff');
  readonly apiOnline = signal<boolean>(true);
  private driftToggle = false;

  readonly stats = signal<DashboardStats>({
    totalWebhooks: 0,
    autoHealedPercent: 0,
    pendingDlqRepairs: 0,
    avgLatencyMs: 0
  });
  readonly dlqEvents = signal<DlqEventDto[]>([]);
  readonly auditEvents = signal<AuditEventDto[]>([]);
  readonly schemas = signal<IntegrationSchemaDto[]>([]);

  readonly selectedEventId = signal<string | null>(null);
  readonly promoteRule = signal<boolean>(true);
  readonly isLoading = signal<boolean>(false);
  readonly isReplaying = signal<boolean>(false);
  readonly isRetrying = signal<boolean>(false);
  readonly auditFilter = signal<AuditFilter>('All');

  readonly customModalOpen = signal<boolean>(false);
  readonly sourceModalOpen = signal<boolean>(false);
  readonly sourceFormError = signal<string | null>(null);
  readonly isCreatingSource = signal<boolean>(false);

  readonly toasts = signal<ToastMessage[]>([]);

  readonly selectedEvent = computed<DlqEventDto | null>(() => {
    const events = this.dlqEvents();
    const id = this.selectedEventId();
    return events.find((e) => e.id === id) ?? events[0] ?? null;
  });

  readonly formattedRawJson = computed<string>(() => {
    const ev = this.selectedEvent();
    return ev ? this.prettyJson(ev.rawPayloadJson) : '';
  });

  readonly formattedRepairedJson = computed<string>(() => {
    const ev = this.selectedEvent();
    if (!ev) return '';
    if (ev.repairError) {
      return `// AI Repair Failed:\n// ${ev.repairError}`;
    }
    if (!ev.repairProposal?.previewRepairedPayloadJson) {
      return '// Waiting for AI RepairProposal from DlqWorker...';
    }
    return this.prettyJson(ev.repairProposal.previewRepairedPayloadJson);
  });

  readonly mappingChips = computed<Array<{ from: string; to: string }>>(() => {
    const json = this.selectedEvent()?.repairProposal?.suggestedMappingJson;
    if (!json) return [];
    try {
      const parsed = JSON.parse(json) as Record<string, string>;
      return Object.entries(parsed).map(([from, to]) => ({ from, to }));
    } catch {
      return [];
    }
  });

  readonly confidencePercent = computed<number>(() => {
    const score = this.selectedEvent()?.repairProposal?.confidenceScore ?? 0;
    return Math.round(score * 100);
  });

  readonly diffRows = computed<DiffRow[]>(() => {
    const rawLines = this.formattedRawJson().split('\n');
    const repLines = this.formattedRepairedJson().split('\n');
    const hasProposal = !!this.selectedEvent()?.repairProposal?.previewRepairedPayloadJson;
    const maxLen = Math.max(rawLines.length, repLines.length);
    const rows: DiffRow[] = [];

    for (let i = 0; i < maxLen; i++) {
      const rawLine = rawLines[i] ?? '';
      const repairedLine = repLines[i] ?? '';
      const differs = hasProposal && rawLine.trim() !== repairedLine.trim();
      rows.push({
        lineNumber: i + 1,
        rawLine,
        repairedLine,
        rawChanged: differs && rawLine.length > 0,
        repairedChanged: differs && repairedLine.length > 0
      });
    }
    return rows;
  });

  readonly formattedMappingRuleJson = computed<string>(() => {
    const json = this.selectedEvent()?.repairProposal?.suggestedMappingJson;
    if (!json) return '// No mapping rule generated yet.';
    return this.prettyJson(json);
  });

  readonly activeRulesCount = computed<number>(() =>
    this.parsedSchemas().reduce((sum, s) => sum + s.mappingRules.length, 0)
  );

  readonly filteredAuditEvents = computed<AuditEventDto[]>(() => {
    const filter = this.auditFilter();
    const list = this.auditEvents();
    return filter === 'All' ? list : list.filter((e) => e.status === filter);
  });

  readonly parsedSchemas = computed<ParsedSchemaView[]>(() =>
    this.schemas().map((s) => {
      let requiredFields: string[] = [];
      let mappingRules: Array<{ from: string; to: string }> = [];
      try {
        requiredFields = JSON.parse(s.requiredFieldsJson) as string[];
      } catch {
        requiredFields = [];
      }
      try {
        const obj = JSON.parse(s.mappingRulesJson) as Record<string, string>;
        mappingRules = Object.entries(obj).map(([from, to]) => ({ from, to }));
      } catch {
        mappingRules = [];
      }
      return {
        id: s.id,
        sourceName: s.sourceName,
        requiredFields,
        mappingRules,
        targetUrl: s.targetUrl
      };
    })
  );

  ngOnInit(): void {
    this.refreshAll();
  }

  @HostListener('window:keydown', ['$event'])
  onKeyDown(event: KeyboardEvent): void {
    if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === 'k') {
      event.preventDefault();
      this.customModalOpen.set(true);
      return;
    }

    const target = event.target as HTMLElement | null;
    if (
      target &&
      (target.tagName === 'INPUT' ||
        target.tagName === 'TEXTAREA' ||
        target.tagName === 'SELECT' ||
        target.isContentEditable)
    ) {
      return;
    }

    if (this.customModalOpen() || this.sourceModalOpen() || this.activeTab() !== 'inspector') {
      return;
    }

    const events = this.dlqEvents();
    if (events.length === 0) return;

    const key = event.key.toLowerCase();
    if (key !== 'j' && key !== 'k') return;

    event.preventDefault();
    const currentId = this.selectedEvent()?.id;
    const currentIdx = events.findIndex((e) => e.id === currentId);
    const nextIdx =
      key === 'j'
        ? Math.min(events.length - 1, currentIdx + 1)
        : Math.max(0, currentIdx - 1);

    this.selectedEventId.set(events[nextIdx].id);
  }

  setTab(tab: ActiveTab): void {
    this.activeTab.set(tab);
    if (tab === 'audit') this.loadAuditEvents();
    if (tab === 'schemas') this.loadSchemas();
  }

  refreshAll(selectNewestId?: string): void {
    this.isLoading.set(true);
    this.api.getDashboard().subscribe({
      next: (res) => {
        this.apiOnline.set(true);
        this.stats.set(res.stats);
        this.dlqEvents.set(res.dlqEvents);

        if (selectNewestId) {
          this.selectedEventId.set(selectNewestId);
        } else if (!this.selectedEventId() && res.dlqEvents.length > 0) {
          this.selectedEventId.set(res.dlqEvents[0].id);
        }

        this.isLoading.set(false);
        this.syncPollingState(res.dlqEvents);
      },
      error: () => {
        this.apiOnline.set(false);
        this.isLoading.set(false);
        this.stopPolling();
      }
    });

    this.loadAuditEvents();
    this.loadSchemas();
  }

  loadAuditEvents(): void {
    this.api.getEvents().subscribe({
      next: (events) => this.auditEvents.set(events),
      error: () => {}
    });
  }

  loadSchemas(): void {
    this.api.getSchemas().subscribe({
      next: (schemas) => this.schemas.set(schemas),
      error: () => {}
    });
  }

  selectEvent(id: string): void {
    this.selectedEventId.set(id);
  }

  simulateNextDrift(): void {
    this.driftToggle = !this.driftToggle;
    const source: 'Workday' | 'HubSpot' = this.driftToggle ? 'Workday' : 'HubSpot';
    this.simulateDrift(source);
  }

  simulateDrift(source: 'Workday' | 'HubSpot'): void {
    this.api.simulateDriftWebhook(source).subscribe({
      next: (res) => this.handleIngestResponse(source, res),
      error: () => this.pushToast('Request Failed', `Could not send ${source} webhook.`, 'error')
    });
  }

  testAutoHeal(): void {
    this.api.testAutoHeal().subscribe({
      next: (res) => this.handleIngestResponse('Workday', res),
      error: () => this.pushToast('Request Failed', 'Could not send auto-heal test webhook.', 'error')
    });
  }

  shortEventId(id: string): string {
    return `evt_${id.replace(/-/g, '').slice(0, 8)}`;
  }

  submitCustomWebhook(event: { source: string; payload: unknown }): void {
    this.api.sendCustomWebhook(event.source, event.payload).subscribe({
      next: (res) => {
        this.customModalOpen.set(false);
        this.handleIngestResponse(event.source, res);
      },
      error: () => this.pushToast('Ingestion Failed', `POST /api/webhooks/${event.source} failed.`, 'error')
    });
  }

  submitNewSource(event: { sourceName: string; requiredFields: string[]; targetUrl: string | null }): void {
    this.isCreatingSource.set(true);
    this.sourceFormError.set(null);
    this.api.createSchema(event.sourceName, event.requiredFields, event.targetUrl).subscribe({
      next: () => {
        this.isCreatingSource.set(false);
        this.sourceModalOpen.set(false);
        this.pushToast('Source Registered', `${event.sourceName} integration schema created.`, 'success');
        this.loadSchemas();
      },
      error: (err) => {
        this.isCreatingSource.set(false);
        this.sourceFormError.set(err?.error?.error ?? 'Could not create integration source.');
      }
    });
  }

  retryRepair(id: string): void {
    this.isRetrying.set(true);
    this.api.retryRepair(id).subscribe({
      next: () => {
        this.isRetrying.set(false);
        this.pushToast('202 Accepted → Re-queued', 'Re-running LLM repair analysis in DLQ.', 'info');
        this.refreshAll(id);
        this.startPolling();
      },
      error: () => {
        this.isRetrying.set(false);
        this.pushToast('Retry Failed', 'Could not re-queue event for repair.', 'error');
      }
    });
  }

  approveAndReplay(): void {
    const ev = this.selectedEvent();
    if (!ev || !ev.repairProposal) return;

    this.isReplaying.set(true);
    this.api.approveAndReplay(ev.id, this.promoteRule()).subscribe({
      next: () => {
        this.isReplaying.set(false);
        this.pushToast(
          'Replay Succeeded',
          `${ev.sourceName} decrypted from vault, replayed & purged${this.promoteRule() ? ' (rule promoted)' : ''}.`,
          'success'
        );
        this.selectedEventId.set(null);
        this.refreshAll();
      },
      error: () => {
        this.isReplaying.set(false);
        this.pushToast('Replay Failed', 'Approve & Replay encountered an error.', 'error');
      }
    });
  }

  resetRules(sourceName: string): void {
    this.api.resetSchemaRules(sourceName).subscribe({
      next: () => {
        this.pushToast('Rules Reset', `Cleared learned mapping rules for ${sourceName}.`, 'info');
        this.loadSchemas();
      },
      error: () => this.pushToast('Reset Failed', `Could not reset rules for ${sourceName}.`, 'error')
    });
  }

  copyJson(text: string, label: string): void {
    navigator.clipboard?.writeText(text).then(
      () => this.pushToast('Copied', `${label} copied to clipboard.`, 'info'),
      () => this.pushToast('Copy Failed', 'Clipboard permission denied.', 'error')
    );
  }

  togglePromoteRule(event: Event): void {
    const target = event.target as HTMLInputElement;
    this.promoteRule.set(target.checked);
  }

  dismissToast(id: number): void {
    this.toasts.update((list) => list.filter((t) => t.id !== id));
  }

  private handleIngestResponse(source: string, res: { id: string; status: string }): void {
    if (res.status === 'Processed') {
      this.pushToast('200 OK → Auto-Healed', `${source} webhook validated & processed immediately.`, 'success');
      this.refreshAll();
      return;
    }

    this.pushToast('202 Accepted → Queued in DLQ', `${source} drift detected; PII redacted & queued.`, 'info');
    this.activeTab.set('inspector');
    this.refreshAll(res.id);
    this.startPolling();
  }

  private pushToast(title: string, detail: string, kind: 'success' | 'info' | 'error'): void {
    const id = ++this.toastSeq;
    this.toasts.update((list) => [...list, { id, title, detail, kind }]);
    setTimeout(() => this.dismissToast(id), 3800);
  }

  private syncPollingState(events: DlqEventDto[]): void {
    const hasAnalyzing = events.some((e) => !e.repairProposal && !e.repairError);
    if (hasAnalyzing) {
      this.startPolling();
    } else {
      this.stopPolling();
    }
  }

  private startPolling(): void {
    if (this.pollingSub) return;

    this.pollingSub = interval(1500)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => {
        this.api.getDashboard().subscribe({
          next: (res) => {
            this.apiOnline.set(true);
            this.stats.set(res.stats);
            this.dlqEvents.set(res.dlqEvents);
            this.syncPollingState(res.dlqEvents);
          },
          error: () => {
            this.apiOnline.set(false);
            this.stopPolling();
          }
        });
      });
  }

  private stopPolling(): void {
    if (this.pollingSub) {
      this.pollingSub.unsubscribe();
      this.pollingSub = null;
    }
  }

  private prettyJson(raw: string): string {
    try {
      return JSON.stringify(JSON.parse(raw), null, 2);
    } catch {
      return raw;
    }
  }
}
