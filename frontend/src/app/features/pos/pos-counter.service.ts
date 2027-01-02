import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, switchMap, timeout } from 'rxjs';
import { API_URL } from '../../core/api-url.token';
import { AuthService } from '../../core/auth/auth.service';
import {
  CustomOrderPaymentReceipt,
  InstallmentAgreementDetails,
  InstallmentPolicy,
} from '../custom-quotations/custom-quotations.service';

export type PosPaymentMode = 'CASH' | 'CARD' | 'BANK_TRANSFER';
export type PosInvoiceStatus = 'PAID' | 'PENDING' | 'VOIDED' | 'REFUNDED';

export interface PosProduct {
  productId: number;
  skuCode: string;
  barcode: string;
  itemName: string;
  category: string;
  retailPrice: number;
  currentStock: number;
  minReorderLevel: number;
  stockStatus: 'IN_STOCK' | 'LOW_STOCK' | 'OUT_OF_STOCK';
  stockBadgeLabel: string;
  imageKey: string;
  imageUrl: string;
  costPrice?: number | null;
}

export interface PosDiscountPolicy {
  safeAssistantMaxDiscountPercent: number;
  defaultDiscountPercent: number;
  assistantMaxDeltaPercent: number;
  canViewCost: boolean;
  canApproveDiscounts: boolean;
  canApproveInstallments: boolean;
}

export interface PosProofUploadResponse {
  fileName: string;
  contentType: string;
  storageKey: string;
}

export interface PosDraftItem {
  productId: number;
  skuCode: string;
  itemName: string;
  quantity: number;
  unitPrice: number;
  costPrice?: number | null;
}

export interface PosDraftInstallmentPayload {
  isTrustedCustomer: boolean;
  guarantorName: string;
  guarantorPhone: string;
  guarantorNic: string;
  guarantorAddress: string;
  guaranteeNotes: string | null;
  collectionOption: 'KEEP_IN_SHOP' | 'EARLY_COLLECTION';
  installmentCount: 3 | 6;
  chargeType: 'PERCENT' | 'FIXED';
  chargeValue: number;
  completionDiscountPercent: number | null;
  dueDates: string[];
  initialPaymentAmount: number;
  guaranteeFileName?: string | null;
  guaranteeContentType?: string | null;
  guaranteeStorageKey?: string | null;
}

export interface SavePosDraftBillRequest {
  customerId: number | null;
  items: CreatePosInvoiceItemRequest[];
  planType: 'FULL' | 'INSTALLMENTS';
  fullPaymentMode: 'FULL' | 'ADVANCE_THIRD' | 'CUSTOM_ADVANCE';
  customAdvanceAmount: number | null;
  discountType: 'PERCENT' | 'FIXED';
  discountValue: number;
  paymentMode: PosPaymentMode;
  notes?: string | null;
  submitForApproval: boolean;
  approvalType: 'NONE' | 'DISCOUNT' | 'INSTALLMENT';
  installmentPayload?: PosDraftInstallmentPayload | null;
}

