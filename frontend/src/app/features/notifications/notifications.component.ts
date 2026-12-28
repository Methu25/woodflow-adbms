import { CommonModule } from '@angular/common';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { NotificationsService, OwnerNotificationItem } from './notifications.service';

type NotificationFilter = 'UNREAD' | 'READ' | 'ALL';

@Component({
  selector: 'app-owner-notifications',
  standalone: true,
  imports: [CommonModule, RouterLink],
  styles: [`
    :host { display: block; color: #073763; --line: #dcebfa; --ash: #f3f8fe; }
    * { box-sizing: border-box; }
    .page-heading, .panel-heading, .actions { display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap; }
    .page-heading { margin-bottom: 22px; }
    .eyebrow { margin: 0; font-size: 10px; font-weight: 700; letter-spacing: .08em; color: #1685c5; text-transform: uppercase; }
    h1 { margin: 6px 0; font-size: 26px; letter-spacing: -.02em; }
    p, small { color: #526b85; }
    p { margin: 4px 0; font-size: 13px; }
    button, a.btn { border: 1px solid #1685c5; border-radius: 8px; padding: 9px 14px; background: white; color: #075b91; font: inherit; font-size: 12px; font-weight: 600; cursor: pointer; text-decoration: none; }
    button:hover:not(:disabled), a.btn:hover { background: #eaf3fc; }
    button:disabled { opacity: .55; cursor: not-allowed; }
    .primary { background: linear-gradient(110deg, #1685c5, #08a9c9); color: white; border-color: transparent; }
    .primary:hover:not(:disabled) { background: #075b91; }

    .kpi-grid { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 16px; margin-bottom: 22px; }
    .kpi-card { background: white; border: 1.5px solid var(--line); border-radius: 16px; padding: 24px 20px; text-align: center; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 8px; cursor: pointer; transition: border-color .15s, box-shadow .15s, transform .15s; min-height: 148px; }
    .kpi-card:not(.selected):hover { border-color: #1685c5; box-shadow: 0 10px 22px rgba(7, 55, 99, 0.10); transform: translateY(-2px); background: #f8fbff; }
    .kpi-card.selected, .kpi-card.selected:hover { border-color: #075b91; background: linear-gradient(130deg, #075b91, #1685c5); color: white; box-shadow: 0 10px 24px rgba(7, 91, 145, 0.26); }
    .kpi-label { display: block; font-size: 15px; font-weight: 700; color: #073763; }
    .kpi-value { display: block; font-size: 46px; font-weight: 800; line-height: 1; letter-spacing: -.03em; color: #075b91; margin: 2px 0; }
    .kpi-card small { font-size: 12.5px; color: #526b85; font-weight: 500; }
    .kpi-card.selected .kpi-label, .kpi-card.selected .kpi-value { color: white; }
    .kpi-card.selected small { color: #e0f2fe; }

    .panel { background: white; border: 1px solid var(--line); border-radius: 16px; overflow: hidden; }
    .panel-heading { padding: 18px 22px; border-bottom: 1px solid var(--line); background: var(--ash); }
    .list { list-style: none; margin: 0; padding: 0; }
    .row { display: flex; justify-content: space-between; align-items: center; gap: 16px; padding: 16px 22px; border-bottom: 1px solid var(--line); }
    .row.unread { background: #f5faff; }
    .row-main { display: flex; align-items: flex-start; gap: 12px; min-width: 0; }
    .dot { width: 10px; height: 10px; border-radius: 50%; margin-top: 5px; flex-shrink: 0; background: #cbd5e1; }
    .row.unread .dot { background: #1685c5; }
    .msg { margin: 0; font-size: 13.5px; color: #073763; font-weight: 600; line-height: 1.45; }
    .meta { margin-top: 4px; font-size: 11.5px; color: #64748b; display: flex; gap: 10px; flex-wrap: wrap; }
    .empty { padding: 44px 20px; text-align: center; color: #64748b; font-size: 14px; margin: 0; }
    .badge { background: #075b91; color: white; padding: 2px 9px; border-radius: 999px; font-size: 11px; font-weight: 700; }
    @media (max-width: 780px) { .kpi-grid { grid-template-columns: 1fr; } }
  `],
  template: `
    <section>
      <header class="page-heading">
        <div>
          <p class="eyebrow">OWNER UPDATES</p>
          <h1>Notifications</h1>
          <p>Short activity alerts when team members create, update, cancel, or delete custom orders.</p>
        </div>
        <div class="actions">
          <a class="btn" routerLink="/users">← Back to Users &amp; Roles</a>
          <button type="button" (click)="load()" [disabled]="loading()">Refresh</button>
          @if (unreadCount() > 0) {
            <button type="button" class="primary" (click)="markAllRead()" [disabled]="busy()">Mark All Read</button>
          }
        </div>
      </header>

      <div class="kpi-grid">
        <button
          type="button"
          class="kpi-card"
          [class.selected]="activeFilter() === 'UNREAD'"
          (click)="activeFilter.set('UNREAD')"
        >
          <span class="kpi-label">Unread Notifications</span>
          <strong class="kpi-value">{{ unreadCount() }}</strong>
          <small>Auto-deleted after 1 month</small>
        </button>

        <button
          type="button"
          class="kpi-card"
          [class.selected]="activeFilter() === 'READ'"
          (click)="activeFilter.set('READ')"
        >
          <span class="kpi-label">Read Notifications</span>
          <strong class="kpi-value">{{ readCount() }}</strong>
          <small>Auto-deleted after 7 days</small>
        </button>

        <button
          type="button"
          class="kpi-card"
          [class.selected]="activeFilter() === 'ALL'"
          (click)="activeFilter.set('ALL')"
        >
          <span class="kpi-label">All Notifications</span>
          <strong class="kpi-value">{{ items().length }}</strong>
          <small>Recent custom order activity</small>
        </button>
      </div>

      <div class="panel">
        <div class="panel-heading">
          <strong>
            @switch (activeFilter()) {
              @case ('UNREAD') { Unread Notifications }
              @case ('READ') { Read Notifications }
              @default { All Notifications }
            }
            @if (unreadCount() > 0) {
              <span class="badge">{{ unreadCount() }} unread</span>
            }
          </strong>
          <small>Showing {{ filteredItems().length }} of {{ items().length }}</small>
        </div>

        @if (loading()) {
          <p class="empty">Loading notifications…</p>
        } @else if (error()) {
          <p class="empty" role="alert">{{ error() }}</p>
        } @else if (filteredItems().length === 0) {
          <p class="empty">
            @switch (activeFilter()) {
              @case ('UNREAD') { No unread notifications. }
              @case ('READ') { No read notifications. }
              @default { No notifications yet. }
            }
          </p>
        } @else {
          <ul class="list">
            @for (item of filteredItems(); track item.notificationId) {
              <li class="row" [class.unread]="!item.isRead">
                <div class="row-main">
                  <span class="dot" aria-hidden="true"></span>
                  <div>
                    <p class="msg">{{ item.message }}</p>
                    <div class="meta">
                      <span>Actor: <b>{{ item.actorName }}</b></span>
                      <span>{{ item.createdAt | date:'medium' }}</span>
                    </div>
                  </div>
                </div>
                <div class="actions">
                  @if (!item.isRead) {
                    <button type="button" (click)="markRead(item)" [disabled]="busy()">Mark Read</button>
                  } @else {
                    <small>Read</small>
                  }
                </div>
              </li>
            }
          </ul>
        }
      </div>
    </section>
  `,
})
export class OwnerNotificationsComponent {
  private readonly service = inject(NotificationsService);
  private readonly destroyRef = inject(DestroyRef);

