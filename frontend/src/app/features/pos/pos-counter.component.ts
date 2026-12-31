import { CommonModule } from '@angular/common';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PermissionsService } from '../../core/auth/permissions.service';
import {
  PosActiveOrder,
  PosCounterService,
  PosCustomer,
  PosDiscountPolicy,
  PosDraftBill,
  PosInstallmentCheckoutResponse,
  PosInvoice,
  PosPaymentMode,
  PosProduct,
  PosProofUploadResponse,
} from './pos-counter.service';
import { InstallmentPolicy } from '../custom-quotations/custom-quotations.service';
import { firstValueFrom } from 'rxjs';

export interface PosCartItem {
  product: PosProduct;
  quantity: number;
}

@Component({
  selector: 'app-pos-counter',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, RouterLinkActive],
  templateUrl: './pos-counter.component.html',
  styleUrls: [
    './pos-header.scss',
    './pos-dialogs.scss',
    './pos-counter.component.scss',
    './pos-counter-bill.scss',
    './pos-counter-pay.scss',
  ],
})
export class PosCounterComponent {
  private readonly posService = inject(PosCounterService);
  private readonly destroyRef = inject(DestroyRef);
  readonly auth = inject(AuthService);
  readonly permissions = inject(PermissionsService);

  readonly now = new Date();
  readonly categories = signal<string[]>([
    'All Items',
    'Living Room',
    'Bedroom',
    'Dining Room',
    'Office',
  ]);
  readonly selectedCategory = signal<string>('All Items');
  readonly searchQuery = signal<string>('');

  readonly products = signal<PosProduct[]>([]);
  readonly allCatalogProducts = signal<PosProduct[]>([]);
  readonly customers = signal<PosCustomer[]>([]);
  readonly activeOrders = signal<PosActiveOrder[]>([]);
  readonly tillNumber = signal<string>('Till #01');
  readonly tillStatus = signal<'OPEN' | 'CLOSED'>('OPEN');
  readonly lowStockCount = signal<number>(0);

  readonly loading = signal<boolean>(false);
  readonly loadError = signal<string>('');
  readonly submitting = signal<boolean>(false);

  readonly rightTab = signal<'BILL' | 'DRAFTS' | 'ORDERS'>('BILL');
  readonly selectedCustomer = signal<PosCustomer | null>(null);
  readonly cart = signal<PosCartItem[]>([]);

  readonly checkoutPlanType = signal<'FULL' | 'INSTALLMENTS'>('FULL');
  readonly fullPaymentMode = signal<'FULL' | 'ADVANCE_THIRD' | 'CUSTOM_ADVANCE'>('FULL');
  readonly customAdvanceAmount = signal<number>(0);
  readonly customOrderDepositMode = signal<boolean>(false);

  // 3-tier profit-protected discount state
  readonly discountPolicy = signal<PosDiscountPolicy>({
    safeAssistantMaxDiscountPercent: 8,
    defaultDiscountPercent: 5,
    assistantMaxDeltaPercent: 3,
    canViewCost: false,
    canApproveDiscounts: false,
    canApproveInstallments: false,
  });
  readonly discountType = signal<'PERCENT' | 'FIXED'>('PERCENT');
  readonly discountPreset = signal<number>(0);
  readonly customDiscountMode = signal<boolean>(false);
  readonly customDiscountValue = signal<number>(0);
  readonly requestingDiscountApproval = signal<boolean>(false);

  // Draft / Held Bills & Supervisor Approval state
  readonly drafts = signal<PosDraftBill[]>([]);
  readonly pendingDraftsCount = signal<number>(0);
  readonly activeDraft = signal<PosDraftBill | null>(null);
  readonly draftNotes = signal<string>('');
  readonly approvalNotesInput = signal<string>('');
  readonly draftMessage = signal<string>('');

  // Proof & Guarantee uploads
  readonly paymentProofFile = signal<File | null>(null);
  readonly uploadedProof = signal<PosProofUploadResponse | null>(null);
  readonly guaranteeDocFile = signal<File | null>(null);
  readonly uploadedGuarantee = signal<PosProofUploadResponse | null>(null);
  readonly instPaymentConfirmed = signal<boolean>(false);

  readonly paymentMode = signal<PosPaymentMode>('CASH');
  readonly paymentReference = signal<string>('');
  readonly cashReceivedInput = signal<number>(0);
  readonly checkoutIdempotencyKey = signal<string>('');

  // Non-Customized Installment Checkout State (loads rates from GET /api/installments/policy)
  readonly installmentPolicy = signal<InstallmentPolicy | null>(null);
  readonly policyLoading = signal<boolean>(false);
  readonly policyError = signal<string>('');
  readonly instTrustedConfirmed = signal<boolean>(false);
  readonly instGuarantorName = signal<string>('');
  readonly instGuarantorPhone = signal<string>('');
  readonly instGuarantorNic = signal<string>('');
  readonly instGuarantorAddress = signal<string>('');
  readonly instGuaranteeNotes = signal<string>('');
  readonly instCollectionOption = signal<'KEEP_IN_SHOP' | 'EARLY_COLLECTION'>('KEEP_IN_SHOP');
  readonly instCount = signal<3 | 6>(3);
  readonly instChargeType = signal<'PERCENT' | 'FIXED'>('PERCENT');
  readonly instChargeValue = signal<number>(0);
  readonly instCompletionDiscount = signal<number>(0);
  readonly instInitialPayment = signal<number>(0);
  readonly instDueDates = signal<string[]>([]);
  readonly instValidationError = signal<string>('');
  readonly lastInstallmentResult = signal<PosInstallmentCheckoutResponse | null>(null);

  readonly showCustomerPickerDialog = signal<boolean>(false);
  readonly customerSearchTerm = signal<string>('');
  readonly pickerCustomers = signal<PosCustomer[]>([]);
  readonly searchingCustomers = signal<boolean>(false);

  readonly showAddCustomerDrawer = signal<boolean>(false);
  readonly newCustomerName = signal<string>('');
  readonly newCustomerPhone = signal<string>('');
  readonly newCustomerWhatsapp = signal<string>('');
  readonly newCustomerAddress = signal<string>('');
  readonly customerFormError = signal<string>('');

  readonly showPaymentRefDialog = signal<boolean>(false);
  readonly tempPaymentRef = signal<string>('');
  readonly paymentRefError = signal<string>('');

