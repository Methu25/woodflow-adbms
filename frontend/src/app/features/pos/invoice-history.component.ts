import { CommonModule } from '@angular/common';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink, RouterLinkActive } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PermissionsService } from '../../core/auth/permissions.service';
import { NotificationsService } from '../notifications/notifications.service';
import { PosCounterService, PosInvoice } from './pos-counter.service';

@Component({
  selector: 'app-invoice-history',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, RouterLinkActive],
  templateUrl: './invoice-history.component.html',
  styleUrls: [
    './pos-header.scss',
    './pos-dialogs.scss',
    './invoice-history.component.scss',
    './invoice-history-detail.scss',
  ],
})
export class InvoiceHistoryComponent {
  private readonly posService = inject(PosCounterService);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  readonly auth = inject(AuthService);
  readonly permissions = inject(PermissionsService);
  readonly notifications = inject(NotificationsService);

  readonly now = new Date();
  readonly todayIso = new Date().toLocaleDateString('en-CA', { timeZone: 'Asia/Colombo' });

  readonly navTabs = [
    { label: '01 Counter POS / Billing', route: '/pos', exact: true },
    { label: '02 Invoice History & Reprint', route: '/pos/invoices', exact: false },
    { label: '03 Till Closing', route: '/pos/till-closing', exact: false },
  ];

  readonly paymentFilters = ['All', 'Cash', 'Card', 'Bank Slip'];
  readonly searchQuery = signal<string>('');
  readonly selectedPayment = signal<string>('All');
  readonly filterTodayOnly = signal<boolean>(false);
  readonly currentPage = signal<number>(1);

  readonly invoices = signal<PosInvoice[]>([]);
  readonly totalCount = signal<number>(0);
  readonly pendingCount = signal<number>(0);
  readonly selectedInvoice = signal<PosInvoice | null>(null);
  readonly loading = signal<boolean>(false);
  readonly submitting = signal<boolean>(false);
  readonly feedbackMessage = signal<string>('');
  readonly errorMessage = signal<string>('');

  readonly inlinePin = signal<string>('');
  readonly inlineReason = signal<string>('');

