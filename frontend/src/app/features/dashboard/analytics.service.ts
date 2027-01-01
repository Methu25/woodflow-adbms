import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_URL } from '../../core/api-url.token';

export interface DailyCashSummary {
  summaryDate: string;
  tillOpeningFloat: number;
  tillExpectedCash: number;
  tillCountedCash: number;
  tillVariance: number;
  tillStatus: string;
  posCashSales: number;
  customCashCollections: number;
  pettyCashIn: number;
  totalCashInflows: number;
  posCashRefunds: number;
  pettyCashOut: number;
  posSafeDeposits: number;
  totalCashOutflows: number;
  netCashMovement: number;
  nonCashCollections: number;
}

export interface CustomerOutstandingBalance {
  customerId: number;
  fullName: string;
  phoneNumber: string;
  whatsappNumber: string | null;
  totalCustomOrders: number;
  totalQuotationValue: number;
  totalDepositsReceived: number;
  totalBalanceDue: number;
}

export interface CustomerOutstandingResponse {
  totalOutstandingBalance: number;
  customerCount: number;
  customers: CustomerOutstandingBalance[];
}

export interface MonthlyProfitSummary {
  reportMonth: string;
  posInvoiceCount: number;
  customPaymentCount: number;
  posNetRevenue: number;
  customOrderRevenue: number;
  totalNetRevenue: number;
  materialConsumptionCogs: number;
  retailCogs: number;
  laborPayrollExpense: number;
  pettyCashOperatingExpense: number;
  totalOperatingExpenses: number;
  grossProfit: number;
  netProfit: number;
}

export interface WorkshopProgressSummary {
  totalJobs: number;
  completedJobs: number;
  pendingJobs: number;
  delayedJobs: number;
  stageDesignApproval: number;
  stageTimberCutting: number;
  stageCushioningUpholstery: number;
  stageSandingPolishing: number;
  stageQualityInspection: number;
  stageDelivery: number;
  urgentJobs: number;
  highPriorityJobs: number;
}

export interface ExecutiveDashboard {
  todayDate: string;
  currentMonth: string;
  todayCashSummary: DailyCashSummary;
  totalOutstandingBalance: number;
  outstandingCustomerCount: number;
  currentMonthProfit: MonthlyProfitSummary;
  workshopProgress: WorkshopProgressSummary;
  monthlyTrends: MonthlyProfitSummary[];
  topOutstandingCustomers: CustomerOutstandingBalance[];
}

@Injectable({ providedIn: 'root' })
export class AnalyticsService {
  private readonly http = inject(HttpClient);
  private readonly api = inject(API_URL);

  getDashboard(months = 6): Observable<ExecutiveDashboard> {
    const params = new HttpParams().set('months', months);
    return this.http.get<ExecutiveDashboard>(`${this.api}/analytics/dashboard`, { params });
  }

  refreshAnalytics(): Observable<{ refreshedAtUtc: string }> {
    return this.http.post<{ refreshedAtUtc: string }>(`${this.api}/analytics/refresh`, {});
  }

  getDailyCash(from?: string, to?: string, limit = 14): Observable<DailyCashSummary[]> {
    let params = new HttpParams().set('limit', limit);
    if (from) params = params.set('from', from);
    if (to) params = params.set('to', to);
    return this.http.get<DailyCashSummary[]>(`${this.api}/analytics/daily-cash`, { params });
  }

  getCustomerOutstanding(search?: string, limit = 25): Observable<CustomerOutstandingResponse> {
    let params = new HttpParams().set('limit', limit);
    if (search?.trim()) params = params.set('search', search.trim());
    return this.http.get<CustomerOutstandingResponse>(`${this.api}/analytics/customer-outstanding`, { params });
  }
}
