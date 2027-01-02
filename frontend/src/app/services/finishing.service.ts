import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, switchMap } from 'rxjs';
import { API_URL } from '../core/api-url.token';
import { AuthService } from '../core/auth/auth.service';

export interface KanbanJob {
  jobId: number;
  orderId: number;
  furnitureItem: string;
  woodType: string;
  currentStage: number;
  targetDeliveryDate: string;
  latestStatus?: string;
  assignedWorkerId?: number;
  qcPassed?: boolean;
  latestNotes?: string;
  deliveryId?: number;
  driverName?: string;
  deliveryStatus?: string;
  balanceDue?: number;
  finalBalanceCollected?: boolean;
}

@Injectable({ providedIn: 'root' })
export class FinishingService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly baseUrl = inject(API_URL);

  getKanban(): Observable<KanbanJob[]> {
    return this.http.get<KanbanJob[]>(`${this.baseUrl}/WorkshopFinishing/kanban`);
  }

  advanceStage(payload: {
    jobId: number;
    targetStage: number;
    workerId?: number;
    status: string;
    notes?: string;
    qcPassed?: boolean;
  }): Observable<{ message: string }> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<{ message: string }>(`${this.baseUrl}/WorkshopFinishing/advance`, payload)),
    );
  }

  scheduleDelivery(payload: {
    jobId: number;
    customerAddress: string;
    customerPhone: string;
    scheduledDate: string;
    driverName: string;
    lorryNumber?: string;
    balanceDue: number;
  }): Observable<{ deliveryId: number; message: string }> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<{ deliveryId: number; message: string }>(`${this.baseUrl}/Delivery/schedule`, payload)),
    );
  }

  completeDelivery(jobId: number, finalBalanceCollected: boolean): Observable<{ message: string }> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() =>
        this.http.put<{ message: string }>(`${this.baseUrl}/Delivery/${jobId}/complete`, {
          finalBalanceCollected,
        }),
      ),
    );
  }
}
