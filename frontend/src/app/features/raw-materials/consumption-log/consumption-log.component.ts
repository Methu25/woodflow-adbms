import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { catchError, finalize, forkJoin, of } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { PermissionsService } from '../../../core/auth/permissions.service';
import {
  ConsumptionRecord,
  RawMaterialItem,
  RawMaterialsService,
} from '../services/raw-materials.service';

type StockStatus = 'CRITICAL' | 'LOW STOCK' | 'HEALTHY';
type TriggerImpact = 'DEDUCTED' | 'LOW TRIGGERED' | 'CRITICAL ALERT';
type ImpactFilter = 'ALL' | TriggerImpact;

@Component({
  selector: 'app-consumption-log',
  standalone: true,
  imports: [CommonModule, RouterLink],
  templateUrl: './consumption-log.component.html',
  styleUrls: ['../raw-materials-header.scss', './consumption-log.component.scss'],
})
export class ConsumptionLogComponent implements OnInit {
  private readonly service = inject(RawMaterialsService);
  private readonly auth = inject(AuthService);
  private readonly permissions = inject(PermissionsService);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);

  readonly impactFilters: readonly ImpactFilter[] = ['ALL', 'DEDUCTED', 'LOW TRIGGERED', 'CRITICAL ALERT'];

  readonly materials = signal<RawMaterialItem[]>([]);
  readonly consumptions = signal<ConsumptionRecord[]>([]);

  readonly loading = signal<boolean>(false);
  readonly submitting = signal<boolean>(false);
  readonly errorMessage = signal<string | null>(null);
  readonly successBanner = signal<ConsumptionRecord | null>(null);
  readonly ledgerSearch = signal<string>('');
  readonly impactFilter = signal<ImpactFilter>('ALL');

  readonly selectedMaterialId = signal<number | null>(null);
  readonly jobId = signal<string>('');
  readonly quantityIssued = signal<number>(1);
  readonly artisanName = signal<string>('Senior Artisan');
  readonly notes = signal<string>('');

  readonly canIssue = computed(() => this.permissions.has('inventory.edit'));

  readonly selectedMaterial = computed<RawMaterialItem | null>(() => {
    const id = this.selectedMaterialId();
    if (!id) return null;
    return this.materials().find(m => m.materialId === id) ?? null;
  });

  readonly isInsufficientStock = computed<boolean>(() => {
    const mat = this.selectedMaterial();
    if (!mat) return false;
    return this.quantityIssued() > mat.quantityOnHand;
  });

  readonly projectedOnHand = computed<number>(() => {
    const mat = this.selectedMaterial();
    if (!mat) return 0;
    return Math.max(0, mat.quantityOnHand - Math.max(0, this.quantityIssued()));
  });

  readonly projectedStatus = computed<StockStatus>(() => {
    const mat = this.selectedMaterial();
    if (!mat) return 'HEALTHY';
    return this.computeStatus(this.projectedOnHand(), mat.reorderLevel);
  });

  readonly projectedTriggerImpact = computed<TriggerImpact>(() => {
    const status = this.projectedStatus();
    if (status === 'CRITICAL') return 'CRITICAL ALERT';
    if (status === 'LOW STOCK') return 'LOW TRIGGERED';
    return 'DEDUCTED';
  });

  readonly willFireLowStockTrigger = computed<boolean>(() => {
    const mat = this.selectedMaterial();
    if (!mat || this.isInsufficientStock() || this.quantityIssued() <= 0) return false;
    return this.projectedStatus() !== 'HEALTHY';
  });

  readonly issuedCostLkr = computed<number>(() => {
    const mat = this.selectedMaterial();
    if (!mat) return 0;
    return Math.max(0, this.quantityIssued()) * mat.unitCost;
  });

  readonly projectedValuationLkr = computed<number>(() => {
    const mat = this.selectedMaterial();
    if (!mat) return 0;
    return this.projectedOnHand() * mat.unitCost;
  });

  readonly totalIssuesCount = computed<number>(() => this.consumptions().length);

  readonly totalUnitsIssued = computed<number>(() =>
    this.consumptions().reduce((sum, c) => sum + c.quantityIssued, 0),
  );

  readonly triggeredAlertsCount = computed<number>(() =>
    this.consumptions().filter(c => c.triggerImpact !== 'DEDUCTED').length,
  );

  readonly lowStockSkuCount = computed<number>(() =>
    this.materials().filter(m => m.stockStatus !== 'HEALTHY').length,
  );

  readonly filteredConsumptions = computed<ConsumptionRecord[]>(() => {
    const term = this.ledgerSearch().trim().toLowerCase();
    const filter = this.impactFilter();
    return this.consumptions().filter(c => {
      if (filter !== 'ALL' && c.triggerImpact !== filter) return false;
      if (!term) return true;
      return (
        c.jobId.toLowerCase().includes(term) ||
        c.materialCode.toLowerCase().includes(term) ||
        c.materialName.toLowerCase().includes(term) ||
        c.artisanName.toLowerCase().includes(term) ||
        (c.notes ?? '').toLowerCase().includes(term) ||
        c.triggerImpact.toLowerCase().includes(term)
      );
    });
  });

  ngOnInit(): void {
    this.permissions.refresh().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ error: () => {} });

    const userFullName = this.auth.user()?.fullName?.trim();
    if (userFullName) {
      this.artisanName.set(userFullName);
    }

    this.loadData(true);
  }

  refreshData(): void {
    this.errorMessage.set(null);
    this.loadData(false);
  }

  onMaterialChange(event: Event): void {
    const raw = (event.target as HTMLSelectElement).value;
    const parsed = raw ? Number(raw) : NaN;
    if (!Number.isInteger(parsed) || parsed <= 0) {
      this.selectedMaterialId.set(null);
      return;
    }
    this.selectedMaterialId.set(parsed);
  }

  onJobIdChange(event: Event): void {
    this.jobId.set((event.target as HTMLInputElement).value.toUpperCase());
  }

  onQtyChange(event: Event): void {
    const v = parseFloat((event.target as HTMLInputElement).value);
    this.quantityIssued.set(Number.isFinite(v) ? Math.max(0, v) : 0);
  }

  onArtisanChange(event: Event): void {
    this.artisanName.set((event.target as HTMLInputElement).value);
  }

  onNotesChange(event: Event): void {
    this.notes.set((event.target as HTMLTextAreaElement).value);
  }

  onLedgerSearch(event: Event): void {
    this.ledgerSearch.set((event.target as HTMLInputElement).value);
  }

  selectImpactFilter(filter: ImpactFilter): void {
    this.impactFilter.set(filter);
  }

  resetForm(): void {
    this.errorMessage.set(null);
    this.successBanner.set(null);
    this.jobId.set('');
    this.quantityIssued.set(1);
    this.notes.set('');

    const userFullName = this.auth.user()?.fullName?.trim();
    this.artisanName.set(userFullName || 'Senior Artisan');
  }

  impactPillClass(impact: string): string {
    if (impact === 'CRITICAL ALERT') return 'CRITICAL';
    if (impact === 'LOW TRIGGERED') return 'LOW';
    return 'HEALTHY';
  }

  impactLabel(impact: string): string {
    if (impact === 'ALL') return 'All';
    if (impact === 'CRITICAL ALERT') return 'Critical Low';
    if (impact === 'LOW TRIGGERED') return 'Low Stock';
    if (impact === 'DEDUCTED') return 'Normal';
    return impact;
  }

  onSubmit(event: Event): void {
    event.preventDefault();
    this.errorMessage.set(null);
    this.successBanner.set(null);

    if (!this.canIssue()) {
      this.errorMessage.set('You do not have inventory.edit permission to issue raw materials.');
      return;
    }

    const material = this.selectedMaterial();
    if (!material) {
      this.errorMessage.set('Please select a raw material SKU to issue.');
      return;
    }

    const trimmedJobId = this.jobId().trim();
    if (!trimmedJobId) {
      this.errorMessage.set('Workshop Job Reference (e.g. JOB-FRAME-109) is required.');
      return;
    }

    const qty = this.quantityIssued();
    if (!Number.isFinite(qty) || qty <= 0) {
      this.errorMessage.set('Quantity issued must be greater than zero.');
      return;
    }

    if (qty > material.quantityOnHand) {
      this.errorMessage.set(
        `Insufficient stock for ${material.materialCode}. Available: ${material.quantityOnHand.toFixed(2)} ${material.unitOfMeasure}, Requested: ${qty.toFixed(2)} ${material.unitOfMeasure}.`,
      );
      return;
    }

    const artisan = this.artisanName().trim();
    if (!artisan) {
      this.errorMessage.set('Artisan / Carpenter name is required.');
      return;
    }

    this.submitting.set(true);

    this.service
      .issueMaterial({
        jobId: trimmedJobId,
        materialId: material.materialId,
        quantityIssued: qty,
        artisanName: artisan,
        notes: this.notes().trim() || undefined,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.submitting.set(false)),
      )
      .subscribe({
        next: (issued) => {
          this.successBanner.set(issued);
          this.notes.set('');
          this.loadData(false);
        },
        error: (err: unknown) => {
          this.errorMessage.set(this.extractErrorMessage(err, 'Failed to issue raw material to workshop job.'));
        },
      });
  }

  private loadData(applyQuerySelection: boolean): void {
    this.loading.set(true);

    forkJoin({
      materials: this.service.listCatalog().pipe(
        catchError((err: unknown) => {
          this.errorMessage.set(this.extractErrorMessage(err, 'Failed to load raw material catalog.'));
          return of([] as RawMaterialItem[]);
        }),
      ),
      consumptions: this.service.listConsumptions(50).pipe(
        catchError((err: unknown) => {
          if (!this.errorMessage()) {
            this.errorMessage.set(this.extractErrorMessage(err, 'Failed to load workshop consumption ledger.'));
          }
          return of([] as ConsumptionRecord[]);
        }),
      ),
    })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe(({ materials, consumptions }) => {
        this.materials.set(materials);
        this.consumptions.set(consumptions);

        if (applyQuerySelection) {
          this.applyInitialQueryDefaults(materials);
        } else if (this.selectedMaterialId() && materials.length > 0) {
          const stillExists = materials.some(m => m.materialId === this.selectedMaterialId());
          if (!stillExists) {
            this.applyInitialQueryDefaults(materials);
          }
        }
      });
  }

  private applyInitialQueryDefaults(materials: RawMaterialItem[]): void {
    const qp = this.route.snapshot.queryParamMap;
    const rawJobId = qp.get('jobId')?.trim();
    if (rawJobId) {
      this.jobId.set(rawJobId.toUpperCase());
    }

    if (materials.length === 0) return;

    const rawMatId = qp.get('materialId');
    const parsedMatId = rawMatId ? Number(rawMatId) : NaN;
    if (Number.isInteger(parsedMatId) && parsedMatId > 0 && materials.some(m => m.materialId === parsedMatId)) {
      this.selectedMaterialId.set(parsedMatId);
      return;
    }

    const firstWithStock = materials.find(m => m.quantityOnHand > 0) ?? materials[0];
    if (firstWithStock) {
      this.selectedMaterialId.set(firstWithStock.materialId);
    }
  }

  private computeStatus(onHand: number, reorder: number): StockStatus {
    if (onHand <= reorder * 0.5) return 'CRITICAL';
    if (onHand <= reorder) return 'LOW STOCK';
    return 'HEALTHY';
  }

  private extractErrorMessage(err: unknown, fallback: string): string {
    if (err instanceof HttpErrorResponse) {
      if (err.status === 403) {
        return 'You do not have permission to issue materials.';
      }
      if (err.status === 503) {
        return 'Service is temporarily unavailable. Please try again.';
      }
      if (err.error && typeof err.error === 'object' && 'message' in err.error && typeof err.error.message === 'string') {
        return err.error.message;
      }
    }
    return fallback;
  }
}
