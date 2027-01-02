import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Observable, switchMap, tap, timeout } from 'rxjs';
import { API_URL } from '../../core/api-url.token';
import { AuthService } from '../../core/auth/auth.service';

export type StockStatus = 'IN_STOCK' | 'LOW_STOCK' | 'OUT_OF_STOCK';

export interface FinishedFurnitureItem {
  productId: number;
  skuCode: string;
  barcode: string;
  itemName: string;
  category: string;
  categoryCode: string;
  primaryWoodType: string;
  retailPrice: number;
  currentStock: number;
  minReorderLevel: number;
  stockStatus: StockStatus;
  dimensionsFinish: string;
  descriptionNotes: string;
  showroomZone: string;
  imageKey: string;
  isActive: boolean;
  restockRequested: boolean;
  restockRequestedQty: number;
  workshopStatusLabel: string | null;
  createdAt: string | null;
}

export interface CategorySummaryCount {
  categoryName: string;
  count: number;
}

export interface FinishedCatalogResponse {
  items: FinishedFurnitureItem[];
  totalActiveSkus: number;
  categoryCounts: CategorySummaryCount[];
}

export interface UpsertFinishedFurnitureRequest {
  skuCode: string;
  barcode: string;
  itemName: string;
  category: string;
  primaryWoodType: string;
  retailPrice: number;
  minReorderLevel: number;
  currentStock: number;
  dimensionsFinish: string;
  descriptionNotes: string;
  showroomZone?: string;
  imageKey?: string;
  isActive?: boolean;
}

export interface StockMovementDto {
  movementId: number;
  movementCode: string;
  productId: number;
  skuCode: string;
  itemName: string;
  movementType: string;
  movementLabel: string;
  quantityChanged: number;
  stockBefore: number;
  stockAfter: number;
  referenceId: string;
  performedByName: string;
  notes: string | null;
  createdAt: string;
}

export interface StockMovementLedgerResponse {
  movements: StockMovementDto[];
  totalCount: number;
  inboundCount: number;
  salesOutCount: number;
  auditAdjustmentCount: number;
}

export interface RecordStockMovementRequest {
  productId: number;
  movementType: string;
  quantityChanged: number;
  referenceId?: string;
  notes?: string;
}

export interface AuditAdjustmentItemRequest {
  productId: number;
  physicalCount: number;
  reason: string;
}

export interface ApplyStockAuditRequest {
  sessionCode: string;
  items: AuditAdjustmentItemRequest[];
}

export interface StockAuditSessionResultDto {
  sessionCode: string;
  adjustedItemsCount: number;
  netVariance: number;
  appliedAt: string;
  updatedItems: FinishedFurnitureItem[];
}

export interface FinishedCategoryDto {
  categoryId: number;
  categoryCode: string;
  categoryName: string;
  description: string;
  isActive: boolean;
  displayOrder: number;
  skuCount: number;
}

export interface CreateCategoryRequest {
  categoryName: string;
  description: string;
  isActive: boolean;
}

export interface UpdateCategoryRequest {
  categoryName: string;
  description: string;
  isActive: boolean;
  displayOrder?: number;
}

export interface FinishedFurnitureAvailabilityDto {
  productId: number;
  skuCode: string;
  barcode: string;
  itemName: string;
  category: string;
  retailPrice: number;
  currentStock: number;
  minReorderLevel: number;
  isAvailableForPos: boolean;
  posLocked: boolean;
  triggerName: string;
}

export interface LowStockAlertItemDto {
  productId: number;
  skuCode: string;
  itemName: string;
  category: string;
  primaryWoodType: string;
  retailPrice: number;
  currentStock: number;
  minReorderLevel: number;
  alertStatus: string;
  alertLabel: string;
  lastTriggerReference: string;
  lastTriggerSummary: string;
  suggestedRestockQty: number;
  restockRequested: boolean;
  workshopActionLabel: string;
}

export interface LowStockAlertsResponseDto {
  outOfStockCount: number;
  belowMinReorderCount: number;
  pendingWorkshopUnits: number;
  activeRestockTickets: number;
  autoDeductionsToday: number;
  alerts: LowStockAlertItemDto[];
}

export interface RequestWorkshopRestockRequest {
  productId: number;
  restockQty: number;
  isUrgent?: boolean;
}

