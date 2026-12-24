import { DOCUMENT } from '@angular/common';
import { ChangeDetectorRef, Component, computed, DestroyRef, ElementRef, inject, signal, ViewChild } from '@angular/core';
import { FormBuilder, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription } from 'rxjs';
import { AuditEvent, AuditLogsService } from './audit-logs.service';

@Component({
  standalone: true, imports: [ReactiveFormsModule, RouterLink],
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
  @ViewChild('details', { static: true }) private details!: ElementRef<HTMLDialogElement>;
  private readonly document = inject(DOCUMENT);
  private readonly changes = inject(ChangeDetectorRef);
  private opener?: HTMLButtonElement;
  private previousOverflow = '';
  private previousGutter = '';
  private scrollTop = 0;
  readonly fields = computed(() => {
    const row = this.selected();
    return [...new Set([...Object.keys(row?.before ?? {}), ...Object.keys(row?.after ?? {})])];
  });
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

  constructor() {
    this.destroyRef.onDestroy(() => this.releaseDialog());
    this.load(1);
  }

  view(row: AuditEvent, opener: HTMLButtonElement) {
    this.selected.set(row);
    this.opener = opener;
    const root = this.document.documentElement;
    this.scrollTop = root.scrollTop;
    this.previousOverflow = root.style.overflow;
    this.previousGutter = root.style.scrollbarGutter;
    root.style.scrollbarGutter = 'stable';
    root.style.overflow = 'hidden';
    this.changes.detectChanges();
    this.details.nativeElement.showModal();
    root.scrollTop = this.scrollTop;
  }

  releaseDialog() {
    if (!this.opener) return;
    const root = this.document.documentElement;
    root.style.overflow = this.previousOverflow;
    root.style.scrollbarGutter = this.previousGutter;
    this.opener.focus({ preventScroll: true });
    root.scrollTop = this.scrollTop;
    this.opener = undefined;
    this.selected.set(null);
  }

  backdropClick(event: MouseEvent) {
    const dialog = this.details.nativeElement;
    if (event.target !== dialog) return;
    const rect = dialog.getBoundingClientRect();
    if (event.clientX < rect.left || event.clientX > rect.right ||
        event.clientY < rect.top || event.clientY > rect.bottom) dialog.close();
  }

  fieldLabel(key: string) {
    const words = key.replace(/_/g, ' ').replace(/([a-z])([A-Z])/g, '$1 $2');
    return words.charAt(0).toUpperCase() + words.slice(1);
  }
  apply() {
    this.applied = this.filters.getRawValue();
    if (this.applied.unattributed) this.applied.actor = '';
    this.load(1);
  }
  load(page: number) {
    this.request?.unsubscribe();
    if (this.details?.nativeElement.open) this.details.nativeElement.close();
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
