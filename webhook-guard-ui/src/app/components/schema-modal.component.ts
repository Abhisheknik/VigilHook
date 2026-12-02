import { Component, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';

@Component({
  selector: 'app-schema-modal',
  standalone: true,
  imports: [FormsModule],
  template: `
    <div class="modal-backdrop" (click)="closed.emit()">
      <div class="modal-card" (click)="$event.stopPropagation()">
        <div class="modal-header">
          <h3>Register New Integration Source</h3>
          <button type="button" class="modal-close" (click)="closed.emit()">×</button>
        </div>

        <div class="modal-body">
          <label class="field-label">
            Vendor / Source Name
            <input
              type="text"
              class="text-input"
              placeholder="e.g., Stripe, Razorpay, Salesforce"
              [ngModel]="sourceName()"
              (ngModelChange)="sourceName.set($event)"
            />
          </label>

          <label class="field-label">
            Required Fields (comma-separated)
            <input
              type="text"
              class="text-input"
              placeholder="event_id, customer_email, amount"
              [ngModel]="requiredFieldsText()"
              (ngModelChange)="requiredFieldsText.set($event)"
            />
          </label>

          <label class="field-label">
            Downstream Target URL (optional)
            <input
              type="url"
              class="text-input"
              placeholder="https://webhook.site/your-endpoint"
              [ngModel]="targetUrl()"
              (ngModelChange)="targetUrl.set($event)"
            />
          </label>

          @if (localError() || serverError()) {
            <p class="form-error">{{ localError() || serverError() }}</p>
          }
        </div>

        <div class="modal-footer">
          <button type="button" class="btn-ghost" (click)="closed.emit()">Cancel</button>
          <button type="button" class="btn-primary-blue" [disabled]="saving()" (click)="submit()">
            {{ saving() ? 'Saving...' : 'Create Source' }}
          </button>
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
    .text-input {
      background: #09090b;
      border: 1px solid #27272a;
      border-radius: 6px;
      color: #fafafa;
      padding: 8px 10px;
      font-size: 12px;
    }
    .form-error { margin: 0; font-size: 12px; color: #f43f5e; }
    .btn-ghost {
      background: transparent; color: #a1a1aa; border: 1px solid #27272a;
      border-radius: 6px; padding: 5px 11px; font-size: 12px; font-weight: 500; cursor: pointer;
    }
    .btn-primary-blue {
      background: #6366f1; color: #fff; border: 1px solid transparent;
      border-radius: 6px; padding: 5px 11px; font-size: 12px; font-weight: 500; cursor: pointer;
    }
    .btn-primary-blue:disabled { opacity: 0.45; cursor: not-allowed; }
  `]
})
export class SchemaModalComponent {
  readonly saving = input<boolean>(false);
  readonly serverError = input<string | null>(null);
  readonly closed = output<void>();
  readonly submitted = output<{ sourceName: string; requiredFields: string[]; targetUrl: string | null }>();

  readonly sourceName = signal<string>('');
  readonly requiredFieldsText = signal<string>('event_id, customer_email, amount');
  readonly targetUrl = signal<string>('');
  readonly localError = signal<string | null>(null);

  submit(): void {
    const name = this.sourceName().trim();
    const fields = this.requiredFieldsText()
      .split(',')
      .map((f) => f.trim())
      .filter((f) => f.length > 0);
    const url = this.targetUrl().trim() || null;

    if (!name) {
      this.localError.set('Source name is required (e.g., Stripe, Razorpay).');
      return;
    }
    if (fields.length === 0) {
      this.localError.set('Enter at least one required field.');
      return;
    }

    this.localError.set(null);
    this.submitted.emit({ sourceName: name, requiredFields: fields, targetUrl: url });
  }
}
