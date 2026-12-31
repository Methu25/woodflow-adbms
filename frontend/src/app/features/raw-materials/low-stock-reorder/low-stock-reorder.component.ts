import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { PermissionsService } from '../../../core/auth/permissions.service';
import { LowStockQueueItem, RawMaterialsService } from '../services/raw-materials.service';

type SeverityFilter = 'ALL' | 'CRITICAL' | 'LOW';

interface SupplierDispatchGroup {
  supplierName: string;
  phone: string;
  itemCount: number;
  criticalCount: number;
  maxLeadTimeDays: number | null;
  estimatedTotalLkr: number;
}

@Component({
  selector: 'app-low-stock-reorder',
  standalone: true,
  imports: [CommonModule, RouterLink],
  templateUrl: './low-stock-reorder.component.html',
  styleUrls: ['../raw-materials-header.scss', './low-stock-reorder.component.scss'],
})
export class LowStockReorderComponent implements OnInit {
  private readonly service = inject(RawMaterialsService);
  private readonly permissions = inject(PermissionsService);
  private readonly destroyRef = inject(DestroyRef);

  readonly severityFilters: readonly SeverityFilter[] = ['ALL', 'CRITICAL', 'LOW'];

  readonly queue = signal<LowStockQueueItem[]>([]);
  readonly loading = signal<boolean>(false);
  readonly errorMessage = signal<string | null>(null);

  readonly severityFilter = signal<SeverityFilter>('ALL');
  readonly categoryFilter = signal<string>('All');
  readonly searchQuery = signal<string>('');

  readonly canCreate = computed(() => this.permissions.has('inventory.create'));
  readonly canEdit = computed(() => this.permissions.has('inventory.edit'));

  readonly categories = computed<string[]>(() => {
    const unique = Array.from(new Set(this.queue().map(item => item.category))).sort();
    return ['All', ...unique];
  });

  readonly totalAlerts = computed<number>(() => this.queue().length);

  readonly criticalCount = computed<number>(() =>
    this.queue().filter(item => item.severity === 'CRITICAL').length,
  );

  readonly lowCount = computed<number>(() =>
    this.queue().filter(item => item.severity === 'LOW').length,
  );

  readonly estimatedRestockSpendLkr = computed<number>(() =>
    this.queue().reduce((sum, item) => sum + (item.suggestedOrderQty * item.unitCost), 0),
  );

  readonly avgLeadTimeDays = computed<string>(() => {
    const withLead = this.queue().filter(item => typeof item.leadTimeDays === 'number' && item.leadTimeDays > 0);
    if (withLead.length === 0) return '0.0';
    const total = withLead.reduce((sum, item) => sum + (item.leadTimeDays ?? 0), 0);
    return (total / withLead.length).toFixed(1);
  });

  readonly filteredQueue = computed<LowStockQueueItem[]>(() => {
    const severity = this.severityFilter();
    const category = this.categoryFilter();
    const term = this.searchQuery().trim().toLowerCase();

    return this.queue().filter(item => {
      if (severity !== 'ALL' && item.severity !== severity) return false;
      if (category !== 'All' && item.category !== category) return false;
      if (!term) return true;
      return (
        item.materialCode.toLowerCase().includes(term) ||
        item.name.toLowerCase().includes(term) ||
        item.category.toLowerCase().includes(term) ||
        (item.preferredSupplierName ?? '').toLowerCase().includes(term) ||
        (item.preferredSupplierPhone ?? '').toLowerCase().includes(term)
      );
    });
  });

  readonly filteredSpendLkr = computed<number>(() =>
    this.filteredQueue().reduce((sum, item) => sum + (item.suggestedOrderQty * item.unitCost), 0),
  );

  readonly supplierGroups = computed<SupplierDispatchGroup[]>(() => {
    const map = new Map<string, SupplierDispatchGroup>();
    for (const item of this.filteredQueue()) {
      const name = item.preferredSupplierName?.trim() || 'Direct Yard / Unassigned Mill';
      const existing = map.get(name);
      const itemCost = item.suggestedOrderQty * item.unitCost;
      if (existing) {
        existing.itemCount += 1;
        if (item.severity === 'CRITICAL') existing.criticalCount += 1;
        existing.estimatedTotalLkr += itemCost;
        if (item.leadTimeDays !== undefined && item.leadTimeDays !== null) {
          existing.maxLeadTimeDays = existing.maxLeadTimeDays === null
            ? item.leadTimeDays
            : Math.max(existing.maxLeadTimeDays, item.leadTimeDays);
        }
      } else {
        map.set(name, {
          supplierName: name,
          phone: item.preferredSupplierPhone?.trim() || 'No phone on file',
          itemCount: 1,
          criticalCount: item.severity === 'CRITICAL' ? 1 : 0,
          maxLeadTimeDays: item.leadTimeDays ?? null,
          estimatedTotalLkr: itemCost,
        });
      }
    }
    return Array.from(map.values()).sort((a, b) => b.estimatedTotalLkr - a.estimatedTotalLkr);
  });

  ngOnInit(): void {
    this.permissions.refresh().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ error: () => {} });
    this.loadQueue();
  }

  refreshQueue(): void {
    this.loadQueue();
  }

  selectSeverity(filter: SeverityFilter): void {
    this.severityFilter.set(filter);
  }

  onCategoryChange(event: Event): void {
    this.categoryFilter.set((event.target as HTMLSelectElement).value);
  }

  onSearchInput(event: Event): void {
    this.searchQuery.set((event.target as HTMLInputElement).value);
  }

  stockFillPct(item: LowStockQueueItem): number {
    if (item.reorderLevel <= 0) return 0;
    const pct = (item.quantityOnHand / item.reorderLevel) * 100;
    return Math.max(0, Math.min(100, Math.round(pct)));
  }

  printReorderSheet(): void {
    window.print();
  }

  private loadQueue(): void {
    this.loading.set(true);
    this.errorMessage.set(null);

    this.service
      .getLowStockQueue()
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: (items) => {
          this.queue.set(items);
        },
        error: (err: unknown) => {
          this.errorMessage.set(this.extractErrorMessage(err, 'Failed to load low-stock reorder queue.'));
        },
      });
  }

  private extractErrorMessage(err: unknown, fallback: string): string {
    if (err instanceof HttpErrorResponse) {
      if (err.status === 403) {
        return 'Access denied: you lack the required inventory permission to view reorder alerts.';
      }
      if (err.status === 503) {
        return 'Backend service or PostgreSQL database is temporarily unavailable.';
      }
      if (err.error && typeof err.error === 'object' && 'message' in err.error && typeof err.error.message === 'string') {
        return err.error.message;
      }
    }
    return fallback;
  }
}
