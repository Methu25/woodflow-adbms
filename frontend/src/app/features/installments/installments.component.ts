import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, ViewChild, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PermissionsService } from '../../core/auth/permissions.service';
import { CustomOrderPaymentReceipt } from '../custom-quotations/custom-quotations.service';
import { UserFeedbackDialogComponent } from '../users/shared/user-feedback-dialog.component';
import {
  InstallmentsService,
  PaymentAllocationPreview,
  UniversalAgreementDetails,
  UniversalInstallmentCard,
  UniversalInstallmentSummary,
} from './installments.service';

@Component({
  selector: 'app-installments',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, UserFeedbackDialogComponent],
  templateUrl: './installments.component.html',
  styleUrl: './installments.component.scss',
})
export class InstallmentsComponent {
  @ViewChild(UserFeedbackDialogComponent) private feedback!: UserFeedbackDialogComponent;
  private readonly service = inject(InstallmentsService);
  private readonly destroyRef = inject(DestroyRef);
  readonly auth = inject(AuthService);
  readonly permissions = inject(PermissionsService);

  readonly summary = signal<UniversalInstallmentSummary>({
    totalAgreements: 0,
    ongoingAgreements: 0,
    totalOutstandingBalance: 0,
    dueTodayCount: 0,
    dueTodayAmount: 0,
    overdueAgreements: 0,
    overdueAmount: 0,
    completedAgreements: 0,
    cancelledAgreements: 0,
    ongoingCustomAgreements: 0,
    ongoingRetailAgreements: 0,
    overdueCustomAgreements: 0,
    overdueRetailAgreements: 0,
    cancelledCustomAgreements: 0,
    cancelledRetailAgreements: 0,
  });
  readonly agreements = signal<UniversalInstallmentCard[]>([]);
  readonly loading = signal<boolean>(false);

  // Filters & quick views
  readonly sourceFilter = signal<string>('ALL');
  readonly statusFilter = signal<string>('NON_CANCELLED');
  readonly planFilter = signal<number | null>(null);
  readonly searchQuery = signal<string>('');
  readonly activeQuickView = signal<string>('ALL');

  // Detail & Receipt state
  readonly selectedAgreement = signal<UniversalAgreementDetails | null>(null);
  readonly detailLoading = signal<boolean>(false);
  readonly activeReceipt = signal<CustomOrderPaymentReceipt | null>(null);
  readonly showReceiptModal = signal<boolean>(false);
  readonly whatsappBusy = signal<boolean>(false);

  // Record Payment state (with live allocation preview)
  readonly payQuickMode = signal<'NEXT' | 'FULL' | 'CUSTOM'>('NEXT');
  readonly payAmount = signal<number>(0);
  readonly payMethod = signal<'CASH' | 'CARD' | 'BANK_TRANSFER'>('CASH');
  readonly payReference = signal<string>('');
  readonly payConfirmed = signal<boolean>(false);
  readonly payProofFile = signal<File | null>(null);
  readonly payProofPreview = signal<string | null>(null);
  readonly payIdempotencyKey = signal<string>('');
  readonly paySubmitting = signal<boolean>(false);
  readonly allocationPreview = signal<PaymentAllocationPreview | null>(null);
  readonly previewLoading = signal<boolean>(false);

  // Edit Agreement modal
  readonly showEditModal = signal<boolean>(false);
  readonly editGuarantorName = signal<string>('');
  readonly editGuarantorPhone = signal<string>('');
  readonly editGuarantorNic = signal<string>('');
  readonly editGuarantorAddress = signal<string>('');
  readonly editGuaranteeNotes = signal<string>('');
  readonly editCollectionOption = signal<string>('KEEP_IN_SHOP');
  readonly editChargeType = signal<string>('PERCENT');
  readonly editChargeValue = signal<number>(0);
  readonly editCompletionDiscount = signal<number>(0);
  readonly editFutureDates = signal<string[]>([]);
  readonly editAdjustmentReason = signal<string>('');
  readonly editSaving = signal<boolean>(false);

  // Cancel Agreement modal (Owner-only hard confirmation)
  readonly showCancelModal = signal<boolean>(false);
  readonly cancelReason = signal<string>('');
  readonly cancelAckChecked = signal<boolean>(false);
  readonly cancelConfirmText = signal<string>('');
  readonly cancelSaving = signal<boolean>(false);

  readonly canSubmitHardCancel = computed(
    () =>
      this.isOwner() &&
      this.cancelReason().trim().length >= 10 &&
      this.cancelAckChecked() &&
      this.cancelConfirmText().trim().toUpperCase() === 'CANCEL',
  );

