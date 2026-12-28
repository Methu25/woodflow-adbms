import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, ViewChild, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PermissionsService } from '../../core/auth/permissions.service';
import { UserFeedbackDialogComponent } from '../users/shared/user-feedback-dialog.component';
import {
  CustomQuotation,
  CustomQuotationsService,
  QuotationDiscountSettings,
  QuotationSummaryCounts,
  SaveCustomQuotationRequest,
} from './custom-quotations.service';

@Component({
  selector: 'app-custom-quotations',
  standalone: true,
  imports: [CommonModule, FormsModule, UserFeedbackDialogComponent],
  templateUrl: './custom-quotations.component.html',
  styleUrl: './custom-quotations.component.scss',
})
export class CustomQuotationsComponent {
  @ViewChild(UserFeedbackDialogComponent) private feedback!: UserFeedbackDialogComponent;
  private readonly service = inject(CustomQuotationsService);
  private readonly destroyRef = inject(DestroyRef);
  readonly auth = inject(AuthService);
  readonly permissions = inject(PermissionsService);

  readonly statusFilters = ['ALL', 'DRAFT', 'PRICE_AGREED', 'CONVERTED', 'CANCELLED'] as const;

  readonly quotations = signal<CustomQuotation[]>([]);
  readonly summary = signal<QuotationSummaryCounts>({
    monthlyConfirmedOrdersCount: 0,
    draftCount: 0,
    priceAgreedCount: 0,
    convertedCount: 0,
    cancelledCount: 0,
  });
  readonly categories = signal<string[]>(['Almari', 'Dining Table and Chairs', 'Wooden Chair Settee', 'Chairs', 'Other']);
  readonly timberTypes = signal<string[]>(['Teak', 'Mahogany', 'Nadun', 'Buruta', 'Other']);
  readonly discountSettings = signal<QuotationDiscountSettings>({
    defaultProfitPercent: 20,
    defaultDiscountPercent: 5,
    assistantMaxDeltaPercent: 3,
    assistantMinDiscountPercent: 2,
    assistantMaxDiscountPercent: 8,
    updatedAt: '',
  });

  readonly selectedStatus = signal<string>('ALL');
  readonly searchQuery = signal<string>('');
  readonly loading = signal<boolean>(false);
  readonly saving = signal<boolean>(false);
  readonly errorMessage = signal<string>('');
  readonly successMessage = signal<string>('');

  // View state: list vs editor/detail drawer
  readonly showEditor = signal<boolean>(false);
  readonly editingId = signal<number | null>(null);
  readonly isEditMode = signal<boolean>(false);
  readonly selectedQuotation = signal<CustomQuotation | null>(null);

  // Owner pricing & discount policy modal
  readonly showDiscountModal = signal<boolean>(false);
  readonly policyDefaultProfit = signal<number>(20);
  readonly policyDefaultDiscount = signal<number>(5);
  readonly policyAssistantDelta = signal<number>(3);

  // Form fields (typed customer inputs — no dropdown)
  readonly customerName = signal<string>('');
  readonly primaryPhone = signal<string>('');
  readonly secondaryPhone = signal<string>('');
  readonly whatsappNumber = signal<string>('');
  readonly deliveryAddress = signal<string>('');
  readonly customerNotes = signal<string>('');
  readonly furnitureCategory = signal<string>('Almari');
  readonly timberType = signal<string>('Teak');
  readonly furnitureDescription = signal<string>('');
  readonly quantity = signal<number>(1);
  readonly dimensionsSpec = signal<string>('');
  readonly designNotes = signal<string>('');

  readonly rawMoratuwaCost = signal<number>(0);
  readonly deliveryCost = signal<number>(0);
  readonly finishingCost = signal<number>(0);
  readonly otherCosts = signal<number>(0);
  readonly profitPercent = signal<number>(20);
  readonly taxPercent = signal<number>(0);
  readonly discountPercent = signal<number>(5);
  readonly agreedPrice = signal<number | null>(null);

  // Sketch upload state
  readonly pendingSketchFile = signal<File | null>(null);
  readonly pendingSketchPreview = signal<string | null>(null);
  readonly existingSketchUrl = signal<string | null>(null);
  readonly existingSketchName = signal<string | null>(null);

  readonly isOwner = computed(() => this.auth.user()?.role === 'OWNER');
  readonly isConverted = computed(() => this.selectedQuotation()?.quotationStatus === 'CONVERTED');
  readonly isReadOnly = computed(
    () => this.isConverted() || (this.editingId() !== null && !this.isEditMode()),
  );

