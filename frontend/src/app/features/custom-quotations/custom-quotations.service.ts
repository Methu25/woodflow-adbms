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
}
