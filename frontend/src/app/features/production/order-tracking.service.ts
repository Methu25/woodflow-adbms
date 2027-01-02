import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable, switchMap } from 'rxjs';
import { API_URL } from '../../core/api-url.token';
import { AuthService } from '../../core/auth/auth.service';
import {
  CancelTrackedOrderRequest,
  EditTrackedOrderRequest,
  TrackedOrder,
  TrackedOrderDetail,
  TrackingDashboard,
  UpdateTrackingStageRequest,
} from './order-tracking.models';

@Injectable({ providedIn: 'root' })
export class OrderTrackingService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly baseUrl = `${inject(API_URL)}/tracking`;

  getDashboard(): Observable<TrackingDashboard> {
    return this.http.get<TrackingDashboard>(`${this.baseUrl}/dashboard`);
  }

  getOrders(filters: {
    stage?: string;
    historyOnly?: boolean;
    search?: string;
  }): Observable<TrackedOrder[]> {
    let params = new HttpParams();
    if (filters.stage) params = params.set('stage', filters.stage);
    if (filters.historyOnly) params = params.set('historyOnly', 'true');
    if (filters.search?.trim()) params = params.set('search', filters.search.trim());
    return this.http.get<TrackedOrder[]>(`${this.baseUrl}/orders`, { params });
  }

  getOrderDetail(trackingId: number): Observable<TrackedOrderDetail> {
    return this.http.get<TrackedOrderDetail>(`${this.baseUrl}/orders/${trackingId}`);
  }

  updateStage(trackingId: number, request: UpdateTrackingStageRequest): Observable<TrackedOrderDetail> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.put<TrackedOrderDetail>(`${this.baseUrl}/orders/${trackingId}/stage`, request)),
    );
  }

  editOrder(trackingId: number, request: EditTrackedOrderRequest): Observable<TrackedOrderDetail> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.put<TrackedOrderDetail>(`${this.baseUrl}/orders/${trackingId}`, request)),
    );
  }

  cancelOrder(trackingId: number, request: CancelTrackedOrderRequest): Observable<TrackedOrderDetail> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<TrackedOrderDetail>(`${this.baseUrl}/orders/${trackingId}/cancel`, request)),
    );
  }
}
