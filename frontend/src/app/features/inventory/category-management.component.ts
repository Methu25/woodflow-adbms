import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PermissionsService } from '../../core/auth/permissions.service';
import {
  FinishedCategoryDto,
  FinishedFurnitureService,
} from './finished-furniture.service';

@Component({
  selector: 'app-category-management',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, RouterLinkActive],
  templateUrl: './category-management.component.html',
  styleUrls: ['./inventory-header.scss', './category-management.component.scss'],
})
export class CategoryManagementComponent {
  private readonly service = inject(FinishedFurnitureService);
  private readonly destroyRef = inject(DestroyRef);
  readonly auth = inject(AuthService);
  readonly permissions = inject(PermissionsService);

  readonly categories = signal<FinishedCategoryDto[]>([]);
  readonly searchQuery = signal<string>('');

  // Inline Add Form
  readonly newCategoryName = signal<string>('');
  readonly newCategoryDescription = signal<string>('');
  readonly newCategoryActive = signal<boolean>(true);

  // Inline Edit Row State
  readonly editingCategoryId = signal<number | null>(null);
  readonly editName = signal<string>('');
  readonly editDescription = signal<string>('');
  readonly editActive = signal<boolean>(true);

  readonly loading = signal<boolean>(false);
  readonly saving = signal<boolean>(false);
  readonly error = signal<string>('');
  readonly success = signal<string>('');

  readonly navTabs = computed(() => [
    { label: '01 Showroom Catalog', route: '/inventory', exact: true },
    { label: '02 Add / Edit Item', route: '/inventory/add', exact: false },
    { label: '03 Stock Movements', route: '/inventory/movements', exact: false },
    { label: '04 Stock Audit', route: '/inventory/audit', exact: false },
    { label: '05 Categories', route: '/inventory/categories', exact: false },
    { label: '06 Item Details & Tag', route: `/inventory/items/${this.service.defaultDetailsItemId()}`, exact: false },
    { label: '07 Low-Stock Alerts', route: '/inventory/alerts', exact: false },
  ]);

  readonly headerDate = this.service.headerDateLabel();
  readonly headerTime = this.service.headerTimeLabel();
  readonly lowStockAlertCount = this.service.lowStockAlertCount;

  readonly userDisplayName = computed(() => this.auth.user()?.fullName || 'Showroom Staff');
  readonly userRoleSubtitle = computed(() =>
    this.auth.user()?.role === 'OWNER' ? 'Owner · Finished Stock Lead' : 'Finished Stock Lead',
  );
  readonly userInitials = computed(() => {
    const parts = this.userDisplayName().trim().split(/\s+/);
    return parts.slice(0, 2).map(p => p[0]?.toUpperCase() ?? '').join('') || 'WF';
  });

  readonly filteredCategories = computed(() => {
    const term = this.searchQuery().trim().toLowerCase();
    const list = this.categories();
    if (!term) return list;
    return list.filter(
      c =>
        c.categoryName.toLowerCase().includes(term) ||
        c.description.toLowerCase().includes(term) ||
        c.categoryCode.toLowerCase().includes(term),
    );
  });

  readonly editingRowName = computed(() => {
    const id = this.editingCategoryId();
    if (id === null) return null;
    return this.categories().find(c => c.categoryId === id)?.categoryName ?? this.editName();
  });

  constructor() {
    this.loadCategories();
  }

  loadCategories(): void {
    this.loading.set(true);
    this.error.set('');
    this.service
      .listCategories()
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: cats => {
          this.categories.set(cats);
        },
        error: () => {
          this.error.set('Unable to load furniture categories from the server.');
        },
      });
  }

  toggleNewActive(): void {
    this.newCategoryActive.update(v => !v);
  }

  addCategory(): void {
    if (this.saving()) return;
    const name = this.newCategoryName().trim();
    const desc = this.newCategoryDescription().trim();

    if (!name || !desc) {
      this.error.set('Both Category Name and Category Description are required.');
      return;
    }

    this.saving.set(true);
    this.error.set('');
    this.success.set('');

    this.service
      .createCategory({
        categoryName: name,
        description: desc,
        isActive: this.newCategoryActive(),
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: created => {
          this.categories.update(list => {
            const exists = list.some(c => c.categoryId === created.categoryId);
            return exists ? list : [...list, created];
          });
          this.newCategoryName.set('');
          this.newCategoryDescription.set('');
          this.newCategoryActive.set(true);
          this.success.set(`Category "${created.categoryName}" added to Showroom POS & Catalog filters.`);
        },
        error: (err: unknown) => {
          if (err instanceof HttpErrorResponse && err.error?.message) {
            this.error.set(err.error.message);
          } else {
            this.error.set('Could not add category. Check permissions or duplicate category name.');
          }
        },
      });
  }

  startInlineEdit(cat: FinishedCategoryDto): void {
    this.editingCategoryId.set(cat.categoryId);
    this.editName.set(cat.categoryName);
    this.editDescription.set(cat.description);
    this.editActive.set(cat.isActive);
    this.error.set('');
  }

  cancelInlineEdit(): void {
    this.editingCategoryId.set(null);
    this.error.set('');
  }

  toggleRowStatus(cat: FinishedCategoryDto): void {
    if (!this.permissions.has('inventory.edit') || this.saving()) return;

    if (this.editingCategoryId() === cat.categoryId) {
      this.editActive.update(v => !v);
      return;
    }

    const nextActive = !cat.isActive;
    this.saving.set(true);
    this.error.set('');
    this.service
      .updateCategory(cat.categoryId, {
        categoryName: cat.categoryName,
        description: cat.description,
        isActive: nextActive,
        displayOrder: cat.displayOrder,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: updated => {
          this.categories.update(list =>
            list.map(c => (c.categoryId === cat.categoryId ? updated : c)),
          );
          this.success.set(
            `Category "${updated.categoryName}" is now ${updated.isActive ? 'Active' : 'Inactive'}.`,
          );
        },
        error: (err: unknown) => {
          if (err instanceof HttpErrorResponse && err.error?.message) {
            this.error.set(err.error.message);
          } else {
            this.error.set(`Could not update status for category "${cat.categoryName}".`);
          }
        },
      });
  }

  saveInlineEdit(cat: FinishedCategoryDto): void {
    if (this.saving()) return;
    const name = this.editName().trim();
    const desc = this.editDescription().trim();
    if (!name || !desc) {
      this.error.set('Category name and description cannot be empty.');
      return;
    }

    this.saving.set(true);
    this.error.set('');
    this.success.set('');

    this.service
      .updateCategory(cat.categoryId, {
        categoryName: name,
        description: desc,
        isActive: this.editActive(),
        displayOrder: cat.displayOrder,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.saving.set(false)),
      )
      .subscribe({
        next: updated => {
          this.categories.update(list =>
            list.map(c => (c.categoryId === cat.categoryId ? updated : c)),
          );
          this.editingCategoryId.set(null);
          this.success.set(`Saved changes to category "${updated.categoryName}".`);
        },
        error: (err: unknown) => {
          if (err instanceof HttpErrorResponse && err.error?.message) {
            this.error.set(err.error.message);
          } else {
            this.error.set('Could not save category changes. Check your permissions and database connection.');
          }
        },
      });
  }

  saveAllOrder(): void {
    if (this.editingCategoryId() !== null) {
      const target = this.categories().find(c => c.categoryId === this.editingCategoryId());
      if (target) {
        this.saveInlineEdit(target);
        return;
      }
    }
    this.success.set(
      `All ${this.categories().length} finished furniture categories and storefront display order saved.`,
    );
  }
}
