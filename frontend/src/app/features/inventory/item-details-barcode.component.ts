import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink, RouterLinkActive } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PermissionsService } from '../../core/auth/permissions.service';
import {
  FinishedFurnitureItem,
  FinishedFurnitureService,
  StockMovementDto,
} from './finished-furniture.service';

export interface SkuTriggerLogRow {
  movementCode: string;
  dateTimeLabel: string;
  triggerBadgeLabel: string;
  triggerTone: 'pos' | 'workshop' | 'audit';
  deltaLabel: string;
  isPositive: boolean;
  isNeutral: boolean;
  afterLabel: string;
  reference: string;
}

@Component({
  selector: 'app-item-details-barcode',
  standalone: true,
  imports: [CommonModule, RouterLink, RouterLinkActive],
  templateUrl: './item-details-barcode.component.html',
  styleUrls: ['./inventory-header.scss', './item-details-barcode.component.scss', './item-details-right.scss'],
})
export class ItemDetailsBarcodeComponent {
  private readonly service = inject(FinishedFurnitureService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  readonly auth = inject(AuthService);
  readonly permissions = inject(PermissionsService);

  readonly item = signal<FinishedFurnitureItem | null>(null);
  readonly triggerLogs = signal<SkuTriggerLogRow[]>([]);
  readonly loading = signal<boolean>(false);
  readonly deleting = signal<boolean>(false);
  readonly error = signal<string>('');

  // 38 barcode bar widths/heights matching Figma frame 18:1693
  readonly barcodeBars: { width: number; tall: boolean }[] = [
    { width: 3, tall: true },
    { width: 2, tall: true },
    { width: 5, tall: false },
    { width: 2, tall: false },
    { width: 4, tall: false },
    { width: 2, tall: false },
    { width: 6, tall: false },
    { width: 2, tall: false },
    { width: 3, tall: false },
    { width: 5, tall: false },
    { width: 2, tall: false },
    { width: 4, tall: false },
    { width: 2, tall: false },
    { width: 3, tall: false },
    { width: 5, tall: false },
    { width: 2, tall: false },
    { width: 4, tall: false },
    { width: 2, tall: true },
    { width: 2, tall: true },
    { width: 5, tall: false },
    { width: 3, tall: false },
    { width: 2, tall: false },
    { width: 6, tall: false },
    { width: 2, tall: false },
    { width: 4, tall: false },
    { width: 3, tall: false },
    { width: 2, tall: false },
    { width: 5, tall: false },
    { width: 2, tall: false },
    { width: 4, tall: false },
    { width: 3, tall: false },
    { width: 6, tall: false },
    { width: 2, tall: false },
    { width: 4, tall: false },
    { width: 2, tall: false },
    { width: 5, tall: false },
    { width: 3, tall: true },
    { width: 2, tall: true },
  ];

  readonly navTabs = computed(() => [
    { label: '01 Showroom Catalog', route: '/inventory', exact: true },
    { label: '02 Add / Edit Item', route: '/inventory/add', exact: false },
    { label: '03 Stock Movements', route: '/inventory/movements', exact: false },
    { label: '04 Stock Audit', route: '/inventory/audit', exact: false },
    { label: '05 Categories', route: '/inventory/categories', exact: false },
    { label: '06 Item Details & Tag', route: `/inventory/items/${this.item()?.productId ?? this.service.defaultDetailsItemId()}`, exact: false },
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

  readonly displayProductId = computed(() => this.item()?.productId ?? 0);

  readonly displayTitle = computed(() => this.item()?.itemName ?? 'Loading item...');

  readonly stockStatusBadgeText = computed(() => {
    const current = this.item();
    if (!current) return 'Loading...';
    if (current.currentStock <= 0) return 'Out of Stock (0)';
    if (current.currentStock <= current.minReorderLevel) return `Low Stock (${current.currentStock})`;
    return `In Stock (${current.currentStock})`;
  });

  readonly formattedBarcodeSpaced = computed(() => {
    const raw = (this.item()?.barcode || '').replace(/\s+/g, '');
    if (raw.length === 13) {
      return `${raw[0]} ${raw.slice(1, 7)} ${raw.slice(7)}`;
    }
    return raw || '—';
  });

  readonly formattedPriceWithCents = computed(() => {
    const price = this.item()?.retailPrice ?? 0;
    return 'Rs. ' + price.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  });

  readonly formattedPriceShort = computed(() => {
    const price = this.item()?.retailPrice ?? 0;
    return 'Rs. ' + Math.round(price).toLocaleString('en-US');
  });

  readonly totalFloorValueLabel = computed(() => {
    const current = this.item();
    const stock = current?.currentStock ?? 0;
    const price = current?.retailPrice ?? 0;
    const total = stock * price;
    if (total >= 1000000) {
      return `Rs. ${(total / 1000000).toFixed(2)}M`;
    }
    return 'Rs. ' + Math.round(total).toLocaleString('en-US');
  });

  readonly reorderBufferLabel = computed(() => {
    const current = this.item();
    const stock = current?.currentStock ?? 0;
    const min = current?.minReorderLevel ?? 0;
    const diff = stock - min;
    if (diff > 0) return `Buffer: +${diff} Units Safe`;
    if (diff === 0) return 'At Reorder Threshold';
    return `Deficit: ${diff} Units Low`;
  });

  constructor() {
    this.route.paramMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(params => {
      const rawId = Number(params.get('id'));
      this.loadItemDetails(Number.isInteger(rawId) && rawId > 0 ? rawId : null);
    });
  }

  loadItemDetails(idParam: number | null): void {
    this.loading.set(true);
    this.error.set('');
    if (idParam !== null) {
      this.service
        .getById(idParam)
        .pipe(
          takeUntilDestroyed(this.destroyRef),
          finalize(() => this.loading.set(false)),
        )
        .subscribe({
          next: match => {
            this.item.set(match);
            this.loadSkuMovements(match);
          },
          error: () => {
            this.loadFirstCatalogItemFallback(idParam);
          },
        });
      return;
    }
    this.loadFirstCatalogItemFallback(null);
  }

  private loadFirstCatalogItemFallback(requestedId: number | null): void {
    this.service
      .listCatalog('All', '')
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: res => {
          const match =
            (requestedId !== null ? res.items.find(i => i.productId === requestedId) : undefined) ??
            res.items[0];
          if (match) {
            this.item.set(match);
            this.loadSkuMovements(match);
          } else {
            this.item.set(null);
            this.triggerLogs.set([]);
            this.error.set('No active finished furniture items found in the showroom catalog.');
          }
        },
        error: () => {
          this.error.set('Unable to load item details from the server.');
        },
      });
  }

  private loadSkuMovements(target: FinishedFurnitureItem): void {
    this.service
      .listMovements(target.productId, 'ALL')
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: res => {
          this.triggerLogs.set(res.movements.slice(0, 10).map(m => this.mapMovementToTriggerRow(m)));
        },
        error: () => {
          this.triggerLogs.set([]);
        },
      });
  }

  private mapMovementToTriggerRow(m: StockMovementDto): SkuTriggerLogRow {
    const d = new Date(m.createdAt);
    const dateStr = Number.isNaN(d.getTime())
      ? '13 Nov 2026 · 10:42 AM'
      : `${d.toLocaleDateString('en-GB', { day: '2-digit', month: 'short', year: 'numeric' })} · ${d.toLocaleTimeString('en-US', { hour: '2-digit', minute: '2-digit', hour12: true })}`;

    const isPos = m.movementType === 'POS_SALE';
    const isAudit = m.movementType === 'STOCK_CORRECTION';
    const isDelivery = m.movementType === 'CUSTOM_DELIVERY';
    const isReturn = m.movementType === 'SHOWROOM_RETURN';
    const badgeLabel = isPos
      ? '● POS Sale'
      : isAudit
        ? '● Stock Count Adjustment'
        : isDelivery
          ? '● Custom Delivery'
          : isReturn
            ? '● Customer Return'
            : '● Added from Workshop';

    const abs = Math.abs(m.quantityChanged);
    const unitWord = abs === 1 ? 'Unit' : 'Units';
    const deltaLabel =
      m.quantityChanged === 0
        ? '0 Units'
        : m.quantityChanged > 0
          ? `+ ${abs} ${unitWord}`
          : `- ${abs} ${unitWord}`;

    const shortRef = m.referenceId.split('·')[0].trim();

    return {
      movementCode: m.movementCode,
      dateTimeLabel: dateStr,
      triggerBadgeLabel: badgeLabel,
      triggerTone: isPos ? 'pos' : isAudit ? 'audit' : 'workshop',
      deltaLabel,
      isPositive: m.quantityChanged > 0,
      isNeutral: m.quantityChanged === 0,
      afterLabel: `${m.stockAfter} Units`,
      reference: shortRef,
    };
  }

  printPriceTag(): void {
    window.print();
  }

  editItemSpecs(): void {
    const id = this.item()?.productId;
    if (!id) return;
    void this.router.navigate(['/inventory/edit', id]);
  }

  deactivateItem(): void {
    const current = this.item();
    if (!current || this.deleting() || !this.permissions.has('inventory.delete')) return;
    const confirmed = window.confirm(
      `Deactivate "${current.itemName}" (${current.skuCode}) from the active showroom catalog? Historical stock and POS records will be preserved.`,
    );
    if (!confirmed) return;

    this.deleting.set(true);
    this.error.set('');
    this.service
      .deleteItem(current.productId)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.deleting.set(false)),
      )
      .subscribe({
        next: () => {
          void this.router.navigate(['/inventory']);
        },
        error: (err: unknown) => {
          if (err instanceof HttpErrorResponse && err.error?.message) {
            this.error.set(err.error.message);
          } else {
            this.error.set('Could not deactivate this furniture item. Check your permissions.');
          }
        },
      });
  }

  quickAuditCount(): void {
    void this.router.navigate(['/inventory/audit']);
  }
}
