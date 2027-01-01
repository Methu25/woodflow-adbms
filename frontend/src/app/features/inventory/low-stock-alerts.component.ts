import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PermissionsService } from '../../core/auth/permissions.service';
import {
  FinishedFurnitureService,
  LowStockAlertItemDto,
} from './finished-furniture.service';

export type AlertFilterTab = 'ALL' | 'OUT_OF_STOCK' | 'LOW_STOCK' | 'RESTOCK_REQUESTED';

@Component({
  selector: 'app-low-stock-alerts',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, RouterLinkActive],
  templateUrl: './low-stock-alerts.component.html',
  styleUrls: ['./inventory-header.scss', './low-stock-alerts.component.scss'],
})
export class LowStockAlertsComponent {
  private readonly service = inject(FinishedFurnitureService);
  private readonly destroyRef = inject(DestroyRef);
  readonly auth = inject(AuthService);
  readonly permissions = inject(PermissionsService);

  readonly allAlerts = signal<LowStockAlertItemDto[]>([]);
  readonly outOfStockCount = signal<number>(0);
  readonly belowMinReorderCount = signal<number>(0);
  readonly pendingWorkshopUnits = signal<number>(0);
  readonly activeRestockTickets = signal<number>(0);
  readonly autoDeductionsToday = signal<number>(0);

  readonly activeFilter = signal<AlertFilterTab>('ALL');
  readonly searchQuery = signal<string>('');
  readonly loading = signal<boolean>(false);
  readonly busyId = signal<number | null>(null);
  readonly batchBusy = signal<boolean>(false);
  readonly notice = signal<string>('');
  readonly error = signal<string>('');

  readonly navTabs = computed(() => [
    { label: '01 Showroom Catalog', route: '/inventory', exact: true },
    { label: '02 Add / Edit Item', route: '/inventory/add', exact: false },
    { label: '03 Stock Movements', route: '/inventory/movements', exact: false },
    { label: '04 Stock Audit', route: '/inventory/audit', exact: false },
    { label: '05 Categories', route: '/inventory/categories', exact: false },
    { label: '06 Item Details & Tag', route: `/inventory/items/${this.service.defaultDetailsItemId()}`, exact: false },
    { label: '07 Low-Stock Alerts', route: '/inventory/alerts', exact: false },
  ]);

  readonly headerDate = this.service.headerDateLabel();
  readonly headerTime = this.service.headerTimeLabel();
  readonly lowStockAlertCount = this.service.lowStockAlertCount;

  readonly userDisplayName = computed(() => this.auth.user()?.fullName || 'Showroom Staff');
  readonly userRoleSubtitle = computed(() =>
    this.auth.user()?.role === 'OWNER' ? 'Owner · Finished Stock Lead' : 'Finished Stock Lead',
  );
  readonly userInitials = computed(() => {
    const parts = this.userDisplayName().trim().split(/\s+/);
    return parts.slice(0, 2).map(p => p[0]?.toUpperCase() ?? '').join('') || 'WF';
  });

  readonly restockRequestedCount = computed(() =>
    this.allAlerts().filter(a => a.restockRequested || a.alertStatus === 'IN_WORKSHOP').length,
  );

  readonly filteredAlerts = computed(() => {
    let list = this.allAlerts();
    const tab = this.activeFilter();
    if (tab === 'OUT_OF_STOCK') {
      list = list.filter(a => a.currentStock <= 0);
    } else if (tab === 'LOW_STOCK') {
      list = list.filter(a => a.currentStock > 0 && a.currentStock <= a.minReorderLevel);
    } else if (tab === 'RESTOCK_REQUESTED') {
      list = list.filter(a => a.restockRequested || a.alertStatus === 'IN_WORKSHOP');
    }

    const term = this.searchQuery().trim().toLowerCase();
    if (!term) return list;
    return list.filter(
      a =>
        a.itemName.toLowerCase().includes(term) ||
        a.skuCode.toLowerCase().includes(term) ||
        a.category.toLowerCase().includes(term) ||
        a.primaryWoodType.toLowerCase().includes(term),
    );
  });

  constructor() {
    this.loadAlerts();
  }

