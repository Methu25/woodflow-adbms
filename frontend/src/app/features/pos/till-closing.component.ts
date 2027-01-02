import { CommonModule } from '@angular/common';
import { Component, DestroyRef, WritableSignal, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink, RouterLinkActive } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PermissionsService } from '../../core/auth/permissions.service';
import { NotificationsService } from '../notifications/notifications.service';
import { PosCounterService, PosTillSummary } from './pos-counter.service';

@Component({
  selector: 'app-till-closing',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, RouterLinkActive],
  templateUrl: './till-closing.component.html',
  styleUrls: [
    './pos-header.scss',
    './pos-dialogs.scss',
    './till-closing.component.scss',
    './till-closing-locked.scss',
  ],
})
export class TillClosingComponent {
  private readonly posService = inject(PosCounterService);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  readonly auth = inject(AuthService);
  readonly permissions = inject(PermissionsService);
  readonly notifications = inject(NotificationsService);

  readonly now = new Date();
  readonly topSearch = signal<string>('');

  readonly navTabs = [
    { label: '01 Counter POS / Billing', route: '/pos', exact: true },
    { label: '02 Invoice History & Reprint', route: '/pos/invoices', exact: false },
    { label: '03 Till Closing', route: '/pos/till-closing', exact: false },
  ];

  readonly summary = signal<PosTillSummary | null>(null);
  readonly notes5000 = signal<number>(0);
  readonly notes1000 = signal<number>(0);
  readonly notes500 = signal<number>(0);
  readonly notes100 = signal<number>(0);
  readonly coins50 = signal<number>(0);
  readonly coinsAmount = signal<number>(0);

  readonly loading = signal<boolean>(false);
  readonly submitting = signal<boolean>(false);
  readonly showCloseConfirmDialog = signal<boolean>(false);
  readonly showZReportDialog = signal<boolean>(false);
  readonly statusNotice = signal<string>('');
  readonly errorMessage = signal<string>('');

  readonly isOwner = computed(() => this.auth.user()?.role === 'OWNER');
  readonly cashierName = computed(() => this.auth.user()?.fullName || 'Showroom Cashier');
  readonly cashierRole = computed(() => (this.isOwner() ? 'Owner · Cashier' : 'Cashier'));
  readonly cashierInitials = computed(() => {
    const parts = this.cashierName().trim().split(/\s+/).filter(Boolean);
    if (parts.length === 0) return 'SC';
    if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
    return (parts[0][0] + parts[1][0]).toUpperCase();
  });
  readonly bellCount = computed(() =>
    this.isOwner()
      ? (this.notifications.unreadCount() ?? 0)
      : (this.summary()?.cashInvoiceCount ?? 0) +
        (this.summary()?.cardSlipCount ?? 0) +
        (this.summary()?.bankSlipCount ?? 0),
  );

  readonly isClosed = computed(() => this.summary()?.sessionStatus === 'CLOSED');
  readonly openingFloat = computed(() => this.summary()?.openingFloat ?? 0);
  readonly cashSales = computed(() => this.summary()?.cashSalesAmount ?? 0);
  readonly cardSales = computed(() => this.summary()?.cardSalesAmount ?? 0);
  readonly bankSlipSales = computed(() => this.summary()?.bankSlipAmount ?? 0);
  readonly grossRevenue = computed(() => this.cashSales() + this.cardSales() + this.bankSlipSales());
  readonly expectedCash = computed(() => this.openingFloat() + this.cashSales());

  readonly countedCash = computed(
    () =>
      Math.round(
        (this.notes5000() * 5000 +
          this.notes1000() * 1000 +
          this.notes500() * 500 +
          this.notes100() * 100 +
          this.coins50() * 50 +
          this.coinsAmount()) *
          100,
      ) / 100,
  );
  readonly variance = computed(() => Math.round((this.countedCash() - this.expectedCash()) * 100) / 100);
  readonly safeDepositCash = computed(() => Math.max(0, Math.round((this.countedCash() - this.openingFloat()) * 100) / 100));