  readonly showClearBillDialog = signal<boolean>(false);
  readonly showAlertsDialog = signal<boolean>(false);
  readonly retailModeNotice = signal<string>('');
  readonly outOfStockProduct = signal<PosProduct | null>(null);
  readonly checkoutFailedMessage = signal<string>('');
  readonly lastCompletedInvoice = signal<PosInvoice | null>(null);
  readonly showReceiptDialog = signal<boolean>(false);

  readonly navTabs = [
    { label: '01 Counter POS / Billing', route: '/pos', exact: true },
    { label: '02 Invoice History & Reprint', route: '/pos/invoices', exact: false },
    { label: '03 Till Closing', route: '/pos/till-closing', exact: false },
  ];

  readonly isOwner = computed(() => this.auth.user()?.role === 'OWNER');
  readonly canViewCost = computed(() => this.isOwner() || this.discountPolicy().canViewCost);
  readonly canApproveDiscounts = computed(() => this.isOwner() || this.discountPolicy().canApproveDiscounts);
  readonly safeDiscountCap = computed(() => this.discountPolicy().safeAssistantMaxDiscountPercent);
  readonly isDraftLockedForEditing = computed(() => {
    const d = this.activeDraft();
    if (!d) return false;
    if (d.draftStatus === 'APPROVED') return true;
    if (d.draftStatus === 'PENDING_APPROVAL' && !this.canApproveDiscounts()) return true;
    return false;
  });
  readonly isApprovedDiscountDraft = computed(() => {
    const d = this.activeDraft();
    return !!d && d.draftStatus === 'APPROVED' && d.approvalType === 'DISCOUNT';
  });
  readonly cashierName = computed(() => this.auth.user()?.fullName || 'Showroom Cashier');
  readonly cashierRole = computed(() => (this.isOwner() ? 'Owner · Cashier' : 'Cashier'));
  readonly cashierInitials = computed(() => {
    const parts = this.cashierName().trim().split(/\s+/).filter(Boolean);
    if (parts.length === 0) return 'SC';
    if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
    return (parts[0][0] + parts[1][0]).toUpperCase();
  });
  readonly lowStockItems = computed(() =>
    this.allCatalogProducts().filter(p => p.currentStock <= p.minReorderLevel),
  );

  readonly totalCartUnits = computed(() => this.cart().reduce((sum, c) => sum + c.quantity, 0));
  readonly subtotal = computed(() =>
    this.cart().reduce((sum, c) => sum + c.product.retailPrice * c.quantity, 0),
  );
  readonly totalCartCost = computed(() => {
    if (!this.canViewCost() || this.cart().length === 0) return null;
    let sum = 0;
    for (const c of this.cart()) {
      if (c.product.costPrice == null) return null;
      sum += c.product.costPrice * c.quantity;
    }
    return Math.round(sum * 100) / 100;
  });
  readonly activeDiscountValue = computed(() =>
    this.customDiscountMode() ? Math.max(0, Number(this.customDiscountValue()) || 0) : this.discountPreset(),
  );
  readonly effectiveDiscountPercent = computed(() => {
    const sub = this.subtotal();
    if (sub <= 0) return 0;
    if (this.discountType() === 'PERCENT') return Math.min(50, Math.max(0, this.activeDiscountValue()));
    return Math.round((this.discountAmount() / sub) * 10000) / 100;
  });
  readonly discountAmount = computed(() => {
    const sub = this.subtotal();
    if (sub <= 0) return 0;
    const raw =
      this.discountType() === 'PERCENT'
        ? Math.round((sub * Math.min(50, Math.max(0, this.activeDiscountValue()))) / 100 * 100) / 100
        : Math.round(Math.max(0, this.activeDiscountValue()) * 100) / 100;
    return Math.min(sub, raw);
  });
  readonly netAfterDiscount = computed(() => Math.max(0, Math.round((this.subtotal() - this.discountAmount()) * 100) / 100));
  readonly estimatedProfit = computed(() => {
    const cost = this.totalCartCost();
    if (cost == null) return null;
    return Math.round((this.netAfterDiscount() - cost) * 100) / 100;
  });
  readonly profitMarginPercent = computed(() => {
    const profit = this.estimatedProfit();
    const net = this.netAfterDiscount();
    if (profit == null || net <= 0) return null;
    return Math.round((profit / net) * 10000) / 100;
  });
  readonly isBelowCost = computed(() => {
    const profit = this.estimatedProfit();
    return profit != null && profit < 0;
  });
  readonly needsDiscountApproval = computed(() => {
    if (this.isApprovedDiscountDraft() || this.canApproveDiscounts()) return false;
    return this.effectiveDiscountPercent() > this.safeDiscountCap();
  });
  readonly safePresetOptions = computed(() => {
    const cap = this.safeDiscountCap();
    const base = [0, 5, 8, 10, 15].filter(v => v <= cap);
    if (!base.includes(cap) && cap > 0 && cap <= 50) base.push(cap);
    return base.sort((a, b) => a - b);
  });

  readonly instAdditionalCharge = computed(() => {
    const orig = this.netAfterDiscount();
    const val = Math.max(0, Number(this.instChargeValue()) || 0);
    return this.instChargeType() === 'FIXED'
      ? Math.round(val * 100) / 100
      : Math.round((orig * val) / 100 * 100) / 100;
  });
  readonly instFinalTotal = computed(() => Math.round((this.netAfterDiscount() + this.instAdditionalCharge()) * 100) / 100);
  readonly instMinInitialPercent = computed(() => this.installmentPolicy()?.minInitialPaymentPercent ?? 50);
  readonly instMinInitialAmount = computed(() =>
    Math.round((this.instFinalTotal() * this.instMinInitialPercent()) / 100 * 100) / 100,
  );
  readonly instRemainingBalance = computed(() =>
    Math.max(0, Math.round((this.instFinalTotal() - (Number(this.instInitialPayment()) || 0)) * 100) / 100),
  );
  readonly instEffectiveDiscountPercent = computed(() =>
    this.instCollectionOption() === 'KEEP_IN_SHOP' ? Math.max(0, Number(this.instCompletionDiscount()) || 0) : 0,
  );
  readonly instSchedulePreview = computed(() => {
    const rem = this.instRemainingBalance();
    const count = this.instCount();
    const dates = this.instDueDates();
    const base = Math.floor((rem / count) * 100) / 100;
    let allocated = 0;
    return Array.from({ length: count }, (_, i) => {
      const amount = i < count - 1 ? base : Math.round((rem - allocated) * 100) / 100;
      allocated += amount;
      return { installmentNumber: i + 1, dueDate: dates[i] || '', amount };
    });
  });