@Injectable({ providedIn: 'root' })
export class FinishedFurnitureService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly baseUrl = `${inject(API_URL)}/finished-goods`;

  readonly lowStockAlertCount = signal<number>(0);
  readonly defaultDetailsItemId = signal<number>(1);

  headerDateLabel(): string {
    return new Date().toLocaleDateString('en-GB', {
      weekday: 'short',
      day: '2-digit',
      month: 'short',
      year: 'numeric',
    });
  }

  headerTimeLabel(): string {
    return `${new Date().toLocaleTimeString('en-US', {
      hour: '2-digit',
      minute: '2-digit',
      hour12: true,
    })} · Main Showroom`;
  }

  listCatalog(category = 'All', search = '', includeInactive = false): Observable<FinishedCatalogResponse> {
    const params: Record<string, string> = {};
    if (category && category !== 'All') params['category'] = category;
    if (search.trim()) params['search'] = search.trim();
    if (includeInactive) params['includeInactive'] = 'true';

    return this.http.get<FinishedCatalogResponse>(this.baseUrl, { params }).pipe(
      timeout(12000),
      tap(res => {
        if ((!category || category === 'All') && !search.trim() && !includeInactive) {
          if (res.items.length > 0) {
            this.defaultDetailsItemId.set(res.items[0].productId);
          }
          const alertCount = res.items.filter(
            i => i.currentStock <= i.minReorderLevel || i.restockRequested,
          ).length;
          this.lowStockAlertCount.set(alertCount);
        }
      }),
    );
  }

  getById(productId: number): Observable<FinishedFurnitureItem> {
    return this.http.get<FinishedFurnitureItem>(`${this.baseUrl}/${productId}`).pipe(
      timeout(12000),
      tap(item => {
        if (item.productId > 0) {
          this.defaultDetailsItemId.set(item.productId);
        }
      }),
    );
  }

  getAvailabilityBySku(skuCode: string): Observable<FinishedFurnitureAvailabilityDto> {
    return this.http
      .get<FinishedFurnitureAvailabilityDto>(`${this.baseUrl}/${encodeURIComponent(skuCode)}/availability`)
      .pipe(timeout(12000));
  }

  createItem(request: UpsertFinishedFurnitureRequest): Observable<FinishedFurnitureItem> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<FinishedFurnitureItem>(this.baseUrl, request)),
      timeout(12000),
    );
  }

  updateItem(productId: number, request: UpsertFinishedFurnitureRequest): Observable<FinishedFurnitureItem> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.put<FinishedFurnitureItem>(`${this.baseUrl}/${productId}`, request)),
      timeout(12000),
    );
  }

  deleteItem(productId: number): Observable<void> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.delete<void>(`${this.baseUrl}/${productId}`)),
      timeout(12000),
    );
  }

  listMovements(
    productId: number | null = null,
    filterType = 'ALL',
    fromIso: string | null = null,
    toIso: string | null = null,
  ): Observable<StockMovementLedgerResponse> {
    const params: Record<string, string> = {};
    if (productId !== null && productId > 0) params['productId'] = String(productId);
    if (filterType && filterType !== 'ALL') params['filterType'] = filterType;
    if (fromIso) params['from'] = fromIso;
    if (toIso) params['to'] = toIso;

    return this.http.get<StockMovementLedgerResponse>(`${this.baseUrl}/movements`, { params }).pipe(
      timeout(12000),
    );
  }

  recordMovement(request: RecordStockMovementRequest): Observable<StockMovementDto> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<StockMovementDto>(`${this.baseUrl}/movements`, request)),
      timeout(12000),
    );
  }

  applyStockAudit(request: ApplyStockAuditRequest): Observable<StockAuditSessionResultDto> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<StockAuditSessionResultDto>(`${this.baseUrl}/audit`, request)),
      timeout(12000),
    );
  }

  listCategories(): Observable<FinishedCategoryDto[]> {
    return this.http.get<FinishedCategoryDto[]>(`${this.baseUrl}/categories`).pipe(timeout(12000));
  }

  createCategory(request: CreateCategoryRequest): Observable<FinishedCategoryDto> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<FinishedCategoryDto>(`${this.baseUrl}/categories`, request)),
      timeout(12000),
    );
  }

  updateCategory(categoryId: number, request: UpdateCategoryRequest): Observable<FinishedCategoryDto> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.put<FinishedCategoryDto>(`${this.baseUrl}/categories/${categoryId}`, request)),
      timeout(12000),
    );
  }

  listLowStockAlerts(filter = 'ALL'): Observable<LowStockAlertsResponseDto> {
    const params: Record<string, string> = {};
    if (filter && filter !== 'ALL') params['filter'] = filter;

    return this.http.get<LowStockAlertsResponseDto>(`${this.baseUrl}/alerts`, { params }).pipe(
      timeout(12000),
      tap(res => {
        if (!filter || filter === 'ALL') {
          this.lowStockAlertCount.set(res.alerts.length);
        }
      }),
    );
  }

  requestWorkshopRestock(request: RequestWorkshopRestockRequest): Observable<FinishedFurnitureItem> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<FinishedFurnitureItem>(`${this.baseUrl}/alerts/restock`, request)),
      timeout(12000),
    );
  }

  requestBatchRestock(): Observable<{ updatedCount: number; message: string }> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.post<{ updatedCount: number; message: string }>(`${this.baseUrl}/alerts/batch-restock`, {}),
      ),
      timeout(12000),
    );
  }
}
