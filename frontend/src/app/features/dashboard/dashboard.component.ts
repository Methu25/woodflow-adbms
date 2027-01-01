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
    }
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
