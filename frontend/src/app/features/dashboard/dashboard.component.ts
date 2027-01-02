import { CommonModule, DecimalPipe } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { catchError, finalize, forkJoin, of, switchMap } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import {
  AnalyticsService,
  CustomerOutstandingBalance,
  DailyCashSummary,
  ExecutiveDashboard,
  MonthlyProfitSummary,
  SalesCategoryPerformance,
  SalesOverview,
  SalesPaymentMethod,
  SalesProductPerformance,
  SalesTrendPoint,
} from './analytics.service';

interface WorkshopStageBar {
  label: string;
  count: number;
  pct: number;
  tone: string;
}

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [CommonModule, FormsModule, DecimalPipe],
  templateUrl: './dashboard.component.html',
  styleUrl: './dashboard.component.scss',
})
export class DashboardComponent implements OnInit {
  private readonly auth = inject(AuthService);
  private readonly analytics = inject(AnalyticsService);

  readonly user = this.auth.user;
  readonly isOwner = computed(() => this.auth.user()?.role === 'OWNER');

  readonly activeTab = signal<'executive' | 'sales'>('executive');
  readonly loading = signal<boolean>(false);
  readonly error = signal<string | null>(null);
  readonly monthsWindow = signal<number>(6);
  readonly cashFrom = signal<string>('');
  readonly cashTo = signal<string>('');
  readonly customerSearch = signal<string>('');

  readonly dashboard = signal<ExecutiveDashboard | null>(null);
  readonly dailyCashRows = signal<DailyCashSummary[]>([]);
  readonly outstandingCustomers = signal<CustomerOutstandingBalance[]>([]);
  readonly totalOutstanding = signal<number>(0);
  readonly outstandingCount = signal<number>(0);

  readonly salesLoading = signal<boolean>(false);
  readonly salesFrom = signal<string>('');
  readonly salesTo = signal<string>('');
  readonly salesGranularity = signal<'daily' | 'monthly'>('daily');
  readonly salesSortBy = signal<'revenue' | 'quantity'>('revenue');
  readonly salesOverview = signal<SalesOverview | null>(null);
  readonly salesProducts = signal<SalesProductPerformance[]>([]);
  readonly salesCategories = signal<SalesCategoryPerformance[]>([]);
  readonly salesTrends = signal<SalesTrendPoint[]>([]);
  readonly salesPaymentMethods = signal<SalesPaymentMethod[]>([]);

  readonly maxSalesTrendValue = computed<number>(() => {
    const rows = this.salesTrends();
    if (!rows.length) return 1;
    return Math.max(
      ...rows.flatMap((r) => [Math.abs(r.netRetailSales), Math.abs(r.cashCollectedTotal)]),
      1,
    );
  });

  readonly chronologicalTrends = computed<MonthlyProfitSummary[]>(() => {
    const items = this.dashboard()?.monthlyTrends ?? [];
    return [...items].reverse();
  });

  readonly maxTrendValue = computed<number>(() => {
    const rows = this.chronologicalTrends();
    if (!rows.length) return 1;
    const maxVal = Math.max(
      ...rows.flatMap((r) => [
        Math.abs(r.totalNetRevenue),
        Math.abs(r.totalOperatingExpenses),
        Math.abs(r.netProfit),
      ]),
      1,
    );
    return maxVal;
  });

  readonly workshopStages = computed<WorkshopStageBar[]>(() => {
    const wp = this.dashboard()?.workshopProgress;
    if (!wp) return [];
    const total = Math.max(wp.pendingJobs, 1);
    const items = [
      { label: 'Design Approval', count: wp.stageDesignApproval, tone: '#075b91' },
      { label: 'Timber & Framework', count: wp.stageTimberCutting, tone: '#1d4ed8' },
      { label: 'Cushioning & Upholstery', count: wp.stageCushioningUpholstery, tone: '#7c3aed' },
      { label: 'Sanding & Polishing', count: wp.stageSandingPolishing, tone: '#b45309' },
      { label: 'Quality Inspection', count: wp.stageQualityInspection, tone: '#0f766e' },
      { label: 'Ready / Delivery', count: wp.stageDelivery, tone: '#067647' },
    ];
    return items.map((s) => ({
      ...s,
      pct: Math.round((s.count / total) * 100),
    }));
  });

  ngOnInit(): void {
    if (this.isOwner()) {
      this.loadAll(false);
      this.loadSales();
    }
  }

  switchTab(tab: 'executive' | 'sales'): void {
    this.activeTab.set(tab);
    if (tab === 'sales' && !this.salesOverview() && !this.salesLoading()) {
      this.loadSales();
    }
  }

