import { CommonModule } from '@angular/common';
import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { Subject, takeUntil } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PermissionsService } from '../../core/auth/permissions.service';
import { OrderTrackingService } from './order-tracking.service';
import {
  LOCATION_LABELS,
  NEXT_STAGE_LABELS,
  PRODUCTION_STAGE_LABELS,
  STAGE_LABELS,
  TrackedOrder,
  TrackedOrderDetail,
  TrackingDashboard,
  TrackingStage,
} from './order-tracking.models';

type ActiveModal = 'none' | 'details' | 'update' | 'edit' | 'cancel';

@Component({
  selector: 'app-order-tracking-dashboard',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './order-tracking-dashboard.component.html',
  styleUrl: './order-tracking-dashboard.component.scss',
})
export class OrderTrackingDashboardComponent implements OnInit, OnDestroy {
  private readonly trackingService = inject(OrderTrackingService);
  private readonly auth = inject(AuthService);
  readonly permissions = inject(PermissionsService);
  private readonly destroy$ = new Subject<void>();

  readonly isOwner = computed(() => this.auth.user()?.role === 'OWNER');
  readonly canEditTracking = computed(() => this.permissions.has('production.edit'));

  dashboard = signal<TrackingDashboard | null>(null);
  orders = signal<TrackedOrder[]>([]);
  loadingDashboard = signal(false);
  loadingOrders = signal(false);
  submitting = signal(false);

  selectedView = signal<'STAGE' | 'HISTORY' | null>(null);
  selectedStage = signal<TrackingStage | null>(null);
  searchTerm = signal('');

  errorMsg = signal('');
  successMsg = signal('');

  activeModal = signal<ActiveModal>('none');
  selectedDetail = signal<TrackedOrderDetail | null>(null);
  loadingDetail = signal(false);

  updateNextStage = signal<TrackingStage | ''>('');
  updateNote = signal('');

  editCustomerName = signal('');
  editDeliveryAddress = signal('');
  editAgreedPrice = signal<number>(0);

  cancelReason = signal('');

  readonly selectedTableTitle = computed(() => {
    const view = this.selectedView();
    if (!view) return '';
    if (view === 'HISTORY') return 'Handed Over to Finishing (Member 4) & History';
    const stage = this.selectedStage();
    return stage ? `Custom Orders — ${this.stageLabel(stage)}` : 'Custom Orders (Stages 1–2)';
  });

  ngOnInit(): void {
    this.permissions.refresh().pipe(takeUntil(this.destroy$)).subscribe({ error: () => { } });
    this.loadDashboard();
  }

  ngOnDestroy(): void {
    this.destroy$.next();
    this.destroy$.complete();
  }

  stageLabel(stage: string): string {
    return STAGE_LABELS[stage] ?? stage;
  }

  nextStageLabel(stage: string): string {
    return NEXT_STAGE_LABELS[stage] ?? this.stageLabel(stage);
  }

  locationLabel(location: string): string {
    return LOCATION_LABELS[location] ?? location;
  }

  shortLocationLabel(location: string): string {
    switch (location) {
      case 'SUPPLIER': return 'Supplier';
      case 'WORKSHOP': return 'Workshop';
      case 'SHOWROOM': return 'Showroom';
      case 'DELIVERED': return 'Delivered';
      default: return location;
    }
  }

  productionStageLabel(stage?: string): string {
    if (!stage) return 'Not linked';
    return PRODUCTION_STAGE_LABELS[stage] ?? stage;
  }

  loadDashboard(): void {
    this.loadingDashboard.set(true);
    this.errorMsg.set('');
    this.trackingService.getDashboard().pipe(takeUntil(this.destroy$)).subscribe({
      next: (data) => {
        this.dashboard.set(data);
        this.loadingDashboard.set(false);
      },
      error: (err) => {
        this.loadingDashboard.set(false);
        this.errorMsg.set(this.extractError(err, 'Unable to load tracking dashboard. Ensure migration 019 is applied.'));
      },
    });
  }

  selectStageCard(stage: TrackingStage): void {
    this.selectedView.set('STAGE');
    this.selectedStage.set(stage);
    this.loadSelectedOrders();
  }

  openHistory(): void {
    this.selectedView.set('HISTORY');
    this.selectedStage.set(null);
    this.loadSelectedOrders();
  }

  clearSelection(): void {
    this.selectedView.set(null);
    this.selectedStage.set(null);
    this.orders.set([]);
    this.searchTerm.set('');
  }

