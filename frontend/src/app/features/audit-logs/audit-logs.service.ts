import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';

export interface AuditEvent {
  logId: string; createdAt: string | null; actorName: string | null; actorId: number | null;
  action: string; entity: string; recordId: string | null;
  before: Record<string, string> | null; after: Record<string, string> | null;
}

@Injectable({ providedIn: 'root' })
export class AuditLogsService {
  private readonly http = inject(HttpClient);
  list(params: Record<string, string | number | boolean>) {
    return this.http.get<{events: AuditEvent[], hasNext: boolean}>('/api/audit-logs', { params });
  }
}