export interface PosDraftBill {
  draftId: number;
  draftNumber: string;
  draftStatus: 'DRAFT' | 'PENDING_APPROVAL' | 'APPROVED' | 'CONVERTED' | 'CANCELLED';
  approvalType: 'NONE' | 'DISCOUNT' | 'INSTALLMENT';
  customerId: number | null;
  customerName: string;
  customerPhone: string | null;
  planType: 'FULL' | 'INSTALLMENTS';
  fullPaymentMode: 'FULL' | 'ADVANCE_THIRD' | 'CUSTOM_ADVANCE';
  customAdvanceAmount: number | null;
  discountType: 'PERCENT' | 'FIXED';
  discountValue: number;
  paymentMode: PosPaymentMode;
  items: PosDraftItem[];
  installmentPayload: PosDraftInstallmentPayload | null;
  subtotalAmount: number;
  discountAmount: number;
  netAmount: number;
  totalCostAmount: number | null;
  estimatedProfitAmount: number | null;
  profitMarginPercent: number | null;
  notes: string | null;
  createdBy: number | null;
  createdByName: string;
  approvedBy: number | null;
  approvedByName: string | null;
  approvedAt: string | null;
  approvalNotes: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface PosCustomer {
  customerId: number;
  fullName: string;
  phoneNumber: string;
  whatsappNumber: string | null;
  deliveryAddress: string | null;
  initial: string;
  subtitle: string;
}

export interface PosActiveOrder {
  orderNumber: string;
  customerName: string;
  itemSummary: string;
  agreedPrice: number;
  depositPaid: number;
  status: string;
}

export interface PosCounterContextResponse {
  products: PosProduct[];
  customers: PosCustomer[];
  activeOrders: PosActiveOrder[];
  tillNumber: string;
  tillStatus: 'OPEN' | 'CLOSED';
  openingFloat: number;
  lowStockCount: number;
  discountPolicy?: PosDiscountPolicy | null;
  pendingDraftsCount?: number;
}

export interface CreatePosCustomerRequest {
  fullName: string;
  phoneNumber: string;
  whatsappNumber?: string;
  deliveryAddress?: string;
}

export interface CreatePosInvoiceItemRequest {
  productId: number;
  quantity: number;
}

export interface CreatePosInvoiceRequest {
  customerId: number | null;
  items: CreatePosInvoiceItemRequest[];
  paymentMode: PosPaymentMode;
  paymentReference?: string | null;
  cashReceived: number;
  discountCode?: string | null;
  discountPercent: number;
  discountAmount: number;
  isCustomOrderDeposit: boolean;
  idempotencyKey?: string | null;
  advanceAmount?: number | null;
  proofFileName?: string | null;
  proofContentType?: string | null;
  proofStorageKey?: string | null;
  draftId?: number | null;
}

export interface CreatePosInstallmentCheckoutRequest {
  customerId: number;
  items: CreatePosInvoiceItemRequest[];
  discountCode?: string | null;
  discountPercent: number;
  discountAmount: number;
  isTrustedCustomer: boolean;
  guarantorName: string;
  guarantorPhone: string;
  guarantorNic: string;
  guarantorAddress: string;
  guaranteeNotes?: string | null;
  collectionOption: 'KEEP_IN_SHOP' | 'EARLY_COLLECTION';
  installmentCount: 3 | 6;
  chargeType: 'PERCENT' | 'FIXED';
  chargeValue: number;
  completionDiscountPercent: number | null;
  dueDates: string[];
  initialPaymentAmount: number;
  initialPaymentMethod: PosPaymentMode;
  paymentReference?: string | null;
  cashReceived: number;
  idempotencyKey?: string | null;
  proofFileName?: string | null;
  proofContentType?: string | null;
  proofStorageKey?: string | null;
  guaranteeFileName?: string | null;
  guaranteeContentType?: string | null;
  guaranteeStorageKey?: string | null;
  draftId?: number | null;
}

export interface PosInstallmentCheckoutResponse {
  invoice: PosInvoice;
  agreement: InstallmentAgreementDetails;
  initialReceipt: CustomOrderPaymentReceipt;
  changeDue: number;
  wasDuplicate: boolean;
}

export interface PosInvoiceItem {
  itemId: number;
  productId: number;
  skuCode: string;
  itemName: string;
  quantity: number;
  unitPrice: number;
  subtotal: number;
  isRefunded: boolean;
}

export interface PosInvoice {
  invoiceId: number;
  invoiceNumber: string;
  customerId: number | null;
  customerName: string;
  customerPhone: string;
  customerAddress: string | null;
  customerInitial: string;
  subtotalAmount: number;
  discountCode: string | null;
  discountPercent: number;
  discountAmount: number;
  totalAmount: number;
  paymentMode: PosPaymentMode;
  paymentModeLabel: string;
  paymentReference: string | null;
  cashReceived: number;
  changeDue: number;
  invoiceStatus: PosInvoiceStatus;
  isCustomOrderDeposit: boolean;
  tillNumber: string;
  billedBy: number | null;
  billedByName: string;
  invoiceDate: string;
  voidReason: string | null;
  voidedAt: string | null;
  items: PosInvoiceItem[];
  whatsappShareUrl: string;
  netBillAmount?: number;
  remainingBalance?: number;
  deliveryConfirmed?: boolean;
  hasProofImage?: boolean;
  proofFileName?: string | null;
  proofUrl?: string | null;
  paymentPlan?: string;
  extraDepositCount?: number;
  extraDepositsPaid?: number;
  linkedInstallmentAgreementNumber?: string | null;
}

export interface PosInvoiceHistoryResponse {
  invoices: PosInvoice[];
  totalCount: number;
  paidCount: number;
  pendingCount: number;
  voidedOrRefundedCount: number;
}

export interface VoidRefundInvoiceRequest {
  reason: string;
  ownerPin: string;
  itemIds?: number[];
}

export interface TillDenominationRequest {
  notes5000Count: number;
  notes1000Count: number;
  notes500Count: number;
  notes100Count: number;
  coins50Count: number;
  coinsAmount: number;
}

export interface CloseTillDayRequest extends TillDenominationRequest {
  verifiedByName?: string;
}

export interface PosTillSummary {
  sessionId: number;
  sessionDate: string;
  displayDate: string;
  tillNumber: string;
  openingFloat: number;
  openedAt: string;
  cashInvoiceCount: number;
  cashSalesAmount: number;
  cardSlipCount: number;
  cardSalesAmount: number;
  bankSlipCount: number;
  bankSlipAmount: number;
  notes5000Count: number;
  notes1000Count: number;
  notes500Count: number;
  notes100Count: number;
  coins50Count: number;
  coinsAmount: number;
  countedCashAmount: number;
  expectedCashAmount: number;
  varianceAmount: number;
  varianceStatus: 'BALANCED' | 'OVERAGE' | 'SHORTAGE';
  grossDayRevenue: number;
  safeDepositCash: number;
  sessionStatus: 'OPEN' | 'CLOSED';
  zReportNumber: string;
  closedByName: string;
  verifiedByName: string;
  closedAt: string | null;
}

@Injectable({ providedIn: 'root' })
export class PosCounterService {
  private readonly http = inject(HttpClient);
  private readonly apiUrl = inject(API_URL);
  private readonly auth = inject(AuthService);
  private readonly baseUrl = `${this.apiUrl}/pos`;

