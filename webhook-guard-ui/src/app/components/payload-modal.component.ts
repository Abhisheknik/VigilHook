import { Component, input, output, signal, OnChanges } from '@angular/core';
import { FormsModule } from '@angular/forms';

export interface SchemaOption {
  id: string;
  sourceName: string;
  requiredFields: string[];
}

@Component({
  selector: 'app-payload-modal',
  standalone: true,
  imports: [FormsModule],
  template: `
    <div class="modal-backdrop" (click)="closed.emit()">
      <div class="modal-card" (click)="$event.stopPropagation()">
        <div class="modal-header">
          <h3>Send Custom Webhook Payload</h3>
          <button type="button" class="modal-close" (click)="closed.emit()">×</button>
        </div>

        <div class="modal-body">
          <label class="field-label">
            Vendor Source
            <select class="select-input" [ngModel]="source()" (ngModelChange)="onSourceChange($event)">
              @for (s of schemas(); track s.id) {
                <option [value]="s.sourceName">{{ s.sourceName }}</option>
              }
            </select>
          </label>

          <label class="field-label">
            JSON Payload (PII will be redacted before storage &amp; LLM analysis)
            <textarea
              class="json-editor"
              rows="9"
              [ngModel]="jsonText()"
              (ngModelChange)="jsonText.set($event)"
            ></textarea>
          </label>

          @if (jsonError()) {
            <p class="form-error">{{ jsonError() }}</p>
          }
        </div>

        <div class="modal-footer">
          <button type="button" class="btn-ghost" (click)="closed.emit()">Cancel</button>
          <button type="button" class="btn-primary-blue" (click)="submit()">Send Webhook</button>
        </div>
      </div>
    </div>
  `,
  styles: [`
    .modal-backdrop {
      position: fixed;
      inset: 0;
      background: rgba(4, 6, 12, 0.75);
      backdrop-filter: blur(4px);
      display: grid;
      place-items: center;
      z-index: 40;
      padding: 16px;
    }
    .modal-card {
      width: 100%;
      max-width: 540px;
      background: #111113;
      border: 1px solid #27272a;
      border-radius: 8px;
      overflow: hidden;
    }
    .modal-header, .modal-footer {
      display: flex;
      justify-content: space-between;
      align-items: center;
      padding: 12px 16px;
      border-bottom: 1px solid #27272a;
    }
    .modal-header h3 { margin: 0; font-size: 13px; font-weight: 600; color: #fafafa; }
    .modal-footer { border-bottom: none; border-top: 1px solid #27272a; justify-content: flex-end; gap: 8px; }
    .modal-close { background: none; border: none; color: #71717a; font-size: 16px; cursor: pointer; }
    .modal-body { padding: 14px 16px; display: flex; flex-direction: column; gap: 12px; }
    .field-label { display: flex; flex-direction: column; gap: 6px; font-size: 12px; color: #a1a1aa; }
    .select-input, .json-editor {
      background: #09090b;
      border: 1px solid #27272a;
      border-radius: 6px;
      color: #fafafa;
      padding: 8px 10px;
      font-size: 12px;
    }
    .json-editor { font-family: var(--font-mono); resize: vertical; }
    .form-error { margin: 0; font-size: 12px; color: #f43f5e; }
    .btn-ghost {
      background: transparent; color: #a1a1aa; border: 1px solid #27272a;
      border-radius: 6px; padding: 5px 11px; font-size: 12px; font-weight: 500; cursor: pointer;
    }
    .btn-primary-blue {
      background: #6366f1; color: #fff; border: 1px solid transparent;
      border-radius: 6px; padding: 5px 11px; font-size: 12px; font-weight: 500; cursor: pointer;
    }
  `]
})
export class PayloadModalComponent implements OnChanges {
  readonly schemas = input.required<SchemaOption[]>();
  readonly closed = output<void>();
  readonly submitted = output<{ source: string; payload: unknown }>();

  readonly source = signal<string>('Workday');
  readonly jsonText = signal<string>('');
  readonly jsonError = signal<string | null>(null);

  ngOnChanges(): void {
    const first = this.schemas()[0]?.sourceName ?? 'Workday';
    this.onSourceChange(first);
  }

  onSourceChange(sourceName: string): void {
    this.source.set(sourceName);
    const schema = this.schemas().find((s) => s.sourceName === sourceName);
    if (sourceName === 'Workday') {
      this.jsonText.set(
        JSON.stringify(
          {
            candidate_id: 'WD-9941',
            candidate_email: 'priya.sharma@enterprise.io',
            candidate_name: 'Priya Sharma',
            job_code: 'STAFF-BE-01'
          },
          null,
          2
        )
      );
    } else if (sourceName === 'HubSpot') {
      this.jsonText.set(
        JSON.stringify(
          {
            contact_id: 'HS-4410',
            primary_email: 'alex.chen@saas.co',
            phone_number: '+1-555-0148',
            deal_stage: 'negotiation'
          },
          null,
          2
        )
      );
    } else if (schema) {
      const obj: Record<string, string> = {};
      for (const field of schema.requiredFields) {
        obj[field] = field.includes('email') ? 'user@example.com' : `sample_${field}`;
      }
      this.jsonText.set(JSON.stringify(obj, null, 2));
    }
    this.jsonError.set(null);
  }

  submit(): void {
    try {
      const payload = JSON.parse(this.jsonText());
      this.submitted.emit({ source: this.source(), payload });
    } catch {
      this.jsonError.set('Invalid JSON syntax. Please fix before sending.');
    }
  }
}