  readonly minRetailAdvance = computed(() => Math.round((this.netAfterDiscount() / 3) * 100) / 100);
  readonly retailPayingNow = computed(() => {
    const net = this.netAfterDiscount();
    const mode = this.fullPaymentMode();
    if (mode === 'ADVANCE_THIRD') return this.minRetailAdvance();
    if (mode === 'CUSTOM_ADVANCE') return Math.round((Number(this.customAdvanceAmount()) || 0) * 100) / 100;
    return net;
  });
  readonly retailRemainingAfter = computed(() =>
    Math.max(0, Math.round((this.netAfterDiscount() - this.retailPayingNow()) * 100) / 100),
  );
  readonly isRetailAdvance = computed(
    () => this.checkoutPlanType() === 'FULL' && this.retailRemainingAfter() > 0 && this.netAfterDiscount() > 0,
  );
  readonly retailAdvanceError = computed(() => {
    if (this.checkoutPlanType() !== 'FULL' || this.fullPaymentMode() === 'FULL' || this.cart().length === 0) return '';
    const net = this.netAfterDiscount();
    const min = this.minRetailAdvance();
    const paying = this.retailPayingNow();
    if (paying < min) return `Minimum retail advance is 1/3 (${this.formatCurrency(min)}).`;
    if (paying > net) return `Advance cannot exceed net bill (${this.formatCurrency(net)}).`;
    if (paying < net && !this.selectedCustomer()) {
      return 'Select a registered customer for a retail advance payment order.';
    }
    return '';
  });

  readonly totalPayable = computed(() =>
    this.checkoutPlanType() === 'INSTALLMENTS'
      ? Math.max(0, Number(this.instInitialPayment()) || 0)
      : Math.max(0, this.retailPayingNow()),
  );
  readonly changeDue = computed(() =>
    this.paymentMode() === 'CASH' ? Math.max(0, this.cashReceivedInput() - this.totalPayable()) : 0,
  );