  getCounterContext(category = 'All Items', search = ''): Observable<PosCounterContextResponse> {
    const params: Record<string, string> = {};
    if (category && category !== 'All Items' && category !== 'All') params['category'] = category;
    if (search.trim()) params['search'] = search.trim();

    return this.http
      .get<PosCounterContextResponse>(`${this.baseUrl}/context`, { params })
      .pipe(timeout(12000));
  }

  searchCustomers(search = ''): Observable<PosCustomer[]> {
    const params: Record<string, string> = {};
    if (search.trim()) params['search'] = search.trim();
    return this.http
      .get<PosCustomer[]>(`${this.baseUrl}/customers`, { params })
      .pipe(timeout(12000));
  }

  createCustomer(request: CreatePosCustomerRequest): Observable<PosCustomer> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<PosCustomer>(`${this.baseUrl}/customers`, request)),
      timeout(12000),
    );
  }

  createInvoice(request: CreatePosInvoiceRequest): Observable<PosInvoice> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<PosInvoice>(`${this.baseUrl}/invoices`, request)),
      timeout(12000),
    );
  }

  getInstallmentPolicy(): Observable<InstallmentPolicy> {
    return this.http.get<InstallmentPolicy>(`${this.apiUrl}/installments/policy`).pipe(timeout(12000));
  }

  createInstallmentCheckout(request: CreatePosInstallmentCheckoutRequest): Observable<PosInstallmentCheckoutResponse> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<PosInstallmentCheckoutResponse>(`${this.baseUrl}/invoices/installment`, request)),
      timeout(15000),
    );
  }

  listInvoices(search = '', paymentMode = 'All', date = ''): Observable<PosInvoiceHistoryResponse> {
    const params: Record<string, string> = {};
    if (search.trim()) params['search'] = search.trim();
    if (paymentMode && paymentMode !== 'All') {
      params['paymentMode'] = paymentMode === 'Bank Slip' ? 'BANK_TRANSFER' : paymentMode.toUpperCase();
    }
    if (date.trim()) params['date'] = date.trim();

    return this.http
      .get<PosInvoiceHistoryResponse>(`${this.baseUrl}/invoices`, { params })
      .pipe(timeout(12000));
  }

  voidOrRefundInvoice(invoiceId: number, request: VoidRefundInvoiceRequest): Observable<PosInvoice> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<PosInvoice>(`${this.baseUrl}/invoices/${invoiceId}/void`, request)),
      timeout(12000),
    );
  }

  getTillSummary(): Observable<PosTillSummary> {
    return this.http.get<PosTillSummary>(`${this.baseUrl}/till/current`).pipe(timeout(12000));
  }

  updateTillCount(request: TillDenominationRequest): Observable<PosTillSummary> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.put<PosTillSummary>(`${this.baseUrl}/till/count`, request)),
      timeout(12000),
    );
  }

  closeTillDay(request: CloseTillDayRequest): Observable<PosTillSummary> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<PosTillSummary>(`${this.baseUrl}/till/close`, request)),
      timeout(12000),
    );
  }

  reopenTillDay(): Observable<PosTillSummary> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<PosTillSummary>(`${this.baseUrl}/till/reopen`, {})),
      timeout(12000),
    );
  }

  uploadProof(file: File, kind: 'PAYMENT_PROOF' | 'GUARANTEE_DOC' = 'PAYMENT_PROOF'): Observable<PosProofUploadResponse> {
    const fd = new FormData();
    fd.append('file', file);
    fd.append('kind', kind);
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<PosProofUploadResponse>(`${this.baseUrl}/proofs`, fd)),
      timeout(20000),
    );
  }

  listDrafts(): Observable<PosDraftBill[]> {
    return this.http.get<PosDraftBill[]>(`${this.baseUrl}/drafts`).pipe(timeout(12000));
  }

  saveDraft(request: SavePosDraftBillRequest): Observable<PosDraftBill> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<PosDraftBill>(`${this.baseUrl}/drafts`, request)),
      timeout(12000),
    );
  }

  updateDraft(draftId: number, request: SavePosDraftBillRequest): Observable<PosDraftBill> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.put<PosDraftBill>(`${this.baseUrl}/drafts/${draftId}`, request)),
      timeout(12000),
    );
  }

  approveDraftDiscount(
    draftId: number,
    discountType: 'PERCENT' | 'FIXED',
    discountValue: number,
    approvalNotes = '',
  ): Observable<PosDraftBill> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<PosDraftBill>(`${this.baseUrl}/drafts/${draftId}/approve-discount`, {
          discountType,
          discountValue,
          approvalNotes: approvalNotes.trim() || null,
        }),
      ),
      timeout(12000),
    );
  }

  returnDraft(draftId: number, notes = ''): Observable<PosDraftBill> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<PosDraftBill>(`${this.baseUrl}/drafts/${draftId}/return`, { notes: notes.trim() || null }),
      ),
      timeout(12000),
    );
  }

  cancelDraft(draftId: number): Observable<boolean> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.delete<boolean>(`${this.baseUrl}/drafts/${draftId}`)),
      timeout(12000),
    );
  }

  downloadInvoiceReceiptPdf(invoiceId: number): Observable<Blob> {
    return this.http
      .get(`${this.baseUrl}/invoices/${invoiceId}/receipt.pdf`, { responseType: 'blob' })
      .pipe(timeout(15000));
  }

  downloadTillZReportPdf(date?: string): Observable<Blob> {
    const params: Record<string, string> = {};
    if (date?.trim()) params['date'] = date.trim();
    return this.http
      .get(`${this.baseUrl}/till/z-report.pdf`, { params, responseType: 'blob' })
      .pipe(timeout(15000));
  }
}