  readonly monthlyOrdersCount = computed(() => this.summary().monthlyConfirmedOrdersCount);
  readonly draftCount = computed(() => this.summary().draftCount);
  readonly agreedCount = computed(() => this.summary().priceAgreedCount);
  readonly convertedCount = computed(() => this.summary().convertedCount);
  readonly cancelledCount = computed(() => this.summary().cancelledCount);

  readonly allowedMinDiscount = computed(() =>
    this.isOwner() ? 0 : this.discountSettings().assistantMinDiscountPercent,
  );
  readonly allowedMaxDiscount = computed(() =>
    this.isOwner() ? 50 : this.discountSettings().assistantMaxDiscountPercent,
  );

  // Live Pricing Formula (matches PostgreSQL fn_calculate_quotation_pricing):
  // 1. Unit cost = raw + delivery + finishing + other; Total cost = unit cost * quantity
  // 2. Profit = markup on total cost
  // 3. Tax (%) applied first on price after profit
  // 4. Discount (%) applied on taxed price
  readonly effectiveQuantity = computed(() => Math.max(1, Math.floor(this.num(this.quantity()))));
  readonly unitEstimatedCost = computed(() =>
    this.round2(
      Math.max(0, this.num(this.rawMoratuwaCost())) +
        Math.max(0, this.num(this.deliveryCost())) +
        Math.max(0, this.num(this.finishingCost())) +
        Math.max(0, this.num(this.otherCosts())),
    ),
  );
  readonly totalEstimatedCost = computed(() =>
    this.round2(this.unitEstimatedCost() * this.effectiveQuantity()),
  );
  readonly priceAfterProfit = computed(() =>
    this.round2(this.totalEstimatedCost() * (1 + Math.max(0, this.num(this.profitPercent())) / 100)),
  );
  readonly taxAmount = computed(() =>
    this.round2(this.priceAfterProfit() * (Math.max(0, this.num(this.taxPercent())) / 100)),
  );
  readonly priceAfterTax = computed(() => this.round2(this.priceAfterProfit() + this.taxAmount()));
  readonly discountAmount = computed(() =>
    this.round2(this.priceAfterTax() * (Math.max(0, this.num(this.discountPercent())) / 100)),
  );
  readonly suggestedSellingPrice = computed(() =>
    this.round2(this.priceAfterTax() - this.discountAmount()),
  );
  readonly previewMinDeposit = computed(() => {
    const base = this.agreedPrice() && this.agreedPrice()! > 0 ? this.agreedPrice()! : this.suggestedSellingPrice();
    return this.round2(base / 3);
  });
  readonly discountRangeError = computed(() => {
    const val = this.num(this.discountPercent());
    const min = this.allowedMinDiscount();
    const max = this.allowedMaxDiscount();
    if (val < min || val > max) {
      return `Discount must be between ${min}% and ${max}%.`;
    }
    return '';
  });

