import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, switchMap, timeout } from 'rxjs';
import { API_URL } from '../../core/api-url.token';
import { AuthService } from '../../core/auth/auth.service';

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
}
