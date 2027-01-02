import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, switchMap, timeout } from 'rxjs';
import { API_URL } from '../../core/api-url.token';
import { AuthService } from '../../core/auth/auth.service';
import { CustomOrderPaymentReceipt } from '../custom-quotations/custom-quotations.service';

export interface UniversalFullPaymentsSummary {
  totalOrders: number;
  outstandingCustomOrders: number;
  outstandingRetailOrders: number;
  partiallyPaidOrders: number;
  completedOrders: number;
  totalOutstandingBalance: number;
  totalPaymentsReceived: number;
  completedCustomOrders: number;
  completedRetailOrders: number;
  cancelledCustomOrders: number;
  voidedOrRefundedRetailOrders: number;
}

export interface UniversalFullPaymentOrderCard {
  sourceType: 'CUSTOM_ORDER' | 'RETAIL_ORDER';
  sourceId: number;
  orderNumber: string;
  secondaryReference: string | null;
  customerId: number | null;
  customerName: string;
  customerPhone: string | null;
  orderDate: string;
  originalOrderTotal: number;
  totalPaid: number;
  remainingBalance: number;
  paymentStatus: string;
  orderStatus: string;
  productionStage: string | null;
  linkedJobTicketNo: string | null;
  latestPaymentDate: string | null;
  latestPaymentMethod: string | null;
  paymentCount: number;
  itemSummary: string;
  progressPercent: number;
  deliveryEligible: boolean;
  deliveryConfirmed: boolean;
  deliveryConfirmedAt: string | null;
}

export interface UniversalFullPaymentsWorkspace {
  summary: UniversalFullPaymentsSummary;
  items: UniversalFullPaymentOrderCard[];
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
}

export interface FullPaymentLineItem {
  itemName: string;
  skuOrSpec: string | null;
  quantity: number;
  unitPrice: number;
  subtotal: number;
}

export interface FullPaymentHistoryItem {
  depositId: number;
  receiptNumber: string;
  paymentDate: string;
  amountPaid: number;
  paymentMethod: string;
  paymentMethodLabel: string;
  paymentType: string;
  paymentStatus: string;
  referenceNumber: string | null;
  recordedByName: string;
  hasProofImage: boolean;
  proofFileName: string | null;
  proofUrl: string | null;
  whatsappStatus: string;
  whatsappShareUrl: string | null;
}

export interface UniversalFullPaymentOrderDetail {
  sourceType: 'CUSTOM_ORDER' | 'RETAIL_ORDER';
  sourceId: number;
  orderNumber: string;
  secondaryReference: string | null;
  customerId: number | null;
  customerName: string;
  customerPhone: string | null;
  customerWhatsapp: string | null;
  customerAddress: string | null;
  orderDate: string;
  subtotalAmount: number;
  discountAmount: number;
  originalOrderTotal: number;
  initialAdvanceAmount: number;
  totalPaid: number;
  remainingBalance: number;
  paymentStatus: string;
  orderStatus: string;
  productionStage: string | null;
  linkedJobTicketNo: string | null;
  canRecordPayment: boolean;
  paymentRestrictionReason: string | null;
  originalOrderRoute: string | null;
  items: FullPaymentLineItem[];
  payments: FullPaymentHistoryItem[];
  progressPercent: number;
  deliveryEligible: boolean;
  deliveryConfirmed: boolean;
  deliveryConfirmedAt: string | null;
}

export interface FullPaymentConfirmation {
  receipt: CustomOrderPaymentReceipt;
  orderDetail: UniversalFullPaymentOrderDetail;
  cashReceived: number;
  changeDue: number;
  wasDuplicate: boolean;
}

export interface FullPaymentFilters {
  sourceType?: string;
  paymentStatus?: string;
  paymentMethod?: string;
  search?: string;
  dateFrom?: string;
  dateTo?: string;
  page?: number;
  pageSize?: number;
}

@Injectable({ providedIn: 'root' })
export class FullPaymentsService {
  private readonly http = inject(HttpClient);
  private readonly apiUrl = inject(API_URL);
  private readonly auth = inject(AuthService);
  private readonly baseUrl = `${this.apiUrl}/full-payments`;

  getWorkspace(filters: FullPaymentFilters): Observable<UniversalFullPaymentsWorkspace> {
    let params = new HttpParams();
    if (filters.sourceType && filters.sourceType !== 'ALL') params = params.set('sourceType', filters.sourceType);
    if (filters.paymentStatus && filters.paymentStatus !== 'ALL') params = params.set('paymentStatus', filters.paymentStatus);
    if (filters.paymentMethod && filters.paymentMethod !== 'ALL') params = params.set('paymentMethod', filters.paymentMethod);
    if (filters.search?.trim()) params = params.set('search', filters.search.trim());
    if (filters.dateFrom) params = params.set('dateFrom', filters.dateFrom);
    if (filters.dateTo) params = params.set('dateTo', filters.dateTo);
    if (filters.page) params = params.set('page', String(filters.page));
    if (filters.pageSize) params = params.set('pageSize', String(filters.pageSize));

    return this.http
      .get<UniversalFullPaymentsWorkspace>(`${this.baseUrl}/workspace`, { params })
      .pipe(timeout(12000));
  }

  getOrderDetail(sourceType: string, sourceId: number): Observable<UniversalFullPaymentOrderDetail> {
    return this.http
      .get<UniversalFullPaymentOrderDetail>(`${this.baseUrl}/${sourceType}/${sourceId}`)
      .pipe(timeout(12000));
  }

  recordCustomOrderPayment(orderId: number, payload: FormData): Observable<FullPaymentConfirmation> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<FullPaymentConfirmation>(`${this.baseUrl}/custom-orders/${orderId}/payments`, payload),
      ),
      timeout(20000),
    );
  }

  recordRetailOrderPayment(invoiceId: number, payload: FormData): Observable<FullPaymentConfirmation> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<FullPaymentConfirmation>(`${this.baseUrl}/retail-orders/${invoiceId}/payments`, payload),
      ),
      timeout(20000),
    );
  }

  confirmDelivery(sourceType: string, sourceId: number): Observable<UniversalFullPaymentOrderDetail> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<UniversalFullPaymentOrderDetail>(`${this.baseUrl}/${sourceType}/${sourceId}/confirm-delivery`, {}),
      ),
      timeout(12000),
    );
  }

  retryWhatsApp(depositId: number, markSent = false): Observable<CustomOrderPaymentReceipt> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<CustomOrderPaymentReceipt>(
          `${this.baseUrl}/receipts/${depositId}/whatsapp-retry`,
          null,
          { params: { markSent: String(markSent) } },
        ),
      ),
      timeout(12000),
    );
  }

  downloadReceiptPdf(sourceType: string, sourceId: number, depositId?: number): Observable<Blob> {
    let params = new HttpParams();
    if (depositId && depositId > 0) {
      params = params.set('depositId', String(depositId));
    }
    return this.http
      .get(`${this.baseUrl}/${sourceType}/${sourceId}/receipt.pdf`, { params, responseType: 'blob' })
      .pipe(timeout(15000));
  }
}
