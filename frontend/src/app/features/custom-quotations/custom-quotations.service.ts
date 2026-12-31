import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, switchMap, timeout } from 'rxjs';
import { API_URL } from '../../core/api-url.token';
import { AuthService } from '../../core/auth/auth.service';

export interface QuotationDiscountSettings {
  defaultProfitPercent: number;
  defaultDiscountPercent: number;
  assistantMaxDeltaPercent: number;
  assistantMinDiscountPercent: number;
  assistantMaxDiscountPercent: number;
  updatedAt: string;
}

export interface QuotationCustomer {
  customerId: number;
  fullName: string;
  phoneNumber: string;
  whatsappNumber: string | null;
  deliveryAddress: string | null;
}

export interface CreateQuotationCustomerRequest {
  fullName: string;
  phoneNumber: string;
  whatsappNumber: string | null;
  deliveryAddress: string | null;
}

export interface QuotationPricingBreakdown {
  rawMoratuwaCost: number;
  deliveryCost: number;
  finishingCost: number;
  otherCosts: number;
  totalEstimatedCost: number;
  profitPercent: number;
  priceAfterProfit: number;
  taxPercent: number;
  taxAmount: number;
  discountPercent: number;
  discountAmount: number;
  suggestedSellingPrice: number;
  agreedPrice: number | null;
}

export interface CustomQuotation {
  quotationId: number;
  quotationNumber: string;
  customerId: number;
  customerName: string;
  primaryPhone: string;
  whatsappNumber: string | null;
  deliveryAddress: string | null;
  secondaryPhone: string | null;
  representativeName: string | null;
  customerNotes: string | null;
  furnitureCategory: string;
  itemName: string;
  timberType: string;
  furnitureDescription: string;
  quantity: number;
  dimensionsSpec: string | null;
  designNotes: string | null;
  hasSketch: boolean;
  sketchFileName: string | null;
  sketchUrl: string | null;
  pricing: QuotationPricingBreakdown;
  quotationStatus: 'DRAFT' | 'PRICE_AGREED' | 'CONVERTED' | 'CANCELLED';
  createdByName: string | null;
  linkedOrderId: number | null;
  linkedOrderNumber: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface SaveCustomQuotationRequest {
  customerName: string;
  primaryPhone: string;
  secondaryPhone: string | null;
  whatsappNumber: string | null;
  deliveryAddress: string | null;
  representativeName: string | null;
  customerNotes: string | null;
  furnitureCategory: string;
  itemName: string;
  timberType: string;
  furnitureDescription: string;
  quantity: number;
  dimensionsSpec: string | null;
  designNotes: string | null;
  rawMoratuwaCost: number;
  deliveryCost: number;
  finishingCost: number;
  otherCosts: number;
  profitPercent: number;
  taxPercent: number;
  discountPercent: number;
  agreedPrice: number | null;
  quotationStatus: 'DRAFT' | 'PRICE_AGREED' | 'CANCELLED';
}

export interface QuotationSummaryCounts {
  monthlyConfirmedOrdersCount: number;
  draftCount: number;
  priceAgreedCount: number;
  convertedCount: number;
  cancelledCount: number;
}

export interface CustomOrderPaymentReceipt {
  depositId: number;
  receiptNumber: string;
  orderId: number;
  orderNumber: string;
  quotationId: number;
  quotationNumber: string;
  customerName: string;
  customerPhone: string | null;
  customerWhatsapp: string | null;
  finalOrderTotal: number;
  amountPaid: number;
  remainingBalance: number;
  paymentMethod: 'CASH' | 'CARD' | 'BANK_TRANSFER' | string;
  paymentType: string;
  paymentStatus: string;
  orderStatus: string;
  referenceNumber: string | null;
  paymentDate: string;
  recordedByUserId: number | null;
  recordedByName: string;
  hasProofImage: boolean;
  proofFileName: string | null;
  proofUrl: string | null;
  linkedJobId: number | null;
  linkedJobTicketNo: string | null;
  linkedJobStage: string | null;
  whatsappStatus: 'READY' | 'SENT' | 'FAILED' | 'UNAVAILABLE' | string;
  whatsappShareUrl: string | null;
  whatsappNotice: string | null;
  wasDuplicate: boolean;
}

export interface QuotationWorkspaceContext {
  quotations: CustomQuotation[];
  summary: QuotationSummaryCounts;
  discountSettings: QuotationDiscountSettings;
  categories: string[];
  timberTypes: string[];
}

export interface InstallmentPolicy {
  defaultChargeType: 'PERCENT' | 'FIXED';
  defaultChargeValue: number;
  defaultCompletionDiscountPercent: number;
  minInitialPaymentPercent: number;
  updatedAt: string;
}

export interface InstallmentScheduleItem {
  scheduleItemId: number;
  installmentNumber: number;
  dueDate: string;
  scheduledAmount: number;
  paidAmount: number;
  discountAppliedAmount: number;
  remainingAmount: number;
  itemStatus: 'PENDING' | 'PARTIAL' | 'PAID' | string;
  paidAt: string | null;
  lastDepositId: number | null;
}

export interface InstallmentAgreementDetails {
  agreementId: number;
  agreementNumber: string;
  sourceType: string;
  orderId: number;
  orderNumber: string;
  quotationId: number;
  quotationNumber: string;
  customerId: number;
  customerName: string;
  customerPhone: string | null;
  customerWhatsapp: string | null;
  isTrustedCustomer: boolean;
  guarantorName: string;
  guarantorPhone: string;
  guarantorNic: string;
  guarantorAddress: string;
  guaranteeNotes: string | null;
  hasGuaranteeDocument: boolean;
  guaranteeFileName: string | null;
  guaranteeDocumentUrl: string | null;
  approvedByUserId: number;
  approvedByName: string;
  approvedAt: string;
  collectionOption: 'KEEP_IN_SHOP' | 'EARLY_COLLECTION' | string;
  installmentCount: number;
  deliveryEligible: boolean;
  originalAgreedPrice: number;
  chargeType: 'PERCENT' | 'FIXED' | string;
  chargeValue: number;
  additionalChargeAmount: number;
  finalInstallmentTotal: number;
  minInitialPaymentAmount: number;
  initialPaymentAmount: number;
  completionDiscountPercent: number;
  completionDiscountAmount: number;
  completionDiscountApplied: boolean;
  nextCompletionDiscountAvailable: number;
  finalAmountDueAfterDiscount: number;
  agreementStatus: 'ACTIVE' | 'COMPLETED' | 'CANCELLED' | string;
  totalPaid: number;
  remainingBalance: number;
  orderStatus: string;
  paymentStatus: string;
  linkedJobId: number | null;
  linkedJobTicketNo: string | null;
  linkedJobStage: string | null;
  createdAt: string;
  schedule: InstallmentScheduleItem[];
  payments: CustomOrderPaymentReceipt[];
}

export interface InstallmentPaymentConfirmation {
  receipt: CustomOrderPaymentReceipt;
  agreement: InstallmentAgreementDetails;
  completionDiscountApplied: number;
  wasDuplicate: boolean;
}

@Injectable({ providedIn: 'root' })
export class CustomQuotationsService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly apiBase = inject(API_URL);
  private readonly url = `${this.apiBase}/quotations`;

