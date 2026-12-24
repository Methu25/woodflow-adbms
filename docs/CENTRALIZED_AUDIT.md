# Centralized audit verification and merge guide

## Storage and event inventory

PostgreSQL stores events in public.audit_logs. The target is the pair (entity_name, entity_id); user_id is the acting account. SQL NULL is meaningful for a missing actor or absent snapshot. The Audit Logs API is owner-only and read-only. It returns logId and nullable recordId as decimal strings to preserve BIGINT precision in JavaScript, and filters snapshot fields by entity.

| Source | Actions | Capture |
|---|---|---|
| Authentication | LOGIN_SUCCESS, LOGIN_FAILED, LOGOUT | AuthController records session decisions separately. Failed credentials have no actor or target. Rate-limited requests return before credential evaluation. Logging failure does not block login/logout. |
| users | INSERT, UPDATE | trg_users_audit_changes captures username, role, account_status and is_active; updates changing only other fields are suppressed. Initial setup can have no actor. |
| Per-account permissions and recovery | PERMISSION_CHANGED, RECOVERY_APPROVED, RECOVERY_DENIED, PASSWORD_RESET | Explicit transactional records. Per-account overrides identify the owner and affected account. Code redemption identifies the target and approving owner; the actor is NULL. |
| showroom_invoices | POS_INVOICE_CREATED, POS_INVOICE_VOIDED, POS_INVOICE_REFUNDED | Invoice insert trigger for creation. Explicit repository write in the reversal transaction for full void or partial refund. |
| pos_till_sessions | TILL_COUNT_CORRECTED, TILL_CLOSED | Update trigger compares count snapshots and classifies a transition to CLOSED once. |
| worker_advances, monthly_payroll_settlements | ADVANCE_ISSUED, ADVANCE_SETTLED, PAYROLL_SETTLEMENT_POSTED | Advance insert, first settlement transition, and settlement insert. The payroll procedure aggregates approved piecework and settles outstanding advances. |
| raw_material_receipts, raw_material_consumptions | RAW_MATERIAL_RECEIVED, RAW_MATERIAL_ISSUED | Receipt and issue inserts record material, quantity, cost, and supplier on receipt. Resulting balance changes and alerts add no central event. |
| showroom_stock_movements, finished_furniture | SHOWROOM_MANUAL_STOCK_MOVEMENT, SHOWROOM_RETAIL_PRICE_CHANGED | Movement insert gated by the MANUAL transaction marker; price update gated by a distinct price. POS deduction and reversal movements do not set the marker. |
| production_jobs | PRODUCTION_JOB_CREATED, STAGE_CHANGE | Workshop ticket insert gated by WORKSHOP_TICKET. The original stage trigger records distinct stage changes, including automatic changes with a NULL actor. |

Ten AFTER triggers call public.fn_audit_changes(). The eleventh, trg_log_stage_change, calls public.fn_trg_log_stage_change(). Row triggers receive OLD and NEW directly for each affected row and participate in the business transaction. A cursor would add iteration without improving capture, ordering, or rollback.

## Integrating a writer

1. Confirm the posting exists and identify its canonical business row. Check whether another trigger or explicit audit write already represents that operation.
2. Preserve authorization. Derive a positive account ID from the authenticated NameIdentifier or a server-verified account. Employee IDs, display names and request parameters do not establish identity.
3. Begin the business transaction and call FinancialAuditContext.SetAsync with the same Npgsql connection and transaction as the write. Account management has an equivalent local helper. Explicit security/reversal audit inserts pass the actor directly. Session logging has a separate, best-effort connection.
4. When one table mixes manual, automatic and seed writes, set a server-controlled transaction-local marker only around the intended insert and clear it before unrelated work. Keep NULL for genuinely unattributed work.
5. Keep snapshots small, use explicit keys, and coordinate the database and API allowlists. Exclude secrets and uncontrolled narrative text. Exercise duplicates, unmarked writes, exact actor/target/JSON, unchanged updates, and rollback in the dedicated test database.

## Installation and one final test cycle

