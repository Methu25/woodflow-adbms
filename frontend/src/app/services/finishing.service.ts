import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';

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
  private http = inject(HttpClient);
  private baseUrl = 'https://localhost:5001/api'; // Update to your API port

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
  }): Observable<any> {
    return this.http.post(`${this.baseUrl}/WorkshopFinishing/advance`, payload);
  }

  scheduleDelivery(payload: {
    jobId: number;
    customerAddress: string;
    customerPhone: string;
    scheduledDate: string;
    driverName: string;
    lorryNumber?: string;
    balanceDue: number;
  }): Observable<any> {
    return this.http.post(`${this.baseUrl}/Delivery/schedule`, payload);
  }

  completeDelivery(jobId: number, finalBalanceCollected: boolean): Observable<any> {
    return this.http.put(`${this.baseUrl}/Delivery/${jobId}/complete`, {
      finalBalanceCollected,
    });
  }
}