  readonly isOwner = computed(() => this.auth.user()?.role === 'OWNER');
  readonly canCollectSelected = computed(() => {
    const ag = this.selectedAgreement();
    if (!ag || ag.agreementStatus !== 'ACTIVE') return false;
    return this.isOwner() || this.permissions.has('installments.create');
  });
  readonly canEditSelected = computed(() => {
    const ag = this.selectedAgreement();
    return !!ag && ag.agreementStatus === 'ACTIVE' && this.isOwner();
  });

  readonly editFinancialChanged = computed(() => {
    const ag = this.selectedAgreement();
    if (!ag) return false;
    return (
      this.editCollectionOption() !== ag.collectionOption ||
      this.editChargeType() !== ag.chargeType ||
      this.round2(this.num(this.editChargeValue())) !== this.round2(ag.chargeValue) ||
      this.round2(this.num(this.editCompletionDiscount())) !== this.round2(ag.completionDiscountPercent)
    );
  });

  readonly editPreviewFinalTotal = computed(() => {
    const ag = this.selectedAgreement();
    if (!ag) return 0;
    const orig = ag.originalAgreedPrice;
    const cval = Math.max(0, this.num(this.editChargeValue()));
    const charge = this.editChargeType() === 'FIXED' ? this.round2(cval) : this.round2((orig * cval) / 100);
    return this.round2(orig + charge);
  });