  constructor() {
    this.checkoutIdempotencyKey.set(this.generateIdempotencyKey('pos'));
    this.permissions.refresh().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ error: () => {} });
    this.loadCounter();
    this.loadDrafts();
  }

  loadDrafts(): void {
    this.posService
      .listDrafts()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: list => {
          this.drafts.set(list);
          this.pendingDraftsCount.set(list.filter(d => d.draftStatus === 'PENDING_APPROVAL').length);
          const cur = this.activeDraft();
          if (cur) {
            const fresh = list.find(d => d.draftId === cur.draftId);
            if (fresh && (fresh.draftStatus !== cur.draftStatus || fresh.discountValue !== cur.discountValue)) {
              this.applyDraftToCart(fresh, false);
            }
          }
        },
        error: () => {},
      });
  }

  loadCounter(): void {
    this.loading.set(true);
    this.loadError.set('');
    this.posService
      .getCounterContext(this.selectedCategory(), this.searchQuery())
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: res => {
          this.products.set(res.products);
          this.customers.set(res.customers);
          this.pickerCustomers.set(res.customers);
          this.activeOrders.set(res.activeOrders);
          this.tillNumber.set(res.tillNumber);
          this.tillStatus.set(res.tillStatus);
          this.lowStockCount.set(res.lowStockCount);
          if (res.discountPolicy) {
            this.discountPolicy.set(res.discountPolicy);
          }
          if (typeof res.pendingDraftsCount === 'number') {
            this.pendingDraftsCount.set(res.pendingDraftsCount);
          }

          if (this.selectedCategory() === 'All Items' && !this.searchQuery().trim()) {
            this.allCatalogProducts.set(res.products);
          } else if (this.allCatalogProducts().length === 0) {
            this.allCatalogProducts.set(res.products);
          }

          if (this.selectedCategory() === 'All Items' && res.products.length > 0) {
            const merged = new Set<string>(this.categories());
            for (const p of res.products) {
              if (p.category?.trim()) merged.add(p.category.trim());
            }
            this.categories.set(Array.from(merged));
          }

          if (!this.selectedCustomer() && res.customers.length > 0) {
            this.selectedCustomer.set(res.customers[0]);
          }
        },
        error: err => {
          this.loadError.set(
            err?.error?.message ||
              'Unable to reach PosCounterController API (/api/pos/context). Check PostgreSQL and HTTPS backend status.',
          );
        },
      });
  }

  selectCategory(cat: string): void {
    if (this.selectedCategory() === cat) return;
    this.selectedCategory.set(cat);
    this.loadCounter();
  }

  onSearchChange(val: string): void {
    this.searchQuery.set(val);
    this.loadCounter();
  }

  addToBill(item: PosProduct): void {
    this.checkoutFailedMessage.set('');
    if (item.currentStock <= 0 || item.stockStatus === 'OUT_OF_STOCK') {
      this.outOfStockProduct.set(item);
      return;
    }

    const existing = this.cart().find(c => c.product.productId === item.productId);
    if (existing && existing.quantity >= item.currentStock) {
      this.checkoutFailedMessage.set(
        `Database trigger trg_pos_stock_deduct limit: ${item.itemName} (${item.skuCode}) only has ${item.currentStock} unit(s) on the floor.`,
      );
      return;
    }

    if (existing) {
      this.cart.update(list =>
        list.map(c =>
          c.product.productId === item.productId ? { ...c, quantity: c.quantity + 1 } : c,
        ),
      );
    } else {
      this.cart.update(list => [...list, { product: item, quantity: 1 }]);
    }

    this.syncCashReceived();
  }

  private syncCashReceived(forceRound = false): void {
    if (this.cart().length === 0) {
      this.cashReceivedInput.set(0);
      return;
    }
    const payable = this.totalPayable();
    if (forceRound || this.cashReceivedInput() < payable) {
      this.cashReceivedInput.set(Math.ceil(payable / 5000) * 5000);
    }
  }

  selectCheckoutPlan(plan: 'FULL' | 'INSTALLMENTS'): void {
    this.checkoutPlanType.set(plan);
    this.customOrderDepositMode.set(false);
    this.instValidationError.set('');
    this.checkoutFailedMessage.set('');
    if (plan === 'INSTALLMENTS') {
      if (!this.installmentPolicy()) {
        this.loadInstallmentPolicy();
      } else {
        this.syncInstallmentDefaults();
      }
    } else {
      this.syncCashReceived(true);
    }
  }

  selectFullPaymentMode(mode: 'FULL' | 'ADVANCE_THIRD' | 'CUSTOM_ADVANCE'): void {
    this.fullPaymentMode.set(mode);
    this.customOrderDepositMode.set(mode !== 'FULL');
    if (mode === 'CUSTOM_ADVANCE') {
      const min = this.minRetailAdvance();
      if (this.customAdvanceAmount() < min || this.customAdvanceAmount() > this.netAfterDiscount()) {
        this.customAdvanceAmount.set(min);
      }
    }
    this.checkoutFailedMessage.set('');
    this.syncCashReceived(true);
  }

  onCustomAdvanceInput(raw: number): void {
    this.customAdvanceAmount.set(Math.max(0, Number(raw) || 0));
    this.checkoutFailedMessage.set('');
    this.syncCashReceived(true);
  }

  loadInstallmentPolicy(): void {
    this.policyLoading.set(true);
    this.policyError.set('');
    this.posService
      .getInstallmentPolicy()
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.policyLoading.set(false)),
      )
      .subscribe({
        next: policy => {
          this.installmentPolicy.set(policy);
          this.instChargeType.set(policy.defaultChargeType);
          this.instChargeValue.set(policy.defaultChargeValue);
          this.instCompletionDiscount.set(policy.defaultCompletionDiscountPercent);
          this.syncInstallmentDefaults();
        },
        error: err => {
          this.policyError.set(err?.error?.message || 'Unable to load installment policy from /api/installments/policy.');
        },
      });
  }

  private syncInstallmentDefaults(): void {
    if (this.instDueDates().length !== this.instCount()) {
      this.instDueDates.set(this.buildDefaultDueDates(this.instCount()));
    }
    const minInit = this.instMinInitialAmount();
    if (this.instInitialPayment() < minInit || this.instInitialPayment() >= this.instFinalTotal()) {
      this.instInitialPayment.set(minInit);
    }
    this.syncCashReceived(true);
  }

  onInstallmentCountChange(count: 3 | 6): void {
    this.instCount.set(count);
    this.instDueDates.set(this.buildDefaultDueDates(count));
  }

  onInstallmentCollectionChange(option: 'KEEP_IN_SHOP' | 'EARLY_COLLECTION'): void {
    this.instCollectionOption.set(option);
    if (option === 'EARLY_COLLECTION') {
      this.instCompletionDiscount.set(0);
    } else if (this.installmentPolicy()) {
      this.instCompletionDiscount.set(this.installmentPolicy()!.defaultCompletionDiscountPercent);
    }
  }

  updateInstallmentDueDate(index: number, value: string): void {
    this.instDueDates.update(list => list.map((d, i) => (i === index ? value : d)));
  }

  onInstallmentInitialChange(value: number): void {
    this.instInitialPayment.set(Math.max(0, Number(value) || 0));
    this.syncCashReceived(true);
  }

  private buildDefaultDueDates(count: number): string[] {
    const now = new Date();
    const dates: string[] = [];
    for (let i = 1; i <= count; i++) {
      const d = new Date(now.getFullYear(), now.getMonth() + i, now.getDate());
      const yyyy = d.getFullYear();
      const mm = String(d.getMonth() + 1).padStart(2, '0');
      const dd = String(d.getDate()).padStart(2, '0');
      dates.push(`${yyyy}-${mm}-${dd}`);
    }
    return dates;
  }

  private generateIdempotencyKey(prefix: string): string {
    return typeof crypto !== 'undefined' && 'randomUUID' in crypto
      ? `${prefix}-${crypto.randomUUID()}`
      : `${prefix}-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`;
  }

  toggleDepositMode(): void {
    this.customOrderDepositMode.set(!this.customOrderDepositMode());
    this.syncCashReceived(true);
  }

  onDiscountPresetChange(percent: number): void {
    this.discountType.set('PERCENT');
    this.customDiscountMode.set(false);
    this.discountPreset.set(+percent);
    this.customDiscountValue.set(+percent);
    if (this.checkoutPlanType() === 'INSTALLMENTS') {
      this.instInitialPayment.set(this.instMinInitialAmount());
    } else if (this.fullPaymentMode() === 'CUSTOM_ADVANCE') {
      this.customAdvanceAmount.set(this.minRetailAdvance());
    }
    this.syncCashReceived(true);
  }

  enableCustomDiscount(type: 'PERCENT' | 'FIXED'): void {
    this.discountType.set(type);
    this.customDiscountMode.set(true);
    if (type === 'PERCENT' && this.customDiscountValue() > 50) {
      this.customDiscountValue.set(0);
    }
    this.syncCashReceived(true);
  }

  onCustomDiscountInput(raw: number): void {
    this.customDiscountValue.set(Math.max(0, Number(raw) || 0));
    if (this.checkoutPlanType() === 'INSTALLMENTS') {
      this.instInitialPayment.set(this.instMinInitialAmount());
    } else if (this.fullPaymentMode() === 'CUSTOM_ADVANCE') {
      this.customAdvanceAmount.set(this.minRetailAdvance());
    }
    this.syncCashReceived(true);
  }

  onPaymentProofSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.paymentProofFile.set(input.files && input.files.length > 0 ? input.files[0] : null);
    this.uploadedProof.set(null);
  }

  onGuaranteeDocSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.guaranteeDocFile.set(input.files && input.files.length > 0 ? input.files[0] : null);
    this.uploadedGuarantee.set(null);
  }

  onInstallmentChargeTypeChange(type: 'PERCENT' | 'FIXED'): void {
    this.instChargeType.set(type);
    this.instInitialPayment.set(this.instMinInitialAmount());
    this.syncCashReceived(true);
  }

  private buildDraftPayload(submitForApproval: boolean, approvalType: 'NONE' | 'DISCOUNT' | 'INSTALLMENT') {
    const cust = this.selectedCustomer();
    const isInst = this.checkoutPlanType() === 'INSTALLMENTS';
    return {
      customerId: cust?.customerId ?? null,
      items: this.cart().map(c => ({ productId: c.product.productId, quantity: c.quantity })),
      planType: this.checkoutPlanType(),
      fullPaymentMode: this.fullPaymentMode(),
      customAdvanceAmount: this.fullPaymentMode() === 'CUSTOM_ADVANCE' ? this.customAdvanceAmount() : null,
      discountType: this.discountType(),
      discountValue: this.activeDiscountValue(),
      paymentMode: this.paymentMode(),
      notes: this.draftNotes().trim() || null,
      submitForApproval,
      approvalType,
      installmentPayload: isInst
        ? {
            isTrustedCustomer: this.instTrustedConfirmed(),
            guarantorName: this.instGuarantorName().trim(),
            guarantorPhone: this.instGuarantorPhone().trim(),
            guarantorNic: this.instGuarantorNic().trim(),
            guarantorAddress: this.instGuarantorAddress().trim(),
            guaranteeNotes: this.instGuaranteeNotes().trim() || null,
            collectionOption: this.instCollectionOption(),
            installmentCount: this.instCount(),
            chargeType: this.instChargeType(),
            chargeValue: Number(this.instChargeValue()) || 0,
            completionDiscountPercent:
              this.instCollectionOption() === 'KEEP_IN_SHOP' ? Number(this.instCompletionDiscount()) || 0 : 0,
            dueDates: this.instDueDates(),
            initialPaymentAmount: this.instInitialPayment(),
            guaranteeFileName: this.uploadedGuarantee()?.fileName ?? null,
            guaranteeContentType: this.uploadedGuarantee()?.contentType ?? null,
            guaranteeStorageKey: this.uploadedGuarantee()?.storageKey ?? null,
          }
        : null,
    };
  }

  saveOrSubmitDraft(submitForApproval: boolean, approvalType: 'NONE' | 'DISCOUNT' | 'INSTALLMENT' = 'NONE'): void {
    if (this.cart().length === 0 || this.submitting()) return;
    this.submitting.set(true);
    this.checkoutFailedMessage.set('');
    this.draftMessage.set('');
    const payload = this.buildDraftPayload(submitForApproval, approvalType);
    const cur = this.activeDraft();
    const req$ = cur ? this.posService.updateDraft(cur.draftId, payload) : this.posService.saveDraft(payload);

    req$
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: saved => {
          this.activeDraft.set(saved);
          this.requestingDiscountApproval.set(false);
          this.draftMessage.set(
            submitForApproval
              ? `Bill ${saved.draftNumber} sent for ${approvalType === 'INSTALLMENT' ? 'Owner installment' : 'discount'} approval. Use Check Status after approval.`
              : `Bill saved as Draft (${saved.draftNumber}) — no stock deducted yet.`,
          );
          this.loadDrafts();
        },
        error: err => {
          this.checkoutFailedMessage.set(err?.error?.message || 'Unable to save draft bill.');
        },
      });
  }

  openDraft(draft: PosDraftBill): void {
    this.applyDraftToCart(draft, true);
    this.rightTab.set('BILL');
  }

  private applyDraftToCart(draft: PosDraftBill, switchMessage: boolean): void {
    this.activeDraft.set(draft);
    const allProds = this.allCatalogProducts();
    const mapped: PosCartItem[] = [];
    for (const item of draft.items) {
      const match = allProds.find(p => p.productId === item.productId);
      if (match) {
        mapped.push({ product: match, quantity: item.quantity });
      } else {
        mapped.push({
          product: {
            productId: item.productId,
            skuCode: item.skuCode,
            barcode: '',
            itemName: item.itemName,
            category: 'Showroom',
            retailPrice: item.unitPrice,
            currentStock: item.quantity,
            minReorderLevel: 1,
            stockStatus: 'IN_STOCK',
            stockBadgeLabel: 'Loaded from Draft',
            imageKey: 'lounge',
            imageUrl: '/assets/pos/lounge-suite.png',
            costPrice: item.costPrice ?? null,
          },
          quantity: item.quantity,
        });
      }
    }
    this.cart.set(mapped);
    if (draft.customerId) {
      const cust = this.customers().find(c => c.customerId === draft.customerId);
      if (cust) this.selectedCustomer.set(cust);
    } else {
      this.selectedCustomer.set(null);
    }
    this.checkoutPlanType.set(draft.planType);
    this.fullPaymentMode.set(draft.fullPaymentMode);
    this.customAdvanceAmount.set(draft.customAdvanceAmount ?? 0);
    this.discountType.set(draft.discountType);
    this.customDiscountMode.set(true);
    this.customDiscountValue.set(draft.discountValue);
    this.discountPreset.set(draft.discountType === 'PERCENT' ? draft.discountValue : 0);
    this.paymentMode.set(draft.paymentMode);
    this.draftNotes.set(draft.notes ?? '');
    if (draft.installmentPayload) {
      const p = draft.installmentPayload;
      this.instTrustedConfirmed.set(p.isTrustedCustomer);
      this.instGuarantorName.set(p.guarantorName);
      this.instGuarantorPhone.set(p.guarantorPhone);
      this.instGuarantorNic.set(p.guarantorNic);
      this.instGuarantorAddress.set(p.guarantorAddress);
      this.instGuaranteeNotes.set(p.guaranteeNotes ?? '');
      this.instCollectionOption.set(p.collectionOption);
      this.instCount.set(p.installmentCount);
      this.instChargeType.set(p.chargeType);
      this.instChargeValue.set(p.chargeValue);
      this.instCompletionDiscount.set(p.completionDiscountPercent ?? 0);
      this.instDueDates.set(p.dueDates ?? []);
      this.instInitialPayment.set(p.initialPaymentAmount);
    }
    if (switchMessage) {
      this.draftMessage.set(`Loaded ${draft.draftNumber} (${draft.draftStatus.replace('_', ' ')}).`);
    }
    this.syncCashReceived(true);
  }

  approveActiveDraftDiscount(): void {
    const draft = this.activeDraft();
    if (!draft || !this.canApproveDiscounts() || this.submitting()) return;
    this.submitting.set(true);
    this.checkoutFailedMessage.set('');
    this.posService
      .approveDraftDiscount(draft.draftId, this.discountType(), this.activeDiscountValue(), this.approvalNotesInput())
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: approved => {
          this.activeDraft.set(approved);
          this.approvalNotesInput.set('');
          this.draftMessage.set(`Discount approved on ${approved.draftNumber}. Cashier can now complete checkout.`);
          this.loadDrafts();
        },
        error: err => {
          this.checkoutFailedMessage.set(err?.error?.message || 'Unable to approve discount.');
        },
      });
  }

  returnActiveDraft(): void {
    const draft = this.activeDraft();
    if (!draft || !this.canApproveDiscounts() || this.submitting()) return;
    this.submitting.set(true);
    this.posService
      .returnDraft(draft.draftId, this.approvalNotesInput())
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: returned => {
          this.activeDraft.set(returned);
          this.draftMessage.set(`${returned.draftNumber} returned to Draft for cashier edits.`);
          this.loadDrafts();
        },
        error: err => {
          this.checkoutFailedMessage.set(err?.error?.message || 'Unable to return draft.');
        },
      });
  }

  discardDraft(draftId: number): void {
    this.posService
      .cancelDraft(draftId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          if (this.activeDraft()?.draftId === draftId) this.activeDraft.set(null);
          this.loadDrafts();
        },
        error: err => {
          this.checkoutFailedMessage.set(err?.error?.message || 'Unable to discard draft.');
        },
      });
  }

  closeActiveDraft(): void {
    this.activeDraft.set(null);
    this.draftMessage.set('');
    this.cart.set([]);
    this.discountType.set('PERCENT');
    this.customDiscountMode.set(false);
    this.discountPreset.set(0);
    this.customDiscountValue.set(0);
    this.requestingDiscountApproval.set(false);
  }

  focusFirstInStockItem(): void {
    const first = this.products().find(p => p.currentStock > 0);
    if (first) this.addToBill(first);
  }

  startNonCustomRetailOrder(searchInput?: HTMLInputElement): void {
    this.rightTab.set('BILL');
    if (this.customOrderDepositMode()) {
      this.customOrderDepositMode.set(false);
      this.syncCashReceived(true);
    }
    if (this.selectedCategory() !== 'All Items' || this.searchQuery().trim()) {
      this.selectedCategory.set('All Items');
      this.searchQuery.set('');
      this.loadCounter();
    }
    this.retailModeNotice.set(
      'Non-Custom Retail POS active — select ready-made showroom items below or scan/search by SKU to bill immediately.',
    );
    searchInput?.focus();
    document.getElementById('pos-catalog-grid')?.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
  }

  changeQty(productId: number, delta: number): void {
    const entry = this.cart().find(c => c.product.productId === productId);
    if (!entry) return;
    const next = entry.quantity + delta;
    if (next <= 0) {
      this.removeItem(productId);
      return;
    }
    if (next > entry.product.currentStock) {
      this.checkoutFailedMessage.set(
        `${entry.product.itemName} (${entry.product.skuCode}) only has ${entry.product.currentStock} unit(s) in stock.`,
      );
      return;
    }
    this.checkoutFailedMessage.set('');
    this.cart.update(list =>
      list.map(c => (c.product.productId === productId ? { ...c, quantity: next } : c)),
    );
    this.syncCashReceived();
  }

  removeItem(productId: number): void {
    this.cart.update(list => list.filter(c => c.product.productId !== productId));
    this.syncCashReceived();
  }

  confirmClearBill(): void {
    this.cart.set([]);
    this.cashReceivedInput.set(0);
    this.showClearBillDialog.set(false);
    this.checkoutFailedMessage.set('');
  }

  openCustomerPicker(): void {
    this.customerSearchTerm.set('');
    this.pickerCustomers.set(this.customers());
    this.showCustomerPickerDialog.set(true);
  }

  onCustomerSearch(term: string): void {
    this.customerSearchTerm.set(term);
    this.searchingCustomers.set(true);
    this.posService
      .searchCustomers(term)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.searchingCustomers.set(false)),
      )
      .subscribe({
        next: list => this.pickerCustomers.set(list),
        error: () => {},
      });
  }

  chooseCustomer(customer: PosCustomer | null): void {
    this.selectedCustomer.set(customer);
    this.showCustomerPickerDialog.set(false);
  }

  openAddCustomerDrawer(): void {
    this.showCustomerPickerDialog.set(false);
    this.customerFormError.set('');
    this.newCustomerName.set('');
    this.newCustomerPhone.set('');
    this.newCustomerWhatsapp.set('');
    this.newCustomerAddress.set('');
    this.showAddCustomerDrawer.set(true);
  }

  saveNewCustomer(): void {
    const fullName = this.newCustomerName().trim();
    const phoneNumber = this.newCustomerPhone().trim();
    if (fullName.length < 2 || phoneNumber.length < 7) {
      this.customerFormError.set('Enter customer full name and a valid phone number.');
      return;
    }

    this.submitting.set(true);
    this.customerFormError.set('');
    this.posService
      .createCustomer({
        fullName,
        phoneNumber,
        whatsappNumber: this.newCustomerWhatsapp().trim() || phoneNumber,
        deliveryAddress: this.newCustomerAddress().trim() || 'Walk-in · Kottawa Showroom',
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: created => {
          this.customers.update(list => [created, ...list]);
          this.selectedCustomer.set(created);
          this.showAddCustomerDrawer.set(false);
        },
        error: err => {
          this.customerFormError.set(err?.error?.message || 'Unable to save customer.');
        },
      });
  }

  selectPaymentMode(mode: PosPaymentMode): void {
    this.paymentMode.set(mode);
    if (mode !== 'CASH') {
      this.paymentRefError.set('');
      this.tempPaymentRef.set(this.paymentReference());
      this.showPaymentRefDialog.set(true);
    }
  }

  confirmPaymentReference(): void {
    const ref = this.tempPaymentRef().trim();
    if (ref.length < 4) {
      this.paymentRefError.set('Enter a valid reference or approval number (minimum 4 characters).');
      return;
    }
    this.paymentReference.set(ref);
    this.showPaymentRefDialog.set(false);
  }

  checkoutAndPrint(): void {
    if (this.cart().length === 0 || this.submitting()) return;
    if (this.tillStatus() === 'CLOSED') {
      this.checkoutFailedMessage.set(
        'Till #01 is closed and locked for today. All POS checkouts are disabled until tomorrow 08:30 AM.',
      );
      return;
    }
    if (this.paymentMode() === 'CASH' && this.cashReceivedInput() < this.totalPayable()) {
      this.checkoutFailedMessage.set(
        `Cash received (${this.formatCurrency(this.cashReceivedInput())}) is below Total Payable (${this.formatCurrency(this.totalPayable())}).`,
      );
      return;
    }
    if (this.paymentMode() !== 'CASH' && !this.paymentReference().trim()) {
      this.selectPaymentMode(this.paymentMode());
      return;
    }
    if (this.paymentMode() === 'BANK_TRANSFER' && !this.paymentProofFile() && !this.uploadedProof()) {
      this.checkoutFailedMessage.set('Upload a bank transfer payment slip image (PNG, JPG, or WEBP) before checkout.');
      return;
    }
    if (this.checkoutPlanType() === 'INSTALLMENTS' && !this.instPaymentConfirmed()) {
      this.instValidationError.set('Please confirm that Wimalasiri Furniture has received the initial payment.');
      return;
    }

    this.submitting.set(true);
    this.checkoutFailedMessage.set('');
    this.instValidationError.set('');
    void this.executeCheckoutWithUploads();
  }

  private async executeCheckoutWithUploads(): Promise<void> {
    try {
      let proof = this.uploadedProof();
      if (this.paymentMode() !== 'CASH' && !proof && this.paymentProofFile()) {
        proof = await firstValueFrom(this.posService.uploadProof(this.paymentProofFile()!, 'PAYMENT_PROOF'));
        this.uploadedProof.set(proof);
      }

      let guar = this.uploadedGuarantee();
      if (this.checkoutPlanType() === 'INSTALLMENTS' && !guar && this.guaranteeDocFile()) {
        guar = await firstValueFrom(this.posService.uploadProof(this.guaranteeDocFile()!, 'GUARANTEE_DOC'));
        this.uploadedGuarantee.set(guar);
      }

      const discPct = this.discountType() === 'PERCENT' ? this.effectiveDiscountPercent() : 0;
      const discAmt = this.discountAmount();

      if (this.checkoutPlanType() === 'INSTALLMENTS') {
        this.submitInstallmentCheckout(discPct, proof, guar);
        return;
      }

      if (this.retailAdvanceError()) {
        this.submitting.set(false);
        this.checkoutFailedMessage.set(this.retailAdvanceError());
        return;
      }

      const isAdvance = this.retailRemainingAfter() > 0;
      const advanceAmt = isAdvance ? this.retailPayingNow() : this.netAfterDiscount();

      this.posService
        .createInvoice({
          customerId: this.selectedCustomer()?.customerId ?? null,
          items: this.cart().map(c => ({ productId: c.product.productId, quantity: c.quantity })),
          paymentMode: this.paymentMode(),
          paymentReference: this.paymentMode() === 'CASH' ? 'Counter #01' : this.paymentReference(),
          cashReceived: this.paymentMode() === 'CASH' ? this.cashReceivedInput() : this.totalPayable(),
          discountCode: discAmt > 0 ? (discPct > 0 ? `DISC-${discPct}%` : 'DISC-LKR') : null,
          discountPercent: discPct,
          discountAmount: discAmt,
          isCustomOrderDeposit: isAdvance,
          advanceAmount: advanceAmt,
          idempotencyKey: this.checkoutIdempotencyKey() || this.generateIdempotencyKey('pos-full'),
          proofFileName: proof?.fileName ?? null,
          proofContentType: proof?.contentType ?? null,
          proofStorageKey: proof?.storageKey ?? null,
          draftId: this.activeDraft()?.draftId ?? null,
        })
        .pipe(
          takeUntilDestroyed(this.destroyRef),
          finalize(() => this.submitting.set(false)),
        )
        .subscribe({
          next: invoice => {
            this.lastCompletedInvoice.set(invoice);
            this.lastInstallmentResult.set(null);
            this.showReceiptDialog.set(true);
            this.cart.set([]);
            this.activeDraft.set(null);
            this.draftMessage.set('');
            this.fullPaymentMode.set('FULL');
            this.customOrderDepositMode.set(false);
            this.customAdvanceAmount.set(0);
            this.discountType.set('PERCENT');
            this.customDiscountMode.set(false);
            this.discountPreset.set(0);
            this.customDiscountValue.set(0);
            this.requestingDiscountApproval.set(false);
            this.paymentProofFile.set(null);
            this.uploadedProof.set(null);
            this.cashReceivedInput.set(0);
            this.paymentReference.set('');
            this.checkoutIdempotencyKey.set(this.generateIdempotencyKey('pos'));
            this.loadCounter();
            this.loadDrafts();
          },
          error: err => {
            this.checkoutFailedMessage.set(
              err?.error?.message ||
                'Database trigger trg_pos_stock_deduct aborted checkout due to insufficient showroom stock.',
            );
          },
        });
    } catch (err: any) {
      this.submitting.set(false);
      this.checkoutFailedMessage.set(err?.error?.message || 'Unable to upload payment proof image.');
    }
  }

  private submitInstallmentCheckout(
    discPct: number,
    proof: PosProofUploadResponse | null,
    guar: PosProofUploadResponse | null,
  ): void {
    const cust = this.selectedCustomer();
    if (!this.isOwner()) {
      this.submitting.set(false);
      this.instValidationError.set('Only the Owner can approve and register a trusted customer installment agreement.');
      return;
    }
    if (!cust) {
      this.submitting.set(false);
      this.instValidationError.set('Select a registered customer before creating an installment agreement.');
      return;
    }
    if (!this.instTrustedConfirmed()) {
      this.submitting.set(false);
      this.instValidationError.set('Confirm trusted customer approval before submitting.');
      return;
    }
    if (!this.instGuarantorName().trim() || !this.instGuarantorPhone().trim() ||
        !this.instGuarantorNic().trim() || !this.instGuarantorAddress().trim()) {
      this.submitting.set(false);
      this.instValidationError.set('Guarantor name, phone, NIC, and address are all required.');
      return;
    }
    if (this.instInitialPayment() < this.instMinInitialAmount()) {
      this.submitting.set(false);
      this.instValidationError.set(
        `Initial payment must be at least ${this.formatCurrency(this.instMinInitialAmount())} (${this.instMinInitialPercent()}%).`,
      );
      return;
    }
    if (this.instInitialPayment() >= this.instFinalTotal()) {
      this.submitting.set(false);
      this.instValidationError.set('Initial payment covers 100% of total. Switch to Full Payment checkout instead.');
      return;
    }

    this.posService
      .createInstallmentCheckout({
        customerId: cust.customerId,
        items: this.cart().map(c => ({ productId: c.product.productId, quantity: c.quantity })),
        discountCode: discPct > 0 ? `DISC-${discPct} · ${discPct}% Seasonal` : null,
        discountPercent: discPct,
        discountAmount: this.discountAmount(),
        isTrustedCustomer: true,
        guarantorName: this.instGuarantorName().trim(),
        guarantorPhone: this.instGuarantorPhone().trim(),
        guarantorNic: this.instGuarantorNic().trim(),
        guarantorAddress: this.instGuarantorAddress().trim(),
        guaranteeNotes: this.instGuaranteeNotes().trim() || null,
        collectionOption: this.instCollectionOption(),
        installmentCount: this.instCount(),
        chargeType: this.instChargeType(),
        chargeValue: Number(this.instChargeValue()) || 0,
        completionDiscountPercent: this.instCollectionOption() === 'KEEP_IN_SHOP' ? Number(this.instCompletionDiscount()) || 0 : 0,
        dueDates: this.instDueDates(),
        initialPaymentAmount: this.instInitialPayment(),
        initialPaymentMethod: this.paymentMode(),
        paymentReference: this.paymentMode() === 'CASH' ? 'Counter #01' : this.paymentReference(),
        cashReceived: this.paymentMode() === 'CASH' ? this.cashReceivedInput() : this.instInitialPayment(),
        idempotencyKey: this.checkoutIdempotencyKey() || this.generateIdempotencyKey('pos-inst'),
        proofFileName: proof?.fileName ?? null,
        proofContentType: proof?.contentType ?? null,
        proofStorageKey: proof?.storageKey ?? null,
        guaranteeFileName: guar?.fileName ?? null,
        guaranteeContentType: guar?.contentType ?? null,
        guaranteeStorageKey: guar?.storageKey ?? null,
        draftId: this.activeDraft()?.draftId ?? null,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: res => {
          this.lastInstallmentResult.set(res);
          this.lastCompletedInvoice.set(res.invoice);
          this.showReceiptDialog.set(false);
          this.cart.set([]);
          this.activeDraft.set(null);
          this.draftMessage.set('');
          this.cashReceivedInput.set(0);
          this.paymentReference.set('');
          this.paymentProofFile.set(null);
          this.uploadedProof.set(null);
          this.guaranteeDocFile.set(null);
          this.uploadedGuarantee.set(null);
          this.instPaymentConfirmed.set(false);
          this.instTrustedConfirmed.set(false);
          this.instGuarantorName.set('');
          this.instGuarantorPhone.set('');
          this.instGuarantorNic.set('');
          this.instGuarantorAddress.set('');
          this.instGuaranteeNotes.set('');
          this.checkoutPlanType.set('FULL');
          this.checkoutIdempotencyKey.set(this.generateIdempotencyKey('pos'));
          this.loadCounter();
          this.loadDrafts();
        },
        error: err => {
          this.instValidationError.set(err?.error?.message || 'Unable to register retail installment agreement.');
        },
      });
  }

  printReceipt(): void {
    window.print();
  }

  downloadReceiptJson(): void {
    const inv = this.lastCompletedInvoice();
    if (!inv) return;
    const lines = [
      `WIMALASIRI FURNITURE · KOTTAWA SHOWROOM`,
      `Invoice: ${inv.invoiceNumber}  |  Date: ${new Date(inv.invoiceDate).toLocaleString()}`,
      `Customer: ${inv.customerName} (${inv.customerPhone})`,
      `Cashier: ${inv.billedByName} (${inv.tillNumber})`,
      `--------------------------------------------------`,
      ...inv.items.map(i => `${i.quantity}x ${i.itemName} (${i.skuCode}) - Rs. ${i.subtotal.toLocaleString('en-US', { minimumFractionDigits: 2 })}`),
      `--------------------------------------------------`,
      `Subtotal: Rs. ${inv.subtotalAmount.toLocaleString('en-US', { minimumFractionDigits: 2 })}`,
      `Discount: -Rs. ${inv.discountAmount.toLocaleString('en-US', { minimumFractionDigits: 2 })}`,
      ...(inv.isCustomOrderDeposit
        ? [
            `Net Bill Value: Rs. ${(inv.netBillAmount ?? Math.max(0, inv.subtotalAmount - inv.discountAmount)).toLocaleString('en-US', { minimumFractionDigits: 2 })}`,
            `Retail Advance Paid: Rs. ${inv.totalAmount.toLocaleString('en-US', { minimumFractionDigits: 2 })}`,
            `Remaining Balance (Full Payments): Rs. ${(inv.remainingBalance ?? Math.max(0, inv.subtotalAmount - inv.discountAmount - inv.totalAmount)).toLocaleString('en-US', { minimumFractionDigits: 2 })}`,
            `Collection Status: Hold in Showroom until Fully Paid`,
          ]
        : [
            `Total Payable: Rs. ${inv.totalAmount.toLocaleString('en-US', { minimumFractionDigits: 2 })}`,
          ]),
      `Payment: ${inv.paymentModeLabel} (Received Rs. ${inv.cashReceived.toLocaleString('en-US', { minimumFractionDigits: 2 })} | Change Rs. ${inv.changeDue.toLocaleString('en-US', { minimumFractionDigits: 2 })})`,
    ].join('\n');

    const blob = new Blob([lines], { type: 'text/plain;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `${inv.invoiceNumber}-receipt.txt`;
    a.click();
    URL.revokeObjectURL(url);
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

  stockClass(item: PosProduct): string {
    if (item.currentStock <= 0 || item.stockStatus === 'OUT_OF_STOCK') return 'stock-out';
    if (item.stockStatus === 'LOW_STOCK' || item.currentStock <= item.minReorderLevel) return 'stock-low';
    return 'stock-in';
  }
}
