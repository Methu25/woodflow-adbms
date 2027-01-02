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
  FinishedFurnitureItem,
  FinishedFurnitureService,
} from './finished-furniture.service';

export interface EditableAuditRow {
  productId: number;
  skuCode: string;
  itemName: string;
  category: string;
  systemCount: number;
  physicalCount: number;
  reason: string;
}

@Component({
  selector: 'app-stock-audit-adjustment',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, RouterLinkActive],
  templateUrl: './stock-audit-adjustment.component.html',
  styleUrls: ['./inventory-header.scss', './stock-audit-adjustment.component.scss'],
})
export class StockAuditAdjustmentComponent {
  private readonly service = inject(FinishedFurnitureService);
  private readonly destroyRef = inject(DestroyRef);
  readonly auth = inject(AuthService);
  readonly permissions = inject(PermissionsService);

  readonly sessionCode = signal<string>(
    `#AUD-${new Date().getFullYear()}-${String(new Date().getMonth() + 1).padStart(2, '0')}`,
  );
  readonly rows = signal<EditableAuditRow[]>([]);
  readonly searchQuery = signal<string>('');
  readonly loading = signal<boolean>(false);
  readonly applying = signal<boolean>(false);
  readonly error = signal<string>('');
  readonly success = signal<string>('');

  private initialSnapshot: EditableAuditRow[] = [];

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

  readonly filteredRows = computed(() => {
    const term = this.searchQuery().trim().toLowerCase();
    const all = this.rows();
    if (!term) return all;
    return all.filter(
      r =>
        r.itemName.toLowerCase().includes(term) ||
        r.skuCode.toLowerCase().includes(term) ||
        r.category.toLowerCase().includes(term) ||
        r.reason.toLowerCase().includes(term),
    );
  });

  readonly positiveStats = computed(() => {
    const pos = this.rows().filter(r => r.physicalCount - r.systemCount > 0);
    const sum = pos.reduce((acc, r) => acc + (r.physicalCount - r.systemCount), 0);
    return { count: pos.length, sum };
  });

  readonly negativeStats = computed(() => {
    const neg = this.rows().filter(r => r.physicalCount - r.systemCount < 0);
    const sum = neg.reduce((acc, r) => acc + (r.physicalCount - r.systemCount), 0);
    return { count: neg.length, sum };
  });

  readonly netVariance = computed(() =>
    this.rows().reduce((acc, r) => acc + (r.physicalCount - r.systemCount), 0),
  );

  readonly documentedReasonsCount = computed(() =>
    this.rows().filter(r => (r.physicalCount - r.systemCount !== 0) && r.reason.trim().length > 0).length,
  );

  constructor() {
    this.loadAuditItems();
  }

  loadAuditItems(): void {
    this.loading.set(true);
    this.error.set('');
    this.service
      .listCatalog('All', '')
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: res => {
          const builtRows: EditableAuditRow[] = res.items.map((item: FinishedFurnitureItem) => ({
            productId: item.productId,
            skuCode: item.skuCode,
            itemName: item.itemName,
            category: item.category,
            systemCount: item.currentStock,
            physicalCount: item.currentStock,
            reason: '',
          }));

          this.initialSnapshot = builtRows.map(r => ({ ...r }));
          this.rows.set(builtRows);
        },
        error: () => {
          this.error.set('Unable to load showroom furniture items for stock audit.');
        },
      });
  }

  onPhysicalCountChange(productId: number, value: number | string): void {
    const parsed = Math.max(0, Math.floor(Number(value) || 0));
    this.rows.update(list =>
      list.map(row => (row.productId === productId ? { ...row, physicalCount: parsed } : row)),
    );
  }

  onReasonChange(productId: number, reason: string): void {
    this.rows.update(list =>
      list.map(row => (row.productId === productId ? { ...row, reason } : row)),
    );
  }

  varianceOf(row: EditableAuditRow): number {
    return row.physicalCount - row.systemCount;
  }

  formatVariance(row: EditableAuditRow): string {
    const v = this.varianceOf(row);
    if (v === 0) return '0';
    return v > 0 ? `+${v}` : `${v}`;
  }

  varianceClass(row: EditableAuditRow): string {
    const v = this.varianceOf(row);
    if (v > 0) return 'var-positive';
    if (v < 0) return 'var-negative';
    return 'var-neutral';
  }

  resetCounts(): void {
    this.error.set('');
    this.success.set('');
    this.rows.set(
      this.initialSnapshot.map(r => ({
        ...r,
        physicalCount: r.systemCount,
        reason: '',
      })),
    );
  }

  applyAdjustments(): void {
    if (this.applying()) return;

    const changedRows = this.rows().filter(r => r.physicalCount !== r.systemCount);
    if (changedRows.length === 0) {
      this.error.set('Update at least one item’s physical count before applying adjustments.');
      return;
    }

    const missingReason = changedRows.find(r => !r.reason || !r.reason.trim());
    if (missingReason) {
      this.error.set(
        `Mandatory adjustment reason is missing for ${missingReason.itemName} (${missingReason.skuCode}).`,
      );
      return;
    }

    this.applying.set(true);
    this.error.set('');
    this.success.set('');

    this.service
      .applyStockAudit({
        sessionCode: this.sessionCode().replace('#', ''),
        items: changedRows.map(r => ({
          productId: r.productId,
          physicalCount: r.physicalCount,
          reason: r.reason.trim(),
        })),
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.applying.set(false)),
      )
      .subscribe({
        next: res => {
          this.rows.update(list =>
            list.map(row => ({
              ...row,
              systemCount: row.physicalCount,
              reason: '',
            })),
          );
          this.initialSnapshot = this.rows().map(r => ({ ...r }));
          this.success.set(
            `Session ${this.sessionCode()} applied: ${res.adjustedItemsCount} SKU adjustment(s) logged to Stock Movement Ledger (Net Variance: ${res.netVariance >= 0 ? '+' + res.netVariance : res.netVariance} Units).`,
          );
        },
        error: (err: unknown) => {
          if (err instanceof HttpErrorResponse && err.error?.message) {
            this.error.set(err.error.message);
          } else {
            this.error.set('Could not apply stock adjustments. Please check your permissions and database connection.');
          }
        },
      });
  }
}
