import { Routes } from '@angular/router';
import { authGuard, guestGuard, ownerGuard } from './core/auth/auth.guards';
import { permissionGuard } from './core/auth/permission.guard';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'splash' },
  { path: 'splash', title: 'WoodFlow', loadComponent: () => import('./features/startup/startup.component').then(m => m.StartupComponent) },
  { path: 'loading', title: 'Opening WoodFlow', data: { loading: true }, loadComponent: () => import('./features/startup/startup.component').then(m => m.StartupComponent) },
  { path: 'login', title: 'Sign In | WoodFlow', canActivate: [guestGuard], loadComponent: () => import('./features/auth/login/login.component').then(m => m.LoginComponent) },
  { path: 'forgot-password', title: 'Password Help | WoodFlow', loadComponent: () => import('./features/password-recovery/recovery-public.component').then(m => m.RecoveryPublicComponent) },
  { path: 'reset-password', title: 'Set New Password | WoodFlow', data: { resetting: true }, loadComponent: () => import('./features/password-recovery/recovery-public.component').then(m => m.RecoveryPublicComponent) },
  { path: 'initial-setup', title: 'First Owner Setup | WoodFlow', canActivate: [guestGuard], loadComponent: () => import('./features/auth/initial-setup/initial-setup.component').then(m => m.InitialSetupComponent) },
  {
    path: '',
    canActivateChild: [authGuard],
    loadComponent: () => import('./layouts/shell/shell.component').then(m => m.ShellComponent),
    children: [
      {
        path: 'users/notifications', title: 'Notifications | WoodFlow', canActivate: [ownerGuard],
        loadComponent: () => import('./features/notifications/notifications.component').then(m => m.OwnerNotificationsComponent),
      },
      {
        path: 'users/audit-logs', title: 'Audit Logs | WoodFlow', canActivate: [ownerGuard],
        loadComponent: () => import('./features/audit-logs/audit-logs.component').then(m => m.AuditLogsComponent),
      },
      {
        path: 'users/password-recovery', title: 'Password Reset Requests | WoodFlow', canActivate: [ownerGuard],
        loadComponent: () => import('./features/password-recovery/recovery-inbox.component').then(m => m.RecoveryInboxComponent),
      },
      {
        path: 'users/:userId/permissions', title: 'Assistant Access | WoodFlow', canActivate: [ownerGuard],
        loadComponent: () => import('./features/users/permissions/permissions.component').then(m => m.PermissionsComponent),
      },
      {
        path: 'users/permissions', title: 'Assistant Permissions | WoodFlow', canActivate: [ownerGuard],
        loadComponent: () => import('./features/users/permissions/permissions.component').then(m => m.PermissionsComponent),
      },
      {
        path: 'access-restricted', title: 'Access Restricted | WoodFlow',
        loadComponent: () => import('./features/users/permissions/access-restricted.component').then(m => m.AccessRestrictedComponent),
      },
      {
        path: 'users', title: 'Users & Roles | WoodFlow', canActivate: [ownerGuard],
        loadComponent: () => import('./features/users/users.component').then(m => m.UsersComponent),
      },
      {
        path: 'dashboard',
        canActivate: [permissionGuard], data: { permission: 'dashboard.view' },
        title: 'Dashboard | WoodFlow',
        loadComponent: () => import('./features/dashboard/dashboard.component').then(m => m.DashboardComponent),
      },
      {
        path: 'production',
        canActivate: [permissionGuard], data: { permission: 'production.view' },
        title: 'Workshop Carpentry & Framework | WoodFlow',
        loadComponent: () => import('./features/production/production.component').then(m => m.ProductionComponent),
      },
      {
        path: 'finishing',
        canActivate: [permissionGuard], data: { permission: 'production.view' },
        title: 'Workshop Finishing & Delivery | WoodFlow',
        loadComponent: () => import('./features/finishing/finishing-board/finishing-board.component').then(m => m.FinishingBoardComponent),
      },
      {
        path: 'inventory/add',
        canActivate: [permissionGuard], data: { permission: 'inventory.create' },
        title: 'Add Furniture Item | WoodFlow',
        loadComponent: () => import('./features/inventory/furniture-item-editor.component').then(m => m.FurnitureItemEditorComponent),
      },
      {
        path: 'inventory/edit/:id',
        canActivate: [permissionGuard], data: { permission: 'inventory.edit' },
        title: 'Edit Furniture Item | WoodFlow',
        loadComponent: () => import('./features/inventory/furniture-item-editor.component').then(m => m.FurnitureItemEditorComponent),
      },
      {
        path: 'inventory/movements',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Stock Movement Ledger | WoodFlow',
        loadComponent: () => import('./features/inventory/stock-movement-ledger.component').then(m => m.StockMovementLedgerComponent),
      },
      {
        path: 'inventory/audit',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Stock Audit & Adjustment | WoodFlow',
        loadComponent: () => import('./features/inventory/stock-audit-adjustment.component').then(m => m.StockAuditAdjustmentComponent),
      },
      {
        path: 'inventory/categories',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Category Management | WoodFlow',
        loadComponent: () => import('./features/inventory/category-management.component').then(m => m.CategoryManagementComponent),
      },
      {
        path: 'inventory/items/:id',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Showroom Item Details & SKU Tag | WoodFlow',
        loadComponent: () => import('./features/inventory/item-details-barcode.component').then(m => m.ItemDetailsBarcodeComponent),
      },
      {
        path: 'inventory/raw-materials',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Raw Stock Dashboard | WoodFlow',
        loadComponent: () => import('./features/raw-materials/raw-stock-dashboard/raw-stock-dashboard.component').then(m => m.RawStockDashboardComponent),
      },
      {
        path: 'inventory/raw-materials/new',
        canActivate: [permissionGuard], data: { permission: 'inventory.create' },
        title: 'New Material Master | WoodFlow',
        loadComponent: () => import('./features/raw-materials/material-master-editor/material-master-editor.component').then(m => m.MaterialMasterEditorComponent),
      },
      {
        path: 'inventory/raw-materials/edit/:id',
        canActivate: [permissionGuard], data: { permission: 'inventory.edit' },
        title: 'Edit Material Master | WoodFlow',
        loadComponent: () => import('./features/raw-materials/material-master-editor/material-master-editor.component').then(m => m.MaterialMasterEditorComponent),
      },
      {
        path: 'inventory/raw-materials/grn',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Restock GRN | WoodFlow',
        loadComponent: () => import('./features/raw-materials/restock-grn/restock-grn.component').then(m => m.RestockGrnComponent),
      },
      {
        path: 'inventory/raw-materials/consumption',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Workshop Consumption Log | WoodFlow',
        loadComponent: () => import('./features/raw-materials/consumption-log/consumption-log.component').then(m => m.ConsumptionLogComponent),
      },
      {
        path: 'inventory/raw-materials/reorder',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Low-Stock Reorder Queue | WoodFlow',
        loadComponent: () => import('./features/raw-materials/low-stock-reorder/low-stock-reorder.component').then(m => m.LowStockReorderComponent),
      },
      {
        path: 'inventory/suppliers',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Approved Suppliers Directory | WoodFlow',
        loadComponent: () => import('./features/raw-materials/supplier-directory/supplier-directory.component').then(m => m.SupplierDirectoryComponent),
      },
      {
        path: 'inventory/alerts',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Low-Stock Alerts & POS Trigger Monitor | WoodFlow',
        loadComponent: () => import('./features/inventory/low-stock-alerts.component').then(m => m.LowStockAlertsComponent),
      },
      {
        path: 'inventory',
        canActivate: [permissionGuard], data: { permission: 'inventory.view' },
        title: 'Finished Furniture Inventory | WoodFlow',
        loadComponent: () => import('./features/inventory/showroom-catalog.component').then(m => m.ShowroomCatalogComponent),
      },
      {
        path: 'pos/invoices',
        canActivate: [permissionGuard], data: { permission: 'sales.view' },
        title: 'Invoice History & Reprint | WoodFlow',
        loadComponent: () => import('./features/pos/invoice-history.component').then(m => m.InvoiceHistoryComponent),
      },
      {
        path: 'pos/till-closing',
        canActivate: [permissionGuard], data: { permission: 'sales.view' },
        title: 'Till Closing | WoodFlow',
        loadComponent: () => import('./features/pos/till-closing.component').then(m => m.TillClosingComponent),
      },
      {
        path: 'quotations',
        canActivate: [permissionGuard], data: { permission: 'quotations.view' },
        title: 'Custom Orders | WoodFlow',
        loadComponent: () => import('./features/custom-quotations/custom-quotations.component').then(m => m.CustomQuotationsComponent),
      },
      {
        path: 'custom-orders',
        canActivate: [permissionGuard], data: { permission: 'quotations.view' },
        title: 'Custom Orders | WoodFlow',
        loadComponent: () => import('./features/custom-quotations/custom-quotations.component').then(m => m.CustomQuotationsComponent),
      },
      {
        path: 'installments',
        canActivate: [permissionGuard], data: { permission: 'installments.view' },
        title: 'Installment Payments | WoodFlow',
        loadComponent: () => import('./features/installments/installments.component').then(m => m.InstallmentsComponent),
      },
      {
        path: 'full-payments',
        canActivate: [permissionGuard], data: { permission: 'full_payments.view' },
        title: 'Full Payments | WoodFlow',
        loadComponent: () => import('./features/full-payments/full-payments.component').then(m => m.FullPaymentsComponent),
      },
      {
        path: 'pos',
        canActivate: [permissionGuard], data: { permission: 'sales.view' },
        title: 'Counter POS / Billing | WoodFlow',
        loadComponent: () => import('./features/pos/pos-counter.component').then(m => m.PosCounterComponent),
      },
      {
        path: 'finance/advances/issue',
        title: 'Advance Issuance Form | WoodFlow',
        loadComponent: () => import('./features/finance/advance-issuance.component').then(m => m.AdvanceIssuanceComponent),
      },
      {
        path: 'finance/advances',
        title: 'Employee Advance Ledger | WoodFlow',
        loadComponent: () => import('./features/finance/advance-ledger.component').then(m => m.AdvanceLedgerComponent),
      },
      {
        path: 'finance',
        title: 'Employee Advance Ledger | WoodFlow',
        loadComponent: () => import('./features/finance/advance-ledger.component').then(m => m.AdvanceLedgerComponent),
      },
    ],
  },
  { path: '**', redirectTo: 'dashboard' },
];