  loadAlerts(onLoaded?: () => void): void {
    this.loading.set(true);
    this.error.set('');
    this.service
      .listLowStockAlerts('ALL')
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: res => {
          const normalized = res.alerts.map(a => ({
            ...a,
            alertLabel: a.alertLabel.startsWith('●') ? a.alertLabel : `● ${a.alertLabel}`,
          }));
          this.allAlerts.set(normalized);
          this.outOfStockCount.set(res.outOfStockCount);
          this.belowMinReorderCount.set(res.belowMinReorderCount);
          this.pendingWorkshopUnits.set(res.pendingWorkshopUnits);
          this.activeRestockTickets.set(res.activeRestockTickets);
          this.autoDeductionsToday.set(res.autoDeductionsToday);
          onLoaded?.();
        },
        error: () => {
          this.error.set('Unable to load low-stock alerts from the server.');
        },
      });
  }

  setFilter(tab: AlertFilterTab): void {
    this.activeFilter.set(tab);
  }

  formatPrice(price: number): string {
    return 'Rs. ' + Math.round(price).toLocaleString('en-US');
  }

  restockQtyDisplay(item: LowStockAlertItemDto): string {
    if (item.alertStatus === 'IN_WORKSHOP' || item.workshopActionLabel.includes('Job')) {
      return `${item.suggestedRestockQty} Queued`;
    }
    return `+ ${item.suggestedRestockQty} Units`;
  }

  alertBadgeClass(item: LowStockAlertItemDto): string {
    if (item.alertStatus === 'IN_WORKSHOP') return 'status-workshop';
    if (item.currentStock <= 0 || item.alertStatus === 'OUT_OF_STOCK') return 'status-out';
    return 'status-low';
  }

  actionBtnClass(item: LowStockAlertItemDto): string {
    if (item.alertStatus === 'IN_WORKSHOP' || item.workshopActionLabel.startsWith('✓')) {
      return 'btn-action-queued';
    }
    if (item.currentStock <= 0) {
      return 'btn-action-urgent';
    }
    return 'btn-action-send';
  }

  triggerWorkshopRestock(item: LowStockAlertItemDto): void {
    if (!this.permissions.has('inventory.edit') || this.busyId() !== null) return;
    const isUrgent = item.currentStock <= 0;
    this.busyId.set(item.productId);
    this.notice.set('');
    this.error.set('');

    this.service
      .requestWorkshopRestock({
        productId: item.productId,
        restockQty: item.suggestedRestockQty,
        isUrgent,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busyId.set(null)),
      )
      .subscribe({
        next: () => {
          this.loadAlerts(() => {
            this.notice.set(
              `Restock ticket dispatched to Workshop for ${item.itemName} (${item.skuCode} · +${item.suggestedRestockQty} Units).`,
            );
          });
        },
        error: (err: unknown) => {
          if (err instanceof HttpErrorResponse && err.error?.message) {
            this.error.set(err.error.message);
          } else {
            this.error.set(`Could not submit restock request for ${item.skuCode}.`);
          }
        },
      });
  }

  syncPosAvailability(): void {
    this.notice.set('');
    this.error.set('');
    this.loadAlerts(() => {
      this.notice.set(
        `POS Counter availability synced via trg_pos_stock_deduct · ${this.outOfStockCount()} zero-stock SKU(s) currently locked on Member 1 POS Counter.`,
      );
    });
  }

  requestBatchRestock(): void {
    if (!this.permissions.has('inventory.edit') || this.batchBusy()) return;
    this.batchBusy.set(true);
    this.notice.set('');
    this.error.set('');

    this.service
      .requestBatchRestock()
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.batchBusy.set(false)),
      )
      .subscribe({
        next: res => {
          this.loadAlerts(() => {
            this.notice.set(res.message);
          });
        },
        error: (err: unknown) => {
          if (err instanceof HttpErrorResponse && err.error?.message) {
            this.error.set(err.error.message);
          } else {
            this.error.set('Could not submit batch restock request. Check your permissions and connection.');
          }
        },
      });
  }

  exportReorderSheet(): void {
    const rows = this.filteredAlerts();
    const headers = [
      'SKU',
      'Furniture Item',
      'Category',
      'Primary Wood',
      'Retail Price (LKR)',
      'Floor Stock',
      'Min Reorder Level',
      'Alert Status',
      'Last POS Deduct Trigger',
      'Suggested Restock Qty',
      'Workshop Action',
    ];
    const lines = [
      headers.join(','),
      ...rows.map(r =>
        [
          `"${r.skuCode}"`,
          `"${r.itemName.replace(/"/g, '""')}"`,
          `"${r.category}"`,
          `"${r.primaryWoodType}"`,
          r.retailPrice,
          r.currentStock,
          r.minReorderLevel,
          `"${r.alertLabel.replace('● ', '')}"`,
          `"${r.lastTriggerReference} (${r.lastTriggerSummary})"`,
          r.suggestedRestockQty,
          `"${r.workshopActionLabel}"`,
        ].join(','),
      ),
    ];

    const blob = new Blob([lines.join('\r\n')], { type: 'text/csv;charset=utf-8;' });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = `woodflow-showroom-reorder-sheet-${new Date().toISOString().slice(0, 10)}.csv`;
    link.click();
    URL.revokeObjectURL(url);
  }
}