  loadSelectedOrders(): void {
    const view = this.selectedView();
    if (!view) return;

    this.loadingOrders.set(true);
    this.errorMsg.set('');

    const filters =
      view === 'HISTORY'
        ? { historyOnly: true, search: this.searchTerm() }
        : { stage: this.selectedStage() ?? undefined, search: this.searchTerm() };

    this.trackingService.getOrders(filters).pipe(takeUntil(this.destroy$)).subscribe({
      next: (rows) => {
        this.orders.set(rows);
        this.loadingOrders.set(false);
      },
      error: (err) => {
        this.loadingOrders.set(false);
        this.errorMsg.set(this.extractError(err, 'Unable to load custom orders for the selected stage.'));
      },
    });
  }

  openModal(order: TrackedOrder, mode: Exclude<ActiveModal, 'none'>): void {
    this.errorMsg.set('');
    this.successMsg.set('');
    this.activeModal.set(mode);
    this.loadingDetail.set(true);
    this.selectedDetail.set(null);

    this.trackingService.getOrderDetail(order.trackingId).pipe(takeUntil(this.destroy$)).subscribe({
      next: (detail) => {
        this.selectedDetail.set(detail);
        this.loadingDetail.set(false);

        if (mode === 'update') {
          this.updateNextStage.set(detail.allowedNextStages[0] ?? '');
          this.updateNote.set('');
        } else if (mode === 'edit') {
          this.editCustomerName.set(detail.order.customerName);
          this.editDeliveryAddress.set(detail.order.deliveryAddress);
          this.editAgreedPrice.set(detail.order.agreedPrice);
        } else if (mode === 'cancel') {
          this.cancelReason.set('');
        }
      },
      error: (err) => {
        this.loadingDetail.set(false);
        this.activeModal.set('none');
        this.errorMsg.set(this.extractError(err, 'Unable to load order details.'));
      },
    });
  }

  closeModal(): void {
    this.activeModal.set('none');
    this.selectedDetail.set(null);
  }

  submitStageUpdate(): void {
    const detail = this.selectedDetail();
    const nextStage = this.updateNextStage();
    if (!detail || !nextStage) return;

    this.submitting.set(true);
    this.errorMsg.set('');

    this.trackingService
      .updateStage(detail.order.trackingId, {
        nextStage,
        note: this.updateNote().trim() || undefined,
      })
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (updated) => {
          this.submitting.set(false);
          this.successMsg.set(
            updated.order.currentStage === 'SPRAY_FINISHING'
              ? `${updated.order.orderCode} handed over to Member 4 (Finishing).`
              : `${updated.order.orderCode} moved to ${this.stageLabel(updated.order.currentStage)}.`,
          );
          this.closeModal();
          this.loadDashboard();
          this.loadSelectedOrders();
        },
        error: (err) => {
          this.submitting.set(false);
          this.errorMsg.set(this.extractError(err, 'Failed to update tracking stage.'));
        },
      });
  }

  submitOrderEdit(): void {
    const detail = this.selectedDetail();
    if (!detail) return;

    this.submitting.set(true);
    this.errorMsg.set('');

    this.trackingService
      .editOrder(detail.order.trackingId, {
        customerName: this.editCustomerName().trim(),
        deliveryAddress: this.editDeliveryAddress().trim(),
        agreedPrice: Number(this.editAgreedPrice()),
      })
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (updated) => {
          this.submitting.set(false);
          this.successMsg.set(`${updated.order.orderCode} details updated.`);
          this.closeModal();
          this.loadSelectedOrders();
        },
        error: (err) => {
          this.submitting.set(false);
          this.errorMsg.set(this.extractError(err, 'Failed to update order details.'));
        },
      });
  }

  submitOrderCancel(): void {
    const detail = this.selectedDetail();
    if (!detail) return;

    this.submitting.set(true);
    this.errorMsg.set('');

    this.trackingService
      .cancelOrder(detail.order.trackingId, { reason: this.cancelReason().trim() || undefined })
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (updated) => {
          this.submitting.set(false);
          this.successMsg.set(`${updated.order.orderCode} cancelled and moved to History.`);
          this.closeModal();
          this.loadDashboard();
          this.loadSelectedOrders();
        },
        error: (err) => {
          this.submitting.set(false);
          this.errorMsg.set(this.extractError(err, 'Unable to cancel order.'));
        },
      });
  }

  private extractError(err: unknown, fallback: string): string {
    if (err instanceof HttpErrorResponse) {
      if (err.status === 401) return 'Your session expired. Please sign in again.';
      if (err.status === 403) return 'You do not have permission for this action.';
      if (typeof err.error?.message === 'string' && err.error.message.trim()) {
        return err.error.message;
      }
    }
    return fallback;
  }
}