  constructor() {
    this.permissions.refresh().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ error: () => {} });
    if (this.auth.user()?.role === 'OWNER') {
      this.notifications.refreshUnreadCount();
    }
    this.loadTill();
  }

  loadTill(): void {
    this.loading.set(true);
    this.errorMessage.set('');
    this.posService
      .getTillSummary()
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: res => {
          this.summary.set(res);
          this.notes5000.set(res.notes5000Count);
          this.notes1000.set(res.notes1000Count);
          this.notes500.set(res.notes500Count);
          this.notes100.set(res.notes100Count);
          this.coins50.set(res.coins50Count);
          this.coinsAmount.set(res.coinsAmount ?? 0);
        },
        error: err => {
          this.errorMessage.set(
            err?.error?.message || 'Unable to load register till session from PostgreSQL.',
          );
        },
      });
  }

  setNoteCount(target: WritableSignal<number>, raw: unknown): void {
    const parsed = Math.max(0, Math.floor(Number(raw) || 0));
    target.set(parsed);
    this.onDenomChange();
  }

  setCoinsAmount(raw: unknown): void {
    const parsed = Math.max(0, Math.round((Number(raw) || 0) * 100) / 100);
    this.coinsAmount.set(parsed);
    this.onDenomChange();
  }

  onDenomChange(): void {
    if (this.isClosed()) return;
    this.errorMessage.set('');
    this.posService
      .updateTillCount({
        notes5000Count: Math.max(0, Math.floor(this.notes5000())),
        notes1000Count: Math.max(0, Math.floor(this.notes1000())),
        notes500Count: Math.max(0, Math.floor(this.notes500())),
        notes100Count: Math.max(0, Math.floor(this.notes100())),
        coins50Count: Math.max(0, Math.floor(this.coins50())),
        coinsAmount: Math.max(0, Math.round(this.coinsAmount() * 100) / 100),
      })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: res => this.summary.set(res),
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to save physical till cash count.');
        },
      });
  }

  confirmCloseDay(): void {
    if (this.submitting() || this.isClosed()) return;
    this.submitting.set(true);
    this.errorMessage.set('');

    this.posService
      .closeTillDay({
        notes5000Count: Math.max(0, Math.floor(this.notes5000())),
        notes1000Count: Math.max(0, Math.floor(this.notes1000())),
        notes500Count: Math.max(0, Math.floor(this.notes500())),
        notes100Count: Math.max(0, Math.floor(this.notes100())),
        coins50Count: Math.max(0, Math.floor(this.coins50())),
        coinsAmount: Math.max(0, Math.round(this.coinsAmount() * 100) / 100),
        verifiedByName: 'Wimalasiri (Owner)',
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: closed => {
          this.summary.set(closed);
          this.showCloseConfirmDialog.set(false);
          this.showZReportDialog.set(true);
          this.statusNotice.set(
            `Day Locked · Register ${closed.tillNumber} Closed · Z-Report #${closed.zReportNumber} finalized in PostgreSQL.`,
          );
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to close till day.');
        },
      });
  }

  onTopSearchEnter(): void {
    const query = this.topSearch().trim();
    if (!query) {
      void this.router.navigate(['/pos']);
      return;
    }
    void this.router.navigate(['/pos/invoices'], { queryParams: { search: query } });
  }

  reopenDay(): void {
    if (this.submitting() || !this.isClosed() || !this.isOwner()) return;
    this.submitting.set(true);
    this.errorMessage.set('');

    this.posService
      .reopenTillDay()
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: reopened => {
          this.summary.set(reopened);
          this.statusNotice.set(
            `Register ${reopened.tillNumber} reopened by Owner. Counter POS checkouts and refunds are active again.`,
          );
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to reopen register session.');
        },
      });
  }

  printReport(): void {
    window.print();
  }

  downloadZReportPdf(): void {
    this.errorMessage.set('');
    const sessionDate = this.summary()?.sessionDate;
    this.posService
      .downloadTillZReportPdf(sessionDate)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: blob => {
          const url = URL.createObjectURL(blob);
          const a = document.createElement('a');
          a.href = url;
          a.download = `${this.summary()?.zReportNumber || 'z-report'}.pdf`;
          a.click();
          URL.revokeObjectURL(url);
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to download Z-Report PDF.');
        },
      });
  }

  formatCurrency(amount: number): string {
    return (
      'Rs. ' +
      (amount ?? 0).toLocaleString('en-US', {
        minimumFractionDigits: 2,
        maximumFractionDigits: 2,
      })
    );
  }
}
