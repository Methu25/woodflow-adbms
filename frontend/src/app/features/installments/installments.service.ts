import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, switchMap, timeout } from 'rxjs';
import { API_URL } from '../../core/api-url.token';
import { AuthService } from '../../core/auth/auth.service';
import {
  CustomOrderPaymentReceipt,
  InstallmentAgreementDetails,
  InstallmentPaymentConfirmation,
} from '../custom-quotations/custom-quotations.service';

export interface UniversalInstallmentSummary {
  totalAgreements: number;
  ongoingAgreements: number;
  totalOutstandingBalance: number;
  dueTodayCount: number;
  dueTodayAmount: number;
  overdueAgreements: number;
  overdueAmount: number;
  completedAgreements: number;
  cancelledAgreements: number;
  ongoingCustomAgreements: number;
  ongoingRetailAgreements: number;
  overdueCustomAgreements: number;
  overdueRetailAgreements: number;
  cancelledCustomAgreements: number;
  cancelledRetailAgreements: number;
}

export interface UniversalInstallmentCard {
  agreementId: number;
  agreementNumber: string;
  sourceType: 'CUSTOM_ORDER' | 'RETAIL_ORDER' | string;
  customOrderId: number | null;
  quotationId: number | null;
  retailInvoiceId: number | null;
  orderReference: string;
  customerId: number;
  customerName: string;
  customerPhone: string | null;
  collectionOption: 'KEEP_IN_SHOP' | 'EARLY_COLLECTION' | string;
  installmentCount: number;
  finalInstallmentTotal: number;
  totalPaid: number;
  remainingBalance: number;
  currentInstallmentNumber: number | null;
  nextDueDate: string | null;
  nextDueAmount: number;
  overdueAmount: number;
  overdueCount: number;
  dueTodayCount: number;
  agreementStatus: 'ACTIVE' | 'COMPLETED' | 'CANCELLED' | string;
  displayStatus: 'ONGOING' | 'OVERDUE' | 'COMPLETED' | 'CANCELLED' | string;
  deliveryEligible: boolean;
  deliveryConfirmed: boolean;
  progressPercent: number;
  createdAt: string;
}

export interface UniversalInstallmentWorkspace {
  summary: UniversalInstallmentSummary;
  agreements: UniversalInstallmentCard[];
}

export interface PaymentAllocationStep {
  installmentNumber: number;
  dueDate: string;
  scheduledAmount: number;
  previouslyPaid: number;
  appliedAmount: number;
  discountApplied: number;
  remainingAfter: number;
  resultingStatus: string;
}

export interface PaymentAllocationPreview {
  amountPaid: number;
  completionDiscountApplied: number;
  currentRemainingBalance: number;
  newRemainingBalance: number;
  willCompleteAgreement: boolean;
  allocations: PaymentAllocationStep[];
}

export interface UniversalAgreementDetails extends InstallmentAgreementDetails {
  retailInvoiceId?: number | null;
  orderReference?: string | null;
  displayStatus?: string;
  overdueAmount?: number;
  deliveryConfirmed?: boolean;
  deliveryConfirmedAt?: string | null;
  cancellationReason?: string | null;
  cancelledByName?: string | null;
  cancelledAt?: string | null;
  requiresRefundReview?: boolean;
  requiresProductionReview?: boolean;
  lastAdjustmentReason?: string | null;
}

export interface EditInstallmentAgreementRequest {
  guarantorName: string | null;
  guarantorPhone: string | null;
  guarantorNic: string | null;
  guarantorAddress: string | null;
  guaranteeNotes: string | null;
  collectionOption: string | null;
  chargeType: string | null;
  chargeValue: number | null;
  completionDiscountPercent: number | null;
  futureDueDates: string[] | null;
  adjustmentReason: string | null;
}

@Injectable({ providedIn: 'root' })
export class InstallmentsService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly apiBase = inject(API_URL);
  private readonly url = `${this.apiBase}/installments`;

  getWorkspace(filters: {
    sourceType: string;
    status: string;
    planCount: number | null;
    search: string;
  }): Observable<UniversalInstallmentWorkspace> {
    let params = new HttpParams();
    if (filters.sourceType && filters.sourceType !== 'ALL') params = params.set('sourceType', filters.sourceType);
    if (filters.status && filters.status !== 'ALL') params = params.set('status', filters.status);
    if (filters.planCount === 3 || filters.planCount === 6) params = params.set('planCount', String(filters.planCount));
    if (filters.search.trim()) params = params.set('search', filters.search.trim());
    return this.http.get<UniversalInstallmentWorkspace>(`${this.url}/workspace`, { params }).pipe(timeout(15000));
  }

  getAgreement(agreementId: number): Observable<UniversalAgreementDetails> {
    return this.http.get<UniversalAgreementDetails>(`${this.url}/${agreementId}`).pipe(timeout(15000));
  }

  previewAllocation(agreementId: number, amountPaid: number): Observable<PaymentAllocationPreview> {
    const params = new HttpParams().set('amountPaid', String(amountPaid));
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<PaymentAllocationPreview>(`${this.url}/${agreementId}/preview-allocation`, {}, { params }),
      ),
      timeout(15000),
    );
  }

  recordPayment(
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
      switchMap(() => this.http.post<InstallmentPaymentConfirmation>(`${this.url}/${agreementId}/payments`, form)),
      timeout(30000),
    );
  }

  editAgreement(agreementId: number, request: EditInstallmentAgreementRequest): Observable<UniversalAgreementDetails> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.put<UniversalAgreementDetails>(`${this.url}/${agreementId}`, request)),
      timeout(15000),
    );
  }

  cancelAgreement(agreementId: number, cancellationReason: string): Observable<UniversalAgreementDetails> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<UniversalAgreementDetails>(`${this.url}/${agreementId}/cancel`, { cancellationReason }),
      ),
      timeout(15000),
    );
  }

  confirmDelivery(agreementId: number): Observable<UniversalAgreementDetails> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<UniversalAgreementDetails>(`${this.url}/${agreementId}/confirm-delivery`, {})),
      timeout(15000),
    );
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