  constructor() {
    this.permissions.refresh().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ error: () => {} });
    this.loadWorkspace();
  }

  loadWorkspace(): void {
    this.loading.set(true);
    this.errorMessage.set('');
    this.service
      .getWorkspace(this.selectedStatus(), this.searchQuery())
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: ctx => {
          this.quotations.set(ctx.quotations);
          if (ctx.summary) this.summary.set(ctx.summary);
          this.discountSettings.set(ctx.discountSettings);
          this.policyDefaultProfit.set(ctx.discountSettings.defaultProfitPercent);
          this.policyDefaultDiscount.set(ctx.discountSettings.defaultDiscountPercent);
          this.policyAssistantDelta.set(ctx.discountSettings.assistantMaxDeltaPercent);
          if (ctx.categories.length) this.categories.set(ctx.categories);
          if (ctx.timberTypes.length) this.timberTypes.set(ctx.timberTypes);
        },
        error: err => this.showError('Could Not Load Custom Orders', this.extractError(err, 'Unable to load custom orders.')),
      });
  }

  setStatusFilter(status: string): void {
    this.selectedStatus.set(status);
    this.loadWorkspace();
  }

  selectKpiCard(status: string): void {
    if (this.showEditor()) {
      this.closeEditor();
    }
    this.setStatusFilter(status);
  }

  openNewQuotation(): void {
    this.clearMessages();
    this.editingId.set(null);
    this.isEditMode.set(true);
    this.selectedQuotation.set(null);
    this.customerName.set('');
    this.primaryPhone.set('');
    this.secondaryPhone.set('');
    this.whatsappNumber.set('');
    this.deliveryAddress.set('');
    this.customerNotes.set('');
    this.furnitureCategory.set(this.categories()[0] ?? 'Almari');
    this.timberType.set(this.timberTypes()[0] ?? 'Teak');
    this.furnitureDescription.set('');
    this.quantity.set(1);
    this.dimensionsSpec.set('');
    this.designNotes.set('');
    this.rawMoratuwaCost.set(0);
    this.deliveryCost.set(0);
    this.finishingCost.set(0);
    this.otherCosts.set(0);
    this.profitPercent.set(this.discountSettings().defaultProfitPercent);
    this.taxPercent.set(0);
    this.discountPercent.set(this.discountSettings().defaultDiscountPercent);
    this.agreedPrice.set(null);
    this.clearPendingSketch();
    this.existingSketchUrl.set(null);
    this.existingSketchName.set(null);
    this.showEditor.set(true);
  }

  openQuotation(item: CustomQuotation): void {
    this.clearMessages();
    this.editingId.set(item.quotationId);
    this.isEditMode.set(false);
    this.selectedQuotation.set(item);
    this.customerName.set(item.customerName);
    this.primaryPhone.set(item.primaryPhone);
    this.secondaryPhone.set(item.secondaryPhone ?? '');
    this.whatsappNumber.set(item.whatsappNumber ?? '');
    this.deliveryAddress.set(item.deliveryAddress ?? '');
    this.customerNotes.set(item.customerNotes ?? '');
    this.furnitureCategory.set(item.furnitureCategory);
    this.timberType.set(item.timberType);
    this.furnitureDescription.set(item.furnitureDescription);
    this.quantity.set(item.quantity);
    this.dimensionsSpec.set(item.dimensionsSpec ?? '');
    this.designNotes.set(item.designNotes ?? '');
    this.rawMoratuwaCost.set(item.pricing.rawMoratuwaCost);
    this.deliveryCost.set(item.pricing.deliveryCost);
    this.finishingCost.set(item.pricing.finishingCost);
    this.otherCosts.set(item.pricing.otherCosts);
    this.profitPercent.set(
      this.isOwner() ? item.pricing.profitPercent : this.discountSettings().defaultProfitPercent,
    );
    this.taxPercent.set(item.pricing.taxPercent);
    this.discountPercent.set(item.pricing.discountPercent);
    this.agreedPrice.set(item.pricing.agreedPrice);
    this.clearPendingSketch();
    this.existingSketchUrl.set(item.sketchUrl);
    this.existingSketchName.set(item.sketchFileName);
    this.showEditor.set(true);
  }

  openQuotationForEdit(item: CustomQuotation, event: Event): void {
    event.stopPropagation();
    this.openQuotation(item);
    if (this.isOwner() && item.quotationStatus !== 'CONVERTED') {
      this.isEditMode.set(true);
    }
  }

  enterEditMode(): void {
    if (!this.isOwner() || this.isConverted()) return;
    this.clearMessages();
    this.isEditMode.set(true);
  }

  cancelEdit(): void {
    const current = this.selectedQuotation();
    if (current) {
      this.openQuotation(current);
    } else {
      this.closeEditor();
    }
  }

  closeEditor(): void {
    this.clearPendingSketch();
    this.isEditMode.set(false);
    this.showEditor.set(false);
  }

  applySuggestedAsAgreed(): void {
    this.agreedPrice.set(this.suggestedSellingPrice());
  }

  onSketchSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    if (!file) return;

    const allowed = ['image/png', 'image/jpeg', 'image/webp'];
    if (!allowed.includes(file.type)) {
      this.showError('Unsupported Sketch Format', 'Only PNG, JPG, and WEBP sketch images are supported.');
      input.value = '';
      return;
    }
    if (file.size > 5 * 1024 * 1024) {
      this.showError('Sketch File Too Large', 'Sketch image must be 5 MB or smaller.');
      input.value = '';
      return;
    }

    this.errorMessage.set('');
    this.clearPendingSketch();
    this.pendingSketchFile.set(file);
    this.pendingSketchPreview.set(URL.createObjectURL(file));
  }

  saveQuotation(targetStatus: 'DRAFT' | 'PRICE_AGREED' | 'CANCELLED'): void {
    this.clearMessages();

    const name = this.customerName().trim();
    const phone = this.primaryPhone().trim();
    if (name.length < 2) {
      this.showError('Customer Name Required', "Please type the customer's full name (at least 2 characters).");
      return;
    }
    if (phone.length < 7) {
      this.showError('Phone Number Required', 'Please enter a valid primary phone number (at least 7 characters).');
      return;
    }
    if (this.furnitureDescription().trim().length < 3) {
      this.showError('Description Required', 'Please enter a furniture description (at least 3 characters).');
      return;
    }
    if (this.discountRangeError()) {
      this.showError('Discount Out of Range', this.discountRangeError());
      return;
    }
    if (targetStatus === 'PRICE_AGREED' && (!this.agreedPrice() || this.agreedPrice()! <= 0)) {
      this.showError('Agreed Price Required', 'Please enter the final agreed price before saving with an agreed price.');
      return;
    }

    const effectiveProfit = this.isOwner()
      ? this.num(this.profitPercent())
      : this.discountSettings().defaultProfitPercent;

    const payload: SaveCustomQuotationRequest = {
      customerName: name,
      primaryPhone: phone,
      secondaryPhone: this.secondaryPhone().trim() || null,
      whatsappNumber: this.whatsappNumber().trim() || phone,
      deliveryAddress: this.deliveryAddress().trim() || null,
      customerNotes: this.customerNotes().trim() || null,
      furnitureCategory: this.furnitureCategory(),
      timberType: this.timberType(),
      furnitureDescription: this.furnitureDescription().trim(),
      quantity: Math.max(1, Math.floor(this.num(this.quantity()))),
      dimensionsSpec: this.dimensionsSpec().trim() || null,
      designNotes: this.designNotes().trim() || null,
      rawMoratuwaCost: this.num(this.rawMoratuwaCost()),
      deliveryCost: this.num(this.deliveryCost()),
      finishingCost: this.num(this.finishingCost()),
      otherCosts: this.num(this.otherCosts()),
      profitPercent: effectiveProfit,
      taxPercent: this.num(this.taxPercent()),
      discountPercent: this.num(this.discountPercent()),
      agreedPrice: this.agreedPrice() && this.agreedPrice()! > 0 ? this.num(this.agreedPrice()!) : null,
      quotationStatus: targetStatus,
    };

    const id = this.editingId();
    const request$ = id ? this.service.update(id, payload) : this.service.create(payload);

    this.saving.set(true);
    request$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: saved => {
          const file = this.pendingSketchFile();
          if (file) {
            this.service
              .uploadSketch(saved.quotationId, file)
              .pipe(
                takeUntilDestroyed(this.destroyRef),
                finalize(() => this.saving.set(false)),
              )
              .subscribe({
                next: withSketch => {
                  this.afterSave(
                    withSketch,
                    id ? 'Custom Order Updated' : 'Custom Order Saved',
                    id
                      ? `Custom order ${withSketch.quotationNumber} and its sketch have been updated.`
                      : `Custom order ${withSketch.quotationNumber} has been saved with the attached sketch.`,
                  );
                },
                error: err => {
                  this.afterSave(
                    saved,
                    'Custom Order Saved',
                    `Custom order ${saved.quotationNumber} was saved, but the sketch could not be uploaded: ${this.extractError(err, 'Sketch upload failed.')}`,
                  );
                },
              });
          } else {
            this.saving.set(false);
            const title = id
              ? 'Custom Order Updated'
              : targetStatus === 'PRICE_AGREED'
                ? 'Custom Order Saved with Agreed Price'
                : 'Custom Order Draft Saved';
            const msg = id
              ? `Custom order ${saved.quotationNumber} for ${saved.customerName} has been updated.`
              : `Custom order ${saved.quotationNumber} for ${saved.customerName} has been saved.`;
            this.afterSave(saved, title, msg);
          }
        },
        error: err => {
          this.saving.set(false);
          this.showError('Could Not Save Custom Order', this.extractError(err, 'Could not save custom order.'));
        },
      });
  }

  async cancelCurrentOrder(): Promise<void> {
    const current = this.selectedQuotation();
    if (!current || !this.isOwner() || current.quotationStatus === 'CONVERTED' || current.quotationStatus === 'CANCELLED') {
      return;
    }
    const confirmed = await this.feedback.confirm({
      title: 'Cancel This Custom Order?',
      message: `Mark custom order ${current.quotationNumber} for ${current.customerName} as Cancelled?`,
      detail: 'Cancelled orders stay visible under Cancelled Orders and are automatically deleted after 7 days.',
      tone: 'warning',
      confirmLabel: 'Mark as Cancelled',
      cancelLabel: 'Keep Order',
    });
    if (!confirmed) return;
    this.saveQuotation('CANCELLED');
  }

  async deleteCurrentDraft(): Promise<void> {
    const current = this.selectedQuotation();
    if (!current || current.quotationStatus !== 'DRAFT') return;
    const confirmed = await this.feedback.confirm({
      title: 'Delete Draft Custom Order?',
      message: `Remove draft ${current.quotationNumber} for ${current.customerName}?`,
      detail: 'This permanently removes the draft and cannot be undone.',
      tone: 'danger',
      confirmLabel: 'Delete Draft',
      cancelLabel: 'Keep Draft',
    });
    if (!confirmed) return;

    this.clearMessages();
    this.saving.set(true);
    this.service
      .deleteDraft(current.quotationId)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: () => {
          this.closeEditor();
          this.loadWorkspace();
          void this.feedback.notify({
            title: 'Draft Deleted',
            message: `Draft custom order ${current.quotationNumber} has been removed.`,
          }, 'success');
        },
        error: err => this.showError('Could Not Delete Draft', this.extractError(err, 'Could not delete draft.')),
      });
  }

  saveDiscountPolicy(): void {
    this.clearMessages();
    this.saving.set(true);
    this.service
      .updateDiscountSettings(
        this.num(this.policyDefaultProfit()),
        this.num(this.policyDefaultDiscount()),
        this.num(this.policyAssistantDelta()),
      )
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: updated => {
          this.discountSettings.set(updated);
          if (!this.isOwner() || !this.editingId()) {
            this.profitPercent.set(updated.defaultProfitPercent);
          }
          this.showDiscountModal.set(false);
          void this.feedback.notify({
            title: 'Pricing Policy Updated',
            message: `Default profit is now ${updated.defaultProfitPercent}% and default discount is ${updated.defaultDiscountPercent}%.`,
            detail: `Sales Assistants can adjust discount between ${updated.assistantMinDiscountPercent}% and ${updated.assistantMaxDiscountPercent}% (±${updated.assistantMaxDeltaPercent} percentage points).`,
          }, 'success');
        },
        error: err => this.showError('Could Not Update Pricing Policy', this.extractError(err, 'Could not update pricing policy.')),
      });
  }

  formatLkr(amount: number | null | undefined): string {
    if (amount === null || amount === undefined || Number.isNaN(amount)) return '—';
    return `Rs. ${amount.toLocaleString('en-LK', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
  }

  statusLabel(status: string): string {
    switch (status) {
      case 'DRAFT': return 'Draft';
      case 'PRICE_AGREED': return 'Price Agreed';
      case 'CONVERTED': return 'Converted to Order';
      case 'CANCELLED': return 'Cancelled';
      default: return status;
    }
  }

  private afterSave(saved: CustomQuotation, title: string, message: string): void {
    this.quotations.update(list => {
      const idx = list.findIndex(q => q.quotationId === saved.quotationId);
      if (idx >= 0) {
        const copy = [...list];
        copy[idx] = saved;
        return copy;
      }
      return [saved, ...list];
    });
    this.editingId.set(saved.quotationId);
    this.selectedQuotation.set(saved);
    this.existingSketchUrl.set(saved.sketchUrl);
    this.existingSketchName.set(saved.sketchFileName);
    this.clearPendingSketch();
    this.showEditor.set(false);
    this.loadWorkspace();
    window.scrollTo({ top: 0, behavior: 'smooth' });
    void this.feedback.notify({ title, message }, 'success');
  }

  private showError(title: string, message: string): void {
    this.errorMessage.set(message);
    if (this.feedback) {
      void this.feedback.notify({ title, message }, 'error');
    }
  }

  private clearPendingSketch(): void {
    const preview = this.pendingSketchPreview();
    if (preview) URL.revokeObjectURL(preview);
    this.pendingSketchFile.set(null);
    this.pendingSketchPreview.set(null);
  }

  private clearMessages(): void {
    this.errorMessage.set('');
    this.successMessage.set('');
  }

  private num(value: number | string | null | undefined): number {
    const parsed = Number(value);
    return Number.isFinite(parsed) ? parsed : 0;
  }

  private round2(value: number): number {
    return Math.round((value + Number.EPSILON) * 100) / 100;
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
