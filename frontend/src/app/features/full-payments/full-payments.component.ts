import { CommonModule } from '@angular/common';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { PermissionsService } from '../../core/auth/permissions.service';
import {
  FullPaymentConfirmation,
  FullPaymentHistoryItem,
  FullPaymentsService,
  UniversalFullPaymentOrderCard,
  UniversalFullPaymentOrderDetail,
  UniversalFullPaymentsSummary,
} from './full-payments.service';

@Component({
  selector: 'app-full-payments',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink],
  templateUrl: './full-payments.component.html',
  styleUrl: './full-payments.component.scss',
})
export class FullPaymentsComponent {
  private readonly service = inject(FullPaymentsService);
  private readonly destroyRef = inject(DestroyRef);
  readonly permissions = inject(PermissionsService);

  readonly loading = signal<boolean>(false);
  readonly loadingDetail = signal<boolean>(false);
  readonly submitting = signal<boolean>(false);
  readonly delivering = signal<boolean>(false);
  readonly errorMessage = signal<string>('');
  readonly successMessage = signal<string>('');

  readonly summary = signal<UniversalFullPaymentsSummary>({
    totalOrders: 0,
    outstandingCustomOrders: 0,
    outstandingRetailOrders: 0,
    partiallyPaidOrders: 0,
    completedOrders: 0,
    totalOutstandingBalance: 0,
    totalPaymentsReceived: 0,
    completedCustomOrders: 0,
    completedRetailOrders: 0,
    cancelledCustomOrders: 0,
    voidedOrRefundedRetailOrders: 0,
  });
  readonly items = signal<UniversalFullPaymentOrderCard[]>([]);
  readonly totalCount = signal<number>(0);
  readonly page = signal<number>(1);
  readonly pageSize = signal<number>(12);
  readonly totalPages = signal<number>(1);

  readonly sourceFilter = signal<string>('ALL');
  readonly statusFilter = signal<string>('ALL');
  readonly methodFilter = signal<string>('ALL');
  readonly searchQuery = signal<string>('');
  readonly dateFrom = signal<string>('');
  readonly dateTo = signal<string>('');
  readonly activeQuickCard = signal<string>('ALL');

  readonly selectedDetail = signal<UniversalFullPaymentOrderDetail | null>(null);
  readonly activeReceipt = signal<FullPaymentHistoryItem | null>(null);
  readonly lastConfirmation = signal<FullPaymentConfirmation | null>(null);

  // Remaining payment form state (supports both Customized & Non-Customized advance orders)
  readonly payAmount = signal<number>(0);
  readonly payMethod = signal<'CASH' | 'CARD' | 'BANK_TRANSFER'>('CASH');
  readonly payReference = signal<string>('');
  readonly payCashReceived = signal<number>(0);
  readonly payConfirmed = signal<boolean>(false);
  readonly payProofFile = signal<File | null>(null);
  readonly payIdempotencyKey = signal<string>('');
  readonly payError = signal<string>('');

  readonly changeDue = computed(() =>
    this.payMethod() === 'CASH'
      ? Math.max(0, Math.round((this.payCashReceived() - (Number(this.payAmount()) || 0)) * 100) / 100)
      : 0,
  );

  readonly previewNewTotalPaid = computed(() => {
    const det = this.selectedDetail();
    if (!det) return 0;
    const amt = Math.max(0, Number(this.payAmount()) || 0);
    return Math.round((det.totalPaid + amt) * 100) / 100;
  });

  readonly previewNewRemaining = computed(() => {
    const det = this.selectedDetail();
    if (!det) return 0;
    const amt = Math.max(0, Number(this.payAmount()) || 0);
    return Math.max(0, Math.round((det.remainingBalance - amt) * 100) / 100);
  });

  readonly canCollect = computed(
    () =>
      this.permissions.has('full_payments.create') &&
      this.selectedDetail()?.canRecordPayment === true &&
      (this.selectedDetail()?.remainingBalance ?? 0) > 0,
  );