  getWorkspace(status: string, search: string): Observable<QuotationWorkspaceContext> {
    let params = new HttpParams();
    if (status && status !== 'ALL') params = params.set('status', status);
    if (search.trim()) params = params.set('search', search.trim());
    return this.http.get<QuotationWorkspaceContext>(this.url, { params }).pipe(timeout(15000));
  }

  getById(id: number): Observable<CustomQuotation> {
    return this.http.get<CustomQuotation>(`${this.url}/${id}`).pipe(timeout(15000));
  }

  create(request: SaveCustomQuotationRequest): Observable<CustomQuotation> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<CustomQuotation>(this.url, request)),
      timeout(15000),
    );
  }

  update(id: number, request: SaveCustomQuotationRequest): Observable<CustomQuotation> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.put<CustomQuotation>(`${this.url}/${id}`, request)),
      timeout(15000),
    );
  }

  deleteDraft(id: number): Observable<void> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.delete<void>(`${this.url}/${id}`)),
      timeout(15000),
    );
  }

  uploadSketch(id: number, file: File): Observable<CustomQuotation> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<CustomQuotation>(`${this.url}/${id}/sketch`, form)),
      timeout(30000),
    );
  }

  updateDiscountSettings(
    defaultProfitPercent: number,
    defaultDiscountPercent: number,
    assistantMaxDeltaPercent: number,
  ): Observable<QuotationDiscountSettings> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.put<QuotationDiscountSettings>(`${this.url}/discount-settings`, {
          defaultProfitPercent,
          defaultDiscountPercent,
          assistantMaxDeltaPercent,
        }),
      ),
      timeout(15000),
    );
  }

  searchCustomers(search: string): Observable<QuotationCustomer[]> {
    let params = new HttpParams();
    if (search.trim()) params = params.set('search', search.trim());
    return this.http.get<QuotationCustomer[]>(`${this.url}/customers`, { params }).pipe(timeout(15000));
  }

  createCustomer(request: CreateQuotationCustomerRequest): Observable<QuotationCustomer> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<QuotationCustomer>(`${this.url}/customers`, request)),
      timeout(15000),
    );
  }

  payInFull(
    quotationId: number,
    amountPaid: number,
    paymentMethod: 'CASH' | 'CARD' | 'BANK_TRANSFER',
    paymentReceivedConfirmed: boolean,
    referenceNumber: string | null,
    idempotencyKey: string,
    receiptFile: File | null,
  ): Observable<CustomOrderPaymentReceipt> {
    const form = new FormData();
    form.append('amountPaid', String(amountPaid));
    form.append('paymentMethod', paymentMethod);
    form.append('paymentReceivedConfirmed', String(paymentReceivedConfirmed));
    if (referenceNumber && referenceNumber.trim()) form.append('referenceNumber', referenceNumber.trim());
    form.append('idempotencyKey', idempotencyKey);
    if (receiptFile) form.append('receiptFile', receiptFile, receiptFile.name);

    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<CustomOrderPaymentReceipt>(`${this.url}/${quotationId}/pay-full`, form)),
      timeout(30000),
    );
  }

  getPaymentReceipt(quotationId: number): Observable<CustomOrderPaymentReceipt> {
    return this.http.get<CustomOrderPaymentReceipt>(`${this.url}/${quotationId}/payment`).pipe(timeout(15000));
  }

  retryWhatsApp(depositId: number, markSent = false): Observable<CustomOrderPaymentReceipt> {
    const params = new HttpParams().set('markSent', String(markSent));
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<CustomOrderPaymentReceipt>(
          `${this.apiBase}/custom-orders/receipts/${depositId}/whatsapp-retry`,
          {},
          { params },
        ),
      ),
      timeout(15000),
    );
  }

  getInstallmentPolicy(): Observable<InstallmentPolicy> {
    return this.http.get<InstallmentPolicy>(`${this.apiBase}/installments/policy`).pipe(timeout(15000));
  }

  updateInstallmentPolicy(policy: {
    defaultChargeType: 'PERCENT' | 'FIXED';
    defaultChargeValue: number;
    defaultCompletionDiscountPercent: number;
    minInitialPaymentPercent: number;
  }): Observable<InstallmentPolicy> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.put<InstallmentPolicy>(`${this.apiBase}/installments/policy`, policy)),
      timeout(15000),
    );
  }

  createInstallmentAgreement(
    quotationId: number,
    payload: {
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
      completionDiscountPercent: number;
      dueDates: string[];
      initialPaymentAmount: number;
      paymentMethod: 'CASH' | 'CARD' | 'BANK_TRANSFER';
      paymentReceivedConfirmed: boolean;
      referenceNumber: string | null;
      idempotencyKey: string;
      guaranteeFile: File | null;
      receiptFile: File | null;
    },
  ): Observable<InstallmentPaymentConfirmation> {
    const form = new FormData();
    form.append('isTrustedCustomer', String(payload.isTrustedCustomer));
    form.append('guarantorName', payload.guarantorName);
    form.append('guarantorPhone', payload.guarantorPhone);
    form.append('guarantorNic', payload.guarantorNic);
    form.append('guarantorAddress', payload.guarantorAddress);
    if (payload.guaranteeNotes?.trim()) form.append('guaranteeNotes', payload.guaranteeNotes.trim());
    form.append('collectionOption', payload.collectionOption);
    form.append('installmentCount', String(payload.installmentCount));
    form.append('chargeType', payload.chargeType);
    form.append('chargeValue', String(payload.chargeValue));
    form.append('completionDiscountPercent', String(payload.completionDiscountPercent));
    form.append('dueDatesJson', JSON.stringify(payload.dueDates));
    form.append('initialPaymentAmount', String(payload.initialPaymentAmount));
    form.append('paymentMethod', payload.paymentMethod);
    form.append('paymentReceivedConfirmed', String(payload.paymentReceivedConfirmed));
    if (payload.referenceNumber?.trim()) form.append('referenceNumber', payload.referenceNumber.trim());
    form.append('idempotencyKey', payload.idempotencyKey);
    if (payload.guaranteeFile) form.append('guaranteeFile', payload.guaranteeFile, payload.guaranteeFile.name);
    if (payload.receiptFile) form.append('receiptFile', payload.receiptFile, payload.receiptFile.name);

    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<InstallmentPaymentConfirmation>(`${this.url}/${quotationId}/installment-agreement`, form),
      ),
      timeout(30000),
    );
  }

  getInstallmentAgreement(quotationId: number): Observable<InstallmentAgreementDetails> {
    return this.http
      .get<InstallmentAgreementDetails>(`${this.url}/${quotationId}/installment-agreement`)
      .pipe(timeout(15000));
  }

  recordInstallmentPayment(
    agreementId: number,
    payload: {
      amountPaid: number;
      paymentMethod: 'CASH' | 'CARD' | 'BANK_TRANSFER';
      paymentReceivedConfirmed: boolean;
      referenceNumber: string | null;
      idempotencyKey: string;
      receiptFile: File | null;
    },
  ): Observable<InstallmentPaymentConfirmation> {
    const form = new FormData();
    form.append('amountPaid', String(payload.amountPaid));
    form.append('paymentMethod', payload.paymentMethod);
    form.append('paymentReceivedConfirmed', String(payload.paymentReceivedConfirmed));
    if (payload.referenceNumber?.trim()) form.append('referenceNumber', payload.referenceNumber.trim());
    form.append('idempotencyKey', payload.idempotencyKey);
    if (payload.receiptFile) form.append('receiptFile', payload.receiptFile, payload.receiptFile.name);

    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<InstallmentPaymentConfirmation>(
          `${this.apiBase}/custom-orders/installments/${agreementId}/payments`,
          form,
        ),
      ),
      timeout(30000),
    );
  }
}
