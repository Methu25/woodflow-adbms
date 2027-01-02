import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, switchMap } from 'rxjs';
import { API_URL } from '../../core/api-url.token';
import { AuthService } from '../../core/auth/auth.service';

export type FinishingStage =
  | 'TIMBER_CUTTING_FRAMEWORK'
  | 'CUSHIONING_UPHOLSTERY'
  | 'SANDING_SPRAY_POLISHING'
  | 'QUALITY_INSPECTION'
  | 'DELIVERY';

export interface KanbanJob {
  jobId: number;
  jobTicketNo: string;
  orderId?: number | null;
  furnitureType: string;
  timberType: string;
  customerName: string;
  priority: string;
  currentStage: FinishingStage;
  targetDeliveryDate?: string | null;
  isCompleted: boolean;
  latestStatus?: string | null;
  assignedWorkerId?: number | null;
  qcPassed?: boolean | null;
  latestNotes?: string | null;
  lastStageUpdate?: string | null;
  deliveryId?: number | null;
  scheduledDate?: string | null;
  driverName?: string | null;
  lorryNumber?: string | null;
  deliveryStatus?: string | null;
  balanceDue?: number | null;
  finalBalanceCollected?: boolean | null;
}

export interface FinishingHistoryEntry {
  historyId: number;
  jobId: number;
  stage: string;
  assignedWorkerId?: number | null;
  status: string;
  qcPassed?: boolean | null;
  notes?: string | null;
  loggedBy?: number | null;
  loggedAt: string;
}

@Injectable({ providedIn: 'root' })
export class FinishingService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly baseUrl = inject(API_URL);

  getKanban(): Observable<KanbanJob[]> {
    return this.http.get<KanbanJob[]>(`${this.baseUrl}/WorkshopFinishing/kanban`);
  }

  getJobHistory(jobId: number): Observable<FinishingHistoryEntry[]> {
    return this.http.get<FinishingHistoryEntry[]>(`${this.baseUrl}/WorkshopFinishing/${jobId}/history`);
  }

  advanceStage(payload: {
    jobId: number;
    targetStage: FinishingStage;
    workerId?: number;
    status: 'IN_PROGRESS' | 'PASSED' | 'FAILED' | 'REWORK';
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