  readonly items = signal<OwnerNotificationItem[]>([]);
  readonly activeFilter = signal<NotificationFilter>('UNREAD');
  readonly loading = signal<boolean>(false);
  readonly busy = signal<boolean>(false);
  readonly error = signal<string>('');

  readonly unreadCount = computed(() => this.items().filter(n => !n.isRead).length);
  readonly readCount = computed(() => this.items().filter(n => n.isRead).length);
  readonly filteredItems = computed(() => {
    const filter = this.activeFilter();
    if (filter === 'UNREAD') return this.items().filter(n => !n.isRead);
    if (filter === 'READ') return this.items().filter(n => n.isRead);
    return this.items();
  });

  constructor() {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    this.service
      .getFeed(50)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: feed => this.items.set(feed.items),
        error: () => this.error.set('Could not load notifications.'),
      });
  }

  markRead(item: OwnerNotificationItem): void {
    if (item.isRead) return;
    this.busy.set(true);
    this.service
      .markRead(item.notificationId)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busy.set(false)),
      )
      .subscribe({
        next: () => {
          this.items.update(list =>
            list.map(n => (n.notificationId === item.notificationId ? { ...n, isRead: true } : n)),
          );
        },
      });
  }

  markAllRead(): void {
    this.busy.set(true);
    this.service
      .markAllRead()
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busy.set(false)),
      )
      .subscribe({
        next: () => {
          this.items.update(list => list.map(n => ({ ...n, isRead: true })));
        },
      });
  }
}
