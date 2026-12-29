import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import {
  ProductionJob,
  CreateJobTicketRequest,
  ApproveDesignRequest,
  AssignCarpenterRequest,
  FrameworkChecklistRequest,
  CompleteFrameworkRequest,
  JobStageHistory,
  CraftsmanOption
} from './production.models';

@Injectable({
  providedIn: 'root'
})
export class ProductionService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = '/api/workshop';

  getJobs(stage?: string, timberType?: string, search?: string): Observable<ProductionJob[]> {
    let params = new HttpParams();
    if (stage) params = params.set('stage', stage);
    if (timberType) params = params.set('timberType', timberType);
    if (search) params = params.set('search', search);

    return this.http.get<ProductionJob[]>(`${this.baseUrl}/jobs`, { params });
  }

  getJobById(id: number): Observable<ProductionJob> {
    return this.http.get<ProductionJob>(`${this.baseUrl}/jobs/${id}`);
  }

  createJob(request: CreateJobTicketRequest): Observable<ProductionJob> {
    return this.http.post<ProductionJob>(`${this.baseUrl}/jobs`, request);
  }

  approveDesign(id: number, request: ApproveDesignRequest): Observable<ProductionJob> {
    return this.http.put<ProductionJob>(`${this.baseUrl}/jobs/${id}/design-signoff`, request);
  }

  assignCarpenter(id: number, request: AssignCarpenterRequest): Observable<ProductionJob> {
    return this.http.put<ProductionJob>(`${this.baseUrl}/jobs/${id}/assign-carpenter`, request);
  }

  updateChecklist(id: number, request: FrameworkChecklistRequest): Observable<ProductionJob> {
    return this.http.put<ProductionJob>(`${this.baseUrl}/jobs/${id}/checklist`, request);
  }

  completeFramework(id: number, request: CompleteFrameworkRequest): Observable<ProductionJob> {
    return this.http.put<ProductionJob>(`${this.baseUrl}/jobs/${id}/framework-complete`, request);
  }

  getJobHistory(id: number): Observable<JobStageHistory[]> {
    return this.http.get<JobStageHistory[]>(`${this.baseUrl}/jobs/${id}/history`);
  }

  getCraftsmen(): Observable<CraftsmanOption[]> {
    return this.http.get<CraftsmanOption[]>(`${this.baseUrl}/craftsmen`);
  }
}