  readonly canConfirmDelivery = computed(
    () =>
      this.permissions.has('full_payments.create') &&
      this.selectedDetail()?.deliveryEligible === true &&
      this.selectedDetail()?.deliveryConfirmed === false,
  );

  constructor() {
    this.permissions.refresh().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ error: () => {} });
    this.loadWorkspace();
  }

  loadWorkspace(resetPage = false): void {
    if (resetPage) this.page.set(1);
    this.loading.set(true);
    this.errorMessage.set('');
    this.service
      .getWorkspace({
        sourceType: this.sourceFilter(),
        paymentStatus: this.statusFilter(),
        paymentMethod: this.methodFilter(),
        search: this.searchQuery(),
        dateFrom: this.dateFrom(),
        dateTo: this.dateTo(),
        page: this.page(),
        pageSize: this.pageSize(),
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: res => {
          this.summary.set(res.summary);
          this.items.set(res.items);
          this.totalCount.set(res.totalCount);
          this.page.set(res.page);
          this.totalPages.set(res.totalPages);
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to load Universal Full Payments workspace.');
        },
      });
  }

  applyQuickFilter(card: string): void {
    this.activeQuickCard.set(card);
    this.dateFrom.set('');
    this.dateTo.set('');
    this.methodFilter.set('ALL');
    switch (card) {
      case 'OUTSTANDING_CUSTOM':
        this.sourceFilter.set('CUSTOM_ORDER');
        this.statusFilter.set('OUTSTANDING');
        break;
      case 'COMPLETED_CUSTOM':
        this.sourceFilter.set('CUSTOM_ORDER');
        this.statusFilter.set('PAID');
        break;
      case 'CANCELLED_CUSTOM':
        this.sourceFilter.set('CUSTOM_ORDER');
        this.statusFilter.set('CANCELLED');
        break;
      case 'OUTSTANDING_RETAIL':
        this.sourceFilter.set('RETAIL_ORDER');
        this.statusFilter.set('OUTSTANDING');
        break;
      case 'COMPLETED_RETAIL':
        this.sourceFilter.set('RETAIL_ORDER');
        this.statusFilter.set('PAID');
        break;
      case 'VOIDED_REFUNDED_RETAIL':
        this.sourceFilter.set('RETAIL_ORDER');
        this.statusFilter.set('VOIDED_OR_REFUNDED');
        break;
      case 'PARTIALLY_PAID':
        this.sourceFilter.set('ALL');
        this.statusFilter.set('PARTIALLY_PAID');
        break;
      case 'PAID':
        this.sourceFilter.set('ALL');
        this.statusFilter.set('PAID');
        break;
      default:
        this.sourceFilter.set('ALL');
        this.statusFilter.set('ALL');
        break;
    }
    this.loadWorkspace(true);
  }

  changePage(nextPage: number): void {
    if (nextPage < 1 || nextPage > this.totalPages() || nextPage === this.page()) return;
    this.page.set(nextPage);
    this.loadWorkspace();
  }

  openOrder(card: UniversalFullPaymentOrderCard): void {
    this.loadingDetail.set(true);
    this.errorMessage.set('');
    this.successMessage.set('');
    this.payError.set('');
    this.lastConfirmation.set(null);
    this.service
      .getOrderDetail(card.sourceType, card.sourceId)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loadingDetail.set(false)),
      )
      .subscribe({
        next: detail => {
          this.selectedDetail.set(detail);
          this.resetPaymentForm(detail.remainingBalance);
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to load full payment order details.');
        },
      });
  }

  closeDetail(): void {
    this.selectedDetail.set(null);
    this.activeReceipt.set(null);
    this.lastConfirmation.set(null);
    this.payError.set('');
    this.loadWorkspace();
  }

  fillFullSettlement(): void {
    const det = this.selectedDetail();
    if (!det) return;
    const rounded = Math.max(0, Math.round(det.remainingBalance * 100) / 100);
    this.payAmount.set(rounded);
    if (this.payMethod() === 'CASH') {
      this.payCashReceived.set(rounded);
    }
    this.payError.set('');
  }

  onPayAmountChange(value: number): void {
    const amt = Math.max(0, Number(value) || 0);
    this.payAmount.set(amt);
    if (this.payMethod() === 'CASH' && this.payCashReceived() < amt) {
      this.payCashReceived.set(amt);
    }
    this.payError.set('');
  }

  resetPaymentForm(defaultAmount: number): void {
    const rounded = Math.max(0, Math.round(defaultAmount * 100) / 100);
    this.payAmount.set(rounded);
    this.payCashReceived.set(rounded);
    this.payMethod.set('CASH');
    this.payReference.set('');
    this.payConfirmed.set(false);
    this.payProofFile.set(null);
    this.payIdempotencyKey.set(this.generateIdempotencyKey());
    this.payError.set('');
  }

  onProofSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.payProofFile.set(input.files && input.files.length > 0 ? input.files[0] : null);
  }

  onMethodChange(method: 'CASH' | 'CARD' | 'BANK_TRANSFER'): void {
    this.payMethod.set(method);
    this.payError.set('');
    if (method === 'CASH') {
      this.payCashReceived.set(Number(this.payAmount()) || 0);
      this.payProofFile.set(null);
    }
  }

  submitPayment(): void {
    const detail = this.selectedDetail();
    if (!detail || !this.canCollect() || this.submitting()) return;

    const amount = Number(this.payAmount());
    if (!Number.isFinite(amount) || amount <= 0) {
      this.payError.set('Enter a payment amount greater than zero.');
      return;
    }
    if (amount > detail.remainingBalance) {
      this.payError.set(`Payment cannot exceed remaining balance of ${this.formatLkr(detail.remainingBalance)}.`);
      return;
    }
    if (this.payMethod() === 'CASH' && this.payCashReceived() < amount) {
      this.payError.set('Cash received must be greater than or equal to the payment amount.');
      return;
    }
    if ((this.payMethod() === 'CARD' || this.payMethod() === 'BANK_TRANSFER') && this.payReference().trim().length < 4) {
      this.payError.set('Enter a valid transaction or bank transfer reference (minimum 4 characters).');
      return;
    }
    if (this.payMethod() === 'BANK_TRANSFER' && !this.payProofFile()) {
      this.payError.set('Upload a bank transfer proof image (PNG, JPG, or WEBP).');
      return;
    }
    if (!this.payConfirmed()) {
      this.payError.set('Please confirm that payment has been received.');
      return;
    }

    const formData = new FormData();
    formData.append('amountPaid', String(amount));
    formData.append('paymentMethod', this.payMethod());
    formData.append('paymentReceivedConfirmed', 'true');
    formData.append('referenceNumber', this.payReference().trim());
    formData.append('cashReceived', String(this.payMethod() === 'CASH' ? this.payCashReceived() : amount));
    formData.append('idempotencyKey', this.payIdempotencyKey());
    if (this.payProofFile()) {
      formData.append('receiptFile', this.payProofFile()!);
    }

    this.submitting.set(true);
    this.payError.set('');
    this.successMessage.set('');

    const req$ =
      detail.sourceType === 'RETAIL_ORDER'
        ? this.service.recordRetailOrderPayment(detail.sourceId, formData)
        : this.service.recordCustomOrderPayment(detail.sourceId, formData);

    req$
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: res => {
          this.selectedDetail.set(res.orderDetail);
          this.lastConfirmation.set(res);
          const matchingHistory = res.orderDetail.payments.find(p => p.receiptNumber === res.receipt.receiptNumber);
          if (matchingHistory) {
            this.activeReceipt.set(matchingHistory);
          }
          this.successMessage.set(
            res.wasDuplicate
              ? `Duplicate retry detected — showing existing receipt ${res.receipt.receiptNumber}.`
              : `Payment recorded! Receipt ${res.receipt.receiptNumber} · Status: ${this.statusLabel(res.orderDetail.paymentStatus)}.`,
          );
          this.resetPaymentForm(res.orderDetail.remainingBalance);
        },
        error: err => {
          this.payError.set(err?.error?.message || 'Unable to record remaining payment.');
        },
      });
  }

  confirmDelivery(): void {
    const detail = this.selectedDetail();
    if (!detail || !this.canConfirmDelivery() || this.delivering()) return;

    this.delivering.set(true);
    this.errorMessage.set('');
    this.successMessage.set('');
    this.service
      .confirmDelivery(detail.sourceType, detail.sourceId)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.delivering.set(false)),
      )
      .subscribe({
        next: updated => {
          this.selectedDetail.set(updated);
          this.successMessage.set(`Delivery / collection confirmed for ${updated.orderNumber}.`);
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to confirm delivery / collection.');
        },
      });
  }

  retryWhatsApp(depositId: number, markSent: boolean): void {
    if (depositId <= 0) return;
    this.service
      .retryWhatsApp(depositId, markSent)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: updated => {
          const detail = this.selectedDetail();
          if (detail) {
            this.service.getOrderDetail(detail.sourceType, detail.sourceId).subscribe({
              next: refreshed => this.selectedDetail.set(refreshed),
              error: () => {},
            });
          }
          if (this.activeReceipt()?.depositId === depositId) {
            this.activeReceipt.update(r =>
              r ? { ...r, whatsappStatus: updated.whatsappStatus, whatsappShareUrl: updated.whatsappShareUrl } : r,
            );
          }
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to refresh WhatsApp receipt link.');
        },
      });
  }

  printPage(): void {
    window.print();
  }

  sourceLabel(type: string): string {
    return type === 'CUSTOM_ORDER' ? 'Customized' : 'Non-Customized';
  }

  statusLabel(status: string): string {
    switch (status) {
      case 'PARTIALLY_PAID':
        return 'Partially Paid';
      case 'PAID':
        return 'Paid';
      case 'UNPAID':
        return 'Unpaid';
      case 'VOIDED':
        return 'Voided';
      case 'REFUNDED':
        return 'Refunded';
      case 'CANCELLED':
        return 'Cancelled';
      default:
        return status.replace(/_/g, ' ');
    }
  }

  deliveryLabel(item: { deliveryConfirmed: boolean; deliveryEligible: boolean; paymentStatus: string }): string {
    if (item.paymentStatus === 'CANCELLED' || item.paymentStatus === 'VOIDED' || item.paymentStatus === 'REFUNDED') {
      return 'Closed';
    }
    if (item.deliveryConfirmed) return 'Confirmed';
    return item.deliveryEligible ? 'Eligible — Ready' : 'Hold Until Paid';
  }

  paymentTypeLabel(type: string): string {
    switch (type) {
      case 'FULL_PAYMENT':
        return 'Full / Final Settlement';
      case 'ADVANCE_DEPOSIT':
        return 'Advance / Partial Payment';
      default:
        return type.replace(/_/g, ' ');
    }
  }

  formatLkr(amount: number): string {
    return (
      'Rs. ' +
      (Number(amount) || 0).toLocaleString('en-US', {
        minimumFractionDigits: 2,
        maximumFractionDigits: 2,
      })
    );
  }

  downloadPdf(depositId?: number, fileLabel?: string): void {
    const det = this.selectedDetail();
    if (!det) return;
    this.errorMessage.set('');
    this.service
      .downloadReceiptPdf(det.sourceType, det.sourceId, depositId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: blob => {
          const url = URL.createObjectURL(blob);
          const a = document.createElement('a');
          a.href = url;
          a.download = `${fileLabel || det.orderNumber}-receipt.pdf`;
          a.click();
          URL.revokeObjectURL(url);
        },
        error: err => {
          this.errorMessage.set(err?.error?.message || 'Unable to download receipt PDF.');
        },
      });
  }

  private generateIdempotencyKey(): string {
    return typeof crypto !== 'undefined' && 'randomUUID' in crypto
      ? `fp-${crypto.randomUUID()}`
      : `fp-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`;
  }
}
