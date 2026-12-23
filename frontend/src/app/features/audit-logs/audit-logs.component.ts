import { KeyValuePipe } from '@angular/common';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription } from 'rxjs';
import { AuditEvent, AuditLogsService } from './audit-logs.service';

@Component({
  standalone: true, imports: [KeyValuePipe, ReactiveFormsModule, RouterLink],
  templateUrl: './audit-logs.component.html', styleUrl: './audit-logs.component.scss'
})
export class AuditLogsComponent {
  private readonly api = inject(AuditLogsService);
  private readonly destroyRef = inject(DestroyRef);
  readonly filters = inject(FormBuilder).nonNullable.group({
    action: '', entity: '', actor: '', from: '', to: '', unattributed: false
  });
  private applied = this.filters.getRawValue();
  private request?: Subscription;
  readonly rows = signal<AuditEvent[]>([]);
  readonly selected = signal<AuditEvent | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly hasNext = signal(false);
  readonly page = signal(1);
  private readonly colombo = new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Asia/Colombo', year: 'numeric', month: 'short', day: 'numeric',
    hour: 'numeric', minute: '2-digit', hour12: true
  });

  timestamp(value: string | null) {
    return value ? this.colombo.format(new Date(value)) + ' (SLST)' : 'Unavailable';
  }

  actor(row: AuditEvent) {
    if (row.actorId === null)
      return row.action === 'LOGIN_FAILED' ? 'Anonymous login attempt' : 'System / unattributed';
    return row.actorName ? row.actorName + ' (#' + row.actorId + ')' : 'User #' + row.actorId;
  }

  constructor() { this.load(1); }
  apply() {
    this.applied = this.filters.getRawValue();
    if (this.applied.unattributed) this.applied.actor = '';
    this.load(1);
  }
  load(page: number) {
    this.request?.unsubscribe();
    this.selected.set(null);
    this.error.set('');
    this.rows.set([]);
    this.hasNext.set(false);
    this.page.set(page);
    this.loading.set(true);
    const params = Object.fromEntries(Object.entries(this.applied).filter(([,v]) => v !== ''));
    this.request = this.api.list({ ...params, page }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => {
        this.rows.set(result.events); this.hasNext.set(result.hasNext); this.loading.set(false);
      },
      error: err => {
        this.error.set(err.status === 400 ? 'Check the filters and date range.' : 'Audit logs could not be loaded.');
        this.loading.set(false);
      }
    });
  }
}
