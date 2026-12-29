import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Observable, switchMap, tap, timeout } from 'rxjs';
import { API_URL } from '../../core/api-url.token';
import { AuthService } from '../../core/auth/auth.service';

export interface OwnerNotificationItem {
  notificationId: string;
  actorUserId: number | null;
  actorName: string;
  actionType: string;
  entityName: string;
  entityId: string | null;
  message: string;
  isRead: boolean;
  createdAt: string;
}

export interface OwnerNotificationFeed {
  unreadCount: number;
  items: OwnerNotificationItem[];
}

@Injectable({ providedIn: 'root' })
export class NotificationsService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly url = `${inject(API_URL)}/notifications`;

  readonly unreadCount = signal<number | null>(null);

  refreshUnreadCount(): void {
    this.http.get<OwnerNotificationFeed>(this.url, { params: { limit: 1 } }).pipe(timeout(15000)).subscribe({
      next: feed => this.unreadCount.set(feed.unreadCount),
      error: () => {},
    });
  }

  getFeed(limit = 50): Observable<OwnerNotificationFeed> {
    return this.http.get<OwnerNotificationFeed>(this.url, { params: { limit } }).pipe(
      tap(feed => this.unreadCount.set(feed.unreadCount)),
      timeout(15000),
    );
  }

  markRead(notificationId: string): Observable<void> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<void>(`${this.url}/${notificationId}/read`, {})),
      tap(() => this.unreadCount.update(c => (c === null ? null : Math.max(0, c - 1)))),
      timeout(15000),
    );
  }

  markAllRead(): Observable<{ markedRead: number }> {
    return this.auth.refreshCsrf().pipe(
      switchMap(() => this.http.post<{ markedRead: number }>(`${this.url}/read-all`, {})),
      tap(() => this.unreadCount.set(0)),
      timeout(15000),
    );
  }
}