For a fresh installation use database/schema.sql. For an existing database identify outstanding migrations first; do not replay the consolidated schema. Check both named 008 migrations (carpentry and finished furniture), 009 raw materials, and 010 POS prerequisites as applicable. Apply 011 users, 012 anonymous login, 013 financial, 014 raw materials, 015 showroom/BIGINT, 016 workshop creation, 017 stage actor, then 018 dependency check. 015 can rewrite and exclusively lock audit_logs; coordinate the API string-ID contract and a maintenance window. 018 runs read-only and is safe to repeat. There is no migration 019.

From the repository root, with the dedicated role's password available through a private PostgreSQL passfile:

~~~powershell
psql -X -h localhost -U woodflow_audit_tester -d woodflow_audit_automated_test -v ON_ERROR_STOP=1 -f database/migrations/018_employee_piecework_audit.sql
if ($LASTEXITCODE -ne 0) { throw 'Sandbox dependencies failed.' }
$env:WOODFLOW_RUN_AUDIT_TEST = '1'
try {
    dotnet test backend/WoodFlow.Tests -c Release --no-restore --filter 'FullyQualifiedName~PostgresFinancialAuditTests|FullyQualifiedName~ActorTests|FullyQualifiedName~AuditLogsTests|FullyQualifiedName~FinancialWritesRejectInvalidActorBeforeCallingService|FullyQualifiedName~WoodFlow.Tests.AuthApiTests|FullyQualifiedName~WoodFlow.Tests.PermissionTests|FullyQualifiedName~WoodFlow.Tests.RecoveryTests'
} finally {
    Remove-Item Env:\WOODFLOW_RUN_AUDIT_TEST -ErrorAction SilentlyContinue
}
~~~

The PostgreSQL test pins localhost, database and role, verifies server identity before writes, and rolls back. Sequences can advance. The other selected tests are isolated backend checks; they do not exercise each security repository against PostgreSQL.

## Review before merge

- Obtain security, POS, inventory, workshop, Audit Logs and shared-schema owner review. Resolve overlap against the actual target head before approval. The four historical 3A/3B/4A/4B patches were verified against the integrated source and removed during branch preparation. See [the integration guide](AUDIT_INTEGRATION_GUIDE.md) for owner action items.
- Global assistant permission-template changes in PermissionRepository.SaveAsync commit without a central event. Per-account overrides are covered. Refer this gap to the security owner.
- The POS reversal writer persists a free-text reason and camelCase status/amount fields. The reader's showroom_invoices allowlist uses invoice-row snake_case fields, so these reversal details do not display. Coordinate a minimal approved writer/reader payload with POS and Audit Logs owners; avoid exposing historical reasons in the UI.
- Finished-goods delete/restock use a legacy actor fallback outside the audited inventory postings. The audit store is not tamper-evident against privileged SQL clients. The HTTP surface offers only owner reads. Check deployment-specific database grants separately.
- Audit function and trigger definitions match the consolidated schema; this comparison does not certify all business-module prerequisites. In particular cash_counter_transactions, the carpentry sign-off trigger and the low-stock alert trigger have definitions outside the consolidated schema. Confirm dependency installation with the module owners before a fresh deployment.
- Employee master-data seeding, attendance and piecework capture, independent purchasing and delivery dispatch have no verified employee-facing writer requiring a new audit event. Do not backfill seed data or turn read paths into business events.
- Review the changed-file list for local credentials, exports, generated binaries and unrelated fixtures. Keep only rollback test fixtures. Review the sandbox results and approve the migration/API rollout before merge.

## Final sandbox verification

Migration 018 completed on woodflow_audit_automated_test as woodflow_audit_tester. The sandbox catalog showed ten enabled fn_audit_changes bindings and one enabled fn_trg_log_stage_change binding. No direct PUBLIC write grant was found on audit_logs. The combined Release test run passed all 61 selected cases with zero skips, including the guarded PostgreSQL transaction. The Phase 5 payroll fixture returned 115 from 100 salary plus 35 approved piecework minus 20 advances; the 50 unapproved credit was excluded. The Phase 6 invoice-line fixture exercised the real POS stock-deduction trigger, verified the stock decrement and ledger entry, and found no duplicate manual-stock audit event.