  loadSales(): void {
    if (!this.isOwner()) return;
    if (this.salesFrom() && this.salesTo() && this.salesFrom() > this.salesTo()) {
      this.error.set('Sales start date must be on or before end date.');
      return;
    }

    this.salesLoading.set(true);
    this.error.set(null);

    const from = this.salesFrom() || undefined;
    const to = this.salesTo() || undefined;

    forkJoin({
      overview: this.analytics.getSalesOverview(from, to),
      products: this.analytics.getSalesProducts(from, to, this.salesSortBy(), 10),
      categories: this.analytics.getSalesCategories(from, to),
      trends: this.analytics.getSalesTrends(this.salesGranularity(), from, to),
      payments: this.analytics.getSalesPaymentMethods(from, to),
    })
      .pipe(
        catchError((err) => {
          this.error.set(err?.error?.message ?? 'Unable to load sales performance analytics.');
          return of(null);
        }),
        finalize(() => this.salesLoading.set(false)),
      )
      .subscribe((res) => {
        if (!res) return;
        this.salesOverview.set(res.overview);
        this.salesProducts.set(res.products);
        this.salesCategories.set(res.categories);
        this.salesTrends.set(res.trends);
        this.salesPaymentMethods.set(res.payments);
      });
  }

  onSalesGranularityChange(granularity: 'daily' | 'monthly'): void {
    this.salesGranularity.set(granularity);
    this.loadSales();
  }

  onSalesSortChange(sortBy: 'revenue' | 'quantity'): void {
    this.salesSortBy.set(sortBy);
    this.loadSales();
  }

  clearSalesFilter(): void {
    this.salesFrom.set('');
    this.salesTo.set('');
    this.loadSales();
  }

  salesBarHeightPct(value: number): number {
    if (!value) return 0;
    const max = this.maxSalesTrendValue();
    return Math.min(100, Math.max(4, Math.round((Math.abs(value) / max) * 100)));
  }

  loadAll(forceRefresh = false): void {
    if (!this.isOwner()) return;
    if (this.cashFrom() && this.cashTo() && this.cashFrom() > this.cashTo()) {
      this.error.set('Start date must be on or before end date.');
      return;
    }

    this.loading.set(true);
    this.error.set(null);

    const data$ = forkJoin({
      dash: this.analytics.getDashboard(this.monthsWindow()),
      cash: this.analytics.getDailyCash(this.cashFrom() || undefined, this.cashTo() || undefined, 14),
      outstanding: this.analytics.getCustomerOutstanding(this.customerSearch() || undefined, 25),
    });

    const request$ = forceRefresh
      ? this.auth.refreshCsrf().pipe(
          switchMap(() => this.analytics.refreshAnalytics()),
          switchMap(() => data$),
        )
      : data$;

    request$
      .pipe(
        catchError((err) => {
          this.error.set(err?.error?.message ?? 'Unable to load executive analytics right now.');
          return of(null);
        }),
        finalize(() => this.loading.set(false)),
      )
      .subscribe((res) => {
        if (!res) return;
        this.dashboard.set(res.dash);
        this.dailyCashRows.set(res.cash);
        this.outstandingCustomers.set(res.outstanding.customers);
        this.totalOutstanding.set(res.outstanding.totalOutstandingBalance);
        this.outstandingCount.set(res.outstanding.customerCount);
      });
  }

  onMonthsChange(months: number): void {
    this.monthsWindow.set(months);
    this.loadAll(false);
  }

  applyCashFilter(): void {
    this.loadAll(false);
  }

  clearCashFilter(): void {
    this.cashFrom.set('');
    this.cashTo.set('');
    this.loadAll(false);
  }

  searchOutstanding(): void {
    if (!this.isOwner()) return;
    this.analytics.getCustomerOutstanding(this.customerSearch() || undefined, 25).subscribe({
      next: (res) => {
        this.outstandingCustomers.set(res.customers);
        this.totalOutstanding.set(res.totalOutstandingBalance);
        this.outstandingCount.set(res.customerCount);
      },
      error: (err) => {
        this.error.set(err?.error?.message ?? 'Failed to filter customer balances.');
      },
    });
  }

  barHeightPct(value: number): number {
    if (!value) return 0;
    const max = this.maxTrendValue();
    return Math.min(100, Math.max(4, Math.round((Math.abs(value) / max) * 100)));
  }

  formatLkr(value: number | null | undefined): string {
    const v = value ?? 0;
    const sign = v < 0 ? '-' : '';
    const abs = Math.abs(v).toLocaleString('en-LK', {
      minimumFractionDigits: 2,
      maximumFractionDigits: 2,
    });
    return `${sign}LKR ${abs}`;
  }
}