  readonly showDetailDrawer = signal<boolean>(false);
  readonly showReprintDialog = signal<boolean>(false);
  readonly showMultiStepVoidModal = signal<boolean>(false);
  readonly selectedVoidItemIds = signal<number[]>([]);
  readonly modalVoidReason = signal<string>('');
  readonly modalOwnerPin = signal<string>('');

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
    this.isOwner() ? (this.notifications.unreadCount() ?? this.pendingCount()) : this.pendingCount(),
  );

  readonly pagedInvoices = computed(() => {
    const start = (this.currentPage() - 1) * 8;
    return this.invoices().slice(start, start + 8);
  });

  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.invoices().length / 8)));
  readonly pageNumbers = computed(() =>
    Array.from({ length: this.totalPages() }, (_, idx) => idx + 1),
  );

  readonly selectedUnitsCount = computed(() =>
    (this.selectedInvoice()?.items ?? [])
      .filter(i => !i.isRefunded)
      .reduce((sum, i) => sum + i.quantity, 0),
  );

  readonly multiStepRefundAmount = computed(() => {
    const inv = this.selectedInvoice();
    if (!inv) return 0;
    const ids = this.selectedVoidItemIds();
    const chosen = inv.items.filter(i => ids.includes(i.itemId));
    if (chosen.length === 0) return 0;
    if ((inv.extraDepositsPaid ?? 0) > 0 || chosen.length === inv.items.length) {
      return Math.round((inv.totalAmount + (inv.extraDepositsPaid ?? 0)) * 100) / 100;
    }
    const ratio = inv.subtotalAmount > 0 ? chosen.reduce((s, i) => s + i.subtotal, 0) / inv.subtotalAmount : 1;
    return Math.round(inv.totalAmount * ratio * 100) / 100;
  });

  constructor() {
    this.permissions.refresh().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ error: () => {} });
    if (this.auth.user()?.role === 'OWNER') {
      this.notifications.refreshUnreadCount();
    }
    const initialSearch = this.route.snapshot.queryParamMap.get('search')?.trim() ?? '';
    if (initialSearch) {
      this.searchQuery.set(initialSearch);
    }
    this.loadHistory();
  }

  hasRefundableItems(inv: PosInvoice | null): boolean {
    if (!inv || inv.invoiceStatus === 'VOIDED') return false;
    if (inv.linkedInstallmentAgreementNumber) return false;
    return inv.items.some(i => !i.isRefunded);
  }

  cumulativePaid(inv: PosInvoice): number {
    return Math.round((inv.totalAmount + (inv.extraDepositsPaid ?? 0)) * 100) / 100;
  }

  goToPage(page: number): void {
    const clamped = Math.min(Math.max(1, page), this.totalPages());
    this.currentPage.set(clamped);
  }

  loadHistory(): void {
    this.loading.set(true);
    this.errorMessage.set('');
    this.posService
      .listInvoices(
        this.searchQuery(),
        this.selectedPayment(),
        this.filterTodayOnly() ? this.todayIso : '',
      )
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: res => {
          this.invoices.set(res.invoices);
          this.totalCount.set(res.totalCount);
          this.pendingCount.set(res.pendingCount);
          const curId = this.selectedInvoice()?.invoiceId;
          const match = res.invoices.find(i => i.invoiceId === curId) ?? res.invoices[0] ?? null;
          this.selectedInvoice.set(match);
        },
        error: err => {
          this.errorMessage.set(
            err?.error?.message || 'Unable to load counter invoice history from PostgreSQL.',
          );
        },
      });
  }

  onSearch(val: string): void {
    this.searchQuery.set(val);
    this.currentPage.set(1);
    this.loadHistory();
  }

  selectPaymentFilter(mode: string): void {
    this.selectedPayment.set(mode);
    this.currentPage.set(1);
    this.loadHistory();
  }

  toggleDateFilter(): void {
    this.filterTodayOnly.set(!this.filterTodayOnly());
    this.currentPage.set(1);
    this.loadHistory();
  }

  selectRow(inv: PosInvoice): void {
    this.selectedInvoice.set(inv);
    this.errorMessage.set('');
    this.feedbackMessage.set('');
  }

  openMultiStepVoid(): void {
    const inv = this.selectedInvoice();
    if (!inv) return;
    if (!this.isOwner()) {
      this.errorMessage.set('Owner authorization is required to initiate invoice voids or refunds.');
      return;
    }
    const firstActive = inv.items.filter(i => !i.isRefunded).map(i => i.itemId);
    this.selectedVoidItemIds.set(firstActive);
    this.modalVoidReason.set('');
    this.modalOwnerPin.set('');
    this.errorMessage.set('');
    this.showMultiStepVoidModal.set(true);
  }

  toggleVoidItemSelection(itemId: number): void {
    const inv = this.selectedInvoice();
    if (inv && (inv.extraDepositCount ?? 0) > 0) return;
    this.selectedVoidItemIds.update(ids =>
      ids.includes(itemId) ? ids.filter(x => x !== itemId) : [...ids, itemId],
    );
  }

  confirmInlineVoid(): void {
    const inv = this.selectedInvoice();
    if (!inv || this.submitting()) return;
    if (!this.isOwner()) {
      this.errorMessage.set('Only an Owner account can confirm an invoice void.');
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set('');
    this.posService
      .voidOrRefundInvoice(inv.invoiceId, {
        reason: this.inlineReason(),
        ownerPin: this.inlinePin(),
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: updated => {
          this.selectedInvoice.set(updated);
          this.inlinePin.set('');
          this.inlineReason.set('');
          this.feedbackMessage.set(
            `Invoice #${updated.invoiceNumber} marked ${updated.invoiceStatus} and showroom stock restored in PostgreSQL.`,
          );
          this.loadHistory();
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to void invoice.');
        },
      });
  }

  confirmMultiStepVoid(): void {
    const inv = this.selectedInvoice();
    if (!inv || this.submitting()) return;
    if (this.selectedVoidItemIds().length === 0) {
      this.errorMessage.set('Select at least one line item to void or refund.');
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set('');
    this.posService
      .voidOrRefundInvoice(inv.invoiceId, {
        reason: this.modalVoidReason(),
        ownerPin: this.modalOwnerPin(),
        itemIds: this.selectedVoidItemIds(),
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: updated => {
          this.selectedInvoice.set(updated);
          this.showMultiStepVoidModal.set(false);
          this.feedbackMessage.set(
            `Invoice #${updated.invoiceNumber} updated (${updated.invoiceStatus}) and audit_logs recorded in PostgreSQL.`,
          );
          this.loadHistory();
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Void / refund request failed.');
        },
      });
  }

  printReceipt(): void {
    window.print();
  }

  downloadReceiptPdf(inv: PosInvoice): void {
    this.errorMessage.set('');
    this.posService
      .downloadInvoiceReceiptPdf(inv.invoiceId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: blob => {
          const url = URL.createObjectURL(blob);
          const a = document.createElement('a');
          a.href = url;
          a.download = `${inv.invoiceNumber}-receipt.pdf`;
          a.click();
          URL.revokeObjectURL(url);
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to download receipt PDF.');
        },
      });
  }

  statusBadgeClass(status: string): string {
    switch (status) {
      case 'PENDING':
        return 'st-pending';
      case 'VOIDED':
        return 'st-voided';
      case 'REFUNDED':
        return 'st-refunded';
      default:
        return 'st-paid';
    }
  }

  statusLabel(status: string): string {
    switch (status) {
      case 'PENDING':
        return 'Pending';
      case 'VOIDED':
        return 'Voided';
      case 'REFUNDED':
        return 'Refunded';
      default:
        return 'Paid';
    }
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

  formatWhole(amount: number): string {
    return 'Rs. ' + Math.round(amount ?? 0).toLocaleString('en-US');
  }
}