  constructor() {
    this.permissions.refresh().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ error: () => {} });
    this.loadWorkspace();
  }

  loadWorkspace(): void {
    this.loading.set(true);
    this.service
      .getWorkspace({
        sourceType: this.sourceFilter(),
        status: this.statusFilter(),
        planCount: this.planFilter(),
        search: this.searchQuery(),
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: data => {
          this.summary.set(data.summary);
          this.agreements.set(data.agreements);
        },
        error: err => this.showError('Could Not Load Installments', this.extractError(err, 'Unable to load installment workspace.')),
      });
  }

  applyQuickView(view: string): void {
    this.activeQuickView.set(view);
    this.planFilter.set(null);
    switch (view) {
      case 'ONGOING_CUSTOM':
        this.sourceFilter.set('CUSTOM_ORDER');
        this.statusFilter.set('ONGOING');
        break;
      case 'ONGOING_RETAIL':
        this.sourceFilter.set('RETAIL_ORDER');
        this.statusFilter.set('ONGOING');
        break;
      case 'OVERDUE_CUSTOM':
        this.sourceFilter.set('CUSTOM_ORDER');
        this.statusFilter.set('OVERDUE');
        break;
      case 'OVERDUE_RETAIL':
        this.sourceFilter.set('RETAIL_ORDER');
        this.statusFilter.set('OVERDUE');
        break;
      case 'COMPLETED_ALL':
        this.sourceFilter.set('ALL');
        this.statusFilter.set('COMPLETED');
        break;
      case 'CANCELLED_CUSTOM':
        this.sourceFilter.set('CUSTOM_ORDER');
        this.statusFilter.set('CANCELLED');
        break;
      case 'CANCELLED_RETAIL':
        this.sourceFilter.set('RETAIL_ORDER');
        this.statusFilter.set('CANCELLED');
        break;
      default:
        this.sourceFilter.set('ALL');
        this.statusFilter.set('NON_CANCELLED');
        break;
    }
    this.selectedAgreement.set(null);
    this.loadWorkspace();
  }

  selectSummaryCard(status: string): void {
    this.activeQuickView.set('');
    this.sourceFilter.set('ALL');
    this.statusFilter.set(status);
    this.selectedAgreement.set(null);
    this.loadWorkspace();
  }

  openAgreement(agreementId: number): void {
    this.detailLoading.set(true);
    this.service
      .getAgreement(agreementId)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.detailLoading.set(false)),
      )
      .subscribe({
        next: ag => {
          this.selectedAgreement.set(ag);
          this.preparePaymentForm(ag);
          window.scrollTo({ top: 0, behavior: 'smooth' });
        },
        error: err => this.showError('Could Not Open Agreement', this.extractError(err, 'Unable to load agreement details.')),
      });
  }

  closeDetails(): void {
    this.clearPayProof();
    this.selectedAgreement.set(null);
    this.allocationPreview.set(null);
    this.loadWorkspace();
  }

  private preparePaymentForm(ag: UniversalAgreementDetails): void {
    const nextItem = ag.schedule.find(s => s.itemStatus !== 'PAID');
    const suggested = nextItem
      ? Math.min(nextItem.remainingAmount, ag.finalAmountDueAfterDiscount)
      : ag.finalAmountDueAfterDiscount;
    this.payQuickMode.set(suggested === ag.finalAmountDueAfterDiscount ? 'FULL' : 'NEXT');
    this.payAmount.set(this.round2(suggested));
    this.payMethod.set('CASH');
    this.payReference.set('');
    this.payConfirmed.set(false);
    this.clearPayProof();
    this.payIdempotencyKey.set(this.generateIdempotencyKey(ag.agreementId));
    this.allocationPreview.set(null);
    if (ag.agreementStatus === 'ACTIVE' && suggested > 0) {
      this.refreshAllocationPreview();
    }
  }

  setPayToNextScheduled(): void {
    const ag = this.selectedAgreement();
    if (!ag) return;
    const nextItem = ag.schedule.find(s => s.itemStatus !== 'PAID');
    const amt = nextItem ? Math.min(nextItem.remainingAmount, ag.finalAmountDueAfterDiscount) : ag.finalAmountDueAfterDiscount;
    this.payQuickMode.set('NEXT');
    this.payAmount.set(this.round2(amt));
    this.refreshAllocationPreview();
  }

  setPayToFullSettlement(): void {
    const ag = this.selectedAgreement();
    if (!ag) return;
    this.payQuickMode.set('FULL');
    this.payAmount.set(this.round2(ag.finalAmountDueAfterDiscount));
    this.refreshAllocationPreview();
  }

  onPayAmountInput(val: number): void {
    const amt = this.round2(this.num(val));
    this.payAmount.set(amt);
    const ag = this.selectedAgreement();
    if (ag) {
      const nextItem = ag.schedule.find(s => s.itemStatus !== 'PAID');
      const nextAmt = nextItem ? this.round2(Math.min(nextItem.remainingAmount, ag.finalAmountDueAfterDiscount)) : this.round2(ag.finalAmountDueAfterDiscount);
      if (amt === this.round2(ag.finalAmountDueAfterDiscount)) {
        this.payQuickMode.set('FULL');
      } else if (amt === nextAmt) {
        this.payQuickMode.set('NEXT');
      } else {
        this.payQuickMode.set('CUSTOM');
      }
    }
    this.refreshAllocationPreview();
  }

  refreshAllocationPreview(): void {
    const ag = this.selectedAgreement();
    const amt = this.round2(this.num(this.payAmount()));
    if (!ag || ag.agreementStatus !== 'ACTIVE' || amt <= 0 || amt > ag.finalAmountDueAfterDiscount) {
      this.allocationPreview.set(null);
      return;
    }
    this.previewLoading.set(true);
    this.service
      .previewAllocation(ag.agreementId, amt)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.previewLoading.set(false)),
      )
      .subscribe({
        next: prev => this.allocationPreview.set(prev),
        error: () => this.allocationPreview.set(null),
      });
  }

  onPayProofSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    if (!file) return;
    const allowed = ['image/png', 'image/jpeg', 'image/webp'];
    if (!allowed.includes(file.type)) {
      this.showError('Unsupported Image', 'Only PNG, JPG, and WEBP receipt images are allowed.');
      input.value = '';
      return;
    }
    if (file.size > 5 * 1024 * 1024) {
      this.showError('File Too Large', 'Receipt image must be 5 MB or smaller.');
      input.value = '';
      return;
    }
    this.clearPayProof();
    this.payProofFile.set(file);
    this.payProofPreview.set(URL.createObjectURL(file));
  }

  submitPayment(): void {
    if (this.paySubmitting()) return;
    const ag = this.selectedAgreement();
    if (!ag || ag.agreementStatus !== 'ACTIVE') return;
    const amt = this.round2(this.num(this.payAmount()));
    if (amt <= 0 || amt > ag.finalAmountDueAfterDiscount) {
      this.showError('Invalid Amount', `Enter an amount between Rs. 0.01 and ${this.formatLkr(ag.finalAmountDueAfterDiscount)}.`);
      return;
    }
    if (!this.payConfirmed()) {
      this.showError('Confirmation Required', 'Confirm that Wimalasiri Furniture has received the payment.');
      return;
    }
    if (this.payMethod() === 'BANK_TRANSFER' && !this.payProofFile()) {
      this.showError('Bank Receipt Required', 'Bank transfer requires an uploaded bank receipt image.');
      return;
    }

    this.paySubmitting.set(true);
    this.service
      .recordPayment(ag.agreementId, {
        amountPaid: amt,
        paymentMethod: this.payMethod(),
        paymentReceivedConfirmed: this.payConfirmed(),
        referenceNumber: this.payReference().trim() || null,
        idempotencyKey: this.payIdempotencyKey(),
        receiptFile: this.payProofFile(),
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.paySubmitting.set(false)),
      )
      .subscribe({
        next: conf => {
          this.selectedAgreement.set(conf.agreement as UniversalAgreementDetails);
          this.activeReceipt.set(conf.receipt);
          this.showReceiptModal.set(true);
          this.preparePaymentForm(conf.agreement as UniversalAgreementDetails);
          this.loadWorkspace();
        },
        error: err => this.showError('Payment Failed', this.extractError(err, 'Unable to record installment payment.')),
      });
  }

  openEditModal(): void {
    const ag = this.selectedAgreement();
    if (!ag || ag.agreementStatus !== 'ACTIVE') return;
    this.editGuarantorName.set(ag.guarantorName);
    this.editGuarantorPhone.set(ag.guarantorPhone);
    this.editGuarantorNic.set(ag.guarantorNic);
    this.editGuarantorAddress.set(ag.guarantorAddress);
    this.editGuaranteeNotes.set(ag.guaranteeNotes ?? '');
    this.editCollectionOption.set(ag.collectionOption);
    this.editChargeType.set(ag.chargeType);
    this.editChargeValue.set(ag.chargeValue);
    this.editCompletionDiscount.set(ag.completionDiscountPercent);
    this.editFutureDates.set(ag.schedule.filter(s => s.itemStatus !== 'PAID').map(s => s.dueDate));
    this.editAdjustmentReason.set('');
    this.showEditModal.set(true);
  }

  updateEditDate(index: number, value: string): void {
    this.editFutureDates.update(list => {
      const next = [...list];
      next[index] = value;
      return next;
    });
  }

  saveEdit(): void {
    const ag = this.selectedAgreement();
    if (!ag || this.editSaving()) return;
    if (this.editFinancialChanged() && !this.editAdjustmentReason().trim()) {
      this.showError('Reason Required', 'Please enter a reason for this financial adjustment.');
      return;
    }

    this.editSaving.set(true);
    this.service
      .editAgreement(ag.agreementId, {
        guarantorName: this.editGuarantorName().trim(),
        guarantorPhone: this.editGuarantorPhone().trim(),
        guarantorNic: this.editGuarantorNic().trim(),
        guarantorAddress: this.editGuarantorAddress().trim(),
        guaranteeNotes: this.editGuaranteeNotes().trim() || null,
        collectionOption: this.isOwner() ? this.editCollectionOption() : ag.collectionOption,
        chargeType: this.isOwner() ? this.editChargeType() : ag.chargeType,
        chargeValue: this.isOwner() ? this.num(this.editChargeValue()) : ag.chargeValue,
        completionDiscountPercent: this.isOwner() ? this.num(this.editCompletionDiscount()) : ag.completionDiscountPercent,
        futureDueDates: this.editFutureDates().length ? this.editFutureDates() : null,
        adjustmentReason: this.editAdjustmentReason().trim() || null,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.editSaving.set(false)),
      )
      .subscribe({
        next: updated => {
          this.selectedAgreement.set(updated);
          this.showEditModal.set(false);
          this.preparePaymentForm(updated);
          this.loadWorkspace();
          void this.feedback.notify({
            title: 'Agreement Updated',
            message: `Installment agreement ${updated.agreementNumber} has been updated. Posted payments and receipts remain unchanged.`,
          }, 'success');
        },
        error: err => this.showError('Update Failed', this.extractError(err, 'Unable to update agreement.')),
      });
  }

  openCancelModal(): void {
    if (!this.isOwner()) return;
    this.cancelReason.set('');
    this.cancelAckChecked.set(false);
    this.cancelConfirmText.set('');
    this.showCancelModal.set(true);
  }

  confirmCancelAgreement(): void {
    const ag = this.selectedAgreement();
    if (!ag || this.cancelSaving() || !this.canSubmitHardCancel()) return;

    this.cancelSaving.set(true);
    this.service
      .cancelAgreement(ag.agreementId, this.cancelReason().trim())
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.cancelSaving.set(false)),
      )
      .subscribe({
        next: updated => {
          this.selectedAgreement.set(updated);
          this.showCancelModal.set(false);
          this.loadWorkspace();
          void this.feedback.notify({
            title: 'Agreement Cancelled',
            message: `Agreement ${updated.agreementNumber} has been cancelled. All payment history, receipts, and audit records are preserved.`,
            detail: updated.requiresRefundReview
              ? 'Payments were previously received — flagged for authorized refund review.'
              : undefined,
          }, 'success');
        },
        error: err => this.showError('Cancellation Failed', this.extractError(err, 'Unable to cancel agreement.')),
      });
  }

  async confirmDelivery(): Promise<void> {
    const ag = this.selectedAgreement();
    if (!ag || !ag.deliveryEligible || ag.deliveryConfirmed) return;
    const ok = await this.feedback.confirm({
      title: 'Confirm Collection / Delivery?',
      message: `Confirm furniture collection or delivery for ${ag.agreementNumber} (${ag.customerName})?`,
      confirmLabel: 'Confirm Delivery',
      cancelLabel: 'Cancel',
    });
    if (!ok) return;

    this.service
      .confirmDelivery(ag.agreementId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: updated => {
          this.selectedAgreement.set(updated);
          this.loadWorkspace();
          void this.feedback.notify({
            title: 'Delivery Confirmed',
            message: `Collection / delivery confirmed for ${updated.agreementNumber}.`,
          }, 'success');
        },
        error: err => this.showError('Could Not Confirm Delivery', this.extractError(err, 'Unable to confirm delivery.')),
      });
  }

  openReceipt(receipt: CustomOrderPaymentReceipt): void {
    this.activeReceipt.set(receipt);
    this.showReceiptModal.set(true);
  }

  sendWhatsApp(receipt: CustomOrderPaymentReceipt): void {
    if (!receipt.whatsappShareUrl) {
      this.retryWhatsApp(receipt);
      return;
    }
    window.open(receipt.whatsappShareUrl, '_blank', 'noopener,noreferrer');
    this.whatsappBusy.set(true);
    this.service
      .retryWhatsApp(receipt.depositId, true)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.whatsappBusy.set(false)),
      )
      .subscribe({
        next: updated => {
          this.activeReceipt.set(updated);
          const ag = this.selectedAgreement();
          if (ag) this.openAgreement(ag.agreementId);
        },
        error: () => {},
      });
  }

  retryWhatsApp(receipt: CustomOrderPaymentReceipt): void {
    this.whatsappBusy.set(true);
    this.service
      .retryWhatsApp(receipt.depositId, false)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.whatsappBusy.set(false)),
      )
      .subscribe({
        next: updated => {
          this.activeReceipt.set(updated);
          void this.feedback.notify({
            title: 'WhatsApp Status Checked',
            message: updated.whatsappNotice || `WhatsApp status: ${updated.whatsappStatus}`,
          }, updated.whatsappStatus === 'FAILED' ? 'error' : 'success');
        },
        error: () => this.showError('WhatsApp Retry Failed', 'Your payment remains confirmed. Please try again or print the receipt.'),
      });
  }

  printReceipt(): void {
    window.print();
  }

  sourceLabel(type: string): string {
    return type === 'RETAIL_ORDER' ? 'Non-Customized' : 'Customized';
  }

  methodLabel(m: string): string {
    if (m === 'BANK_TRANSFER') return 'Bank Transfer';
    if (m === 'CARD') return 'Card';
    return 'Cash';
  }

  scheduleStatusLabel(st: string): string {
    switch (st) {
      case 'OVERDUE_PARTIAL': return 'Overdue · Partially Paid';
      case 'PARTIALLY_PAID': return 'Partially Paid';
      case 'OVERDUE': return 'Overdue';
      case 'DUE': return 'Due Today';
      case 'PAID': return 'Paid';
      default: return 'Upcoming';
    }
  }

  formatLkr(amount: number | null | undefined): string {
    if (amount === null || amount === undefined || Number.isNaN(amount)) return '—';
    return `Rs. ${amount.toLocaleString('en-LK', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
  }

  private clearPayProof(): void {
    const prev = this.payProofPreview();
    if (prev) URL.revokeObjectURL(prev);
    this.payProofFile.set(null);
    this.payProofPreview.set(null);
  }

  private generateIdempotencyKey(agreementId: number): string {
    if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
      return `wf-uinst-${agreementId}-${crypto.randomUUID()}`;
    }
    return `wf-uinst-${agreementId}-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`;
  }

  private showError(title: string, message: string): void {
    if (this.feedback) void this.feedback.notify({ title, message }, 'error');
  }

  private num(v: number | string | null | undefined): number {
    const n = Number(v);
    return Number.isFinite(n) ? n : 0;
  }

  private round2(v: number): number {
    return Math.round((v + Number.EPSILON) * 100) / 100;
  }

  private extractError(err: unknown, fallback: string): string {
    if (err instanceof HttpErrorResponse) {
      const apiMsg = typeof err.error === 'string' ? err.error : err.error?.message;
      if (apiMsg) return `${apiMsg} (HTTP ${err.status})`;
      return `${fallback} (HTTP ${err.status})`;
    }
    return fallback;
  }
}
