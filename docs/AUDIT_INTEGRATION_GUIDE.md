# WoodFlow audit integration guide

Use this guide when a new write changes money, stock, access, or a production milestone. Member 10 maintains the centralized audit integration. The business module owner controls its writer. The Audit Logs teammate controls the reader and presentation. [Team ownership and security rules](../TEAM_DEVELOPMENT_SETUP.md#9-important-do-not-modify-existing-security-implementation)

## What is already recorded

Each record in public.audit_logs has an action, an entity name and key, an optional acting user, a timestamp, and explicit before/after JSONB snapshots. The audit log ID and entity ID are BIGINT. The Audit Logs API serializes logId and nullable recordId as decimal strings so JavaScript preserves every digit. user_id identifies the actor; entity_id identifies the affected record.

| Table or logical entity | Implemented operation and event |
|---|---|
| authentication | Successful login, rejected credentials and explicit logout produce LOGIN_SUCCESS, LOGIN_FAILED and LOGOUT. Failed login uses NULL for actor and target. The controller records session events separately and tolerates an audit outage. |
| users | INSERT records account creation. UPDATE records a change to username, role, account_status or is_active. Other-only edits produce no trigger event. |
| assistant_user_permissions | A per-account permission override change produces PERMISSION_CHANGED in the permission transaction. |
| users (recovery target) | Owner resolution produces RECOVERY_APPROVED or RECOVERY_DENIED. Code redemption produces PASSWORD_RESET with a NULL actor and a known target. |
| showroom_invoices | Insert produces POS_INVOICE_CREATED. The POS reversal writer explicitly records POS_INVOICE_VOIDED or POS_INVOICE_REFUNDED in the same transaction. |
| pos_till_sessions | A changed count snapshot produces TILL_COUNT_CORRECTED. A closing transition produces TILL_CLOSED. |
| worker_advances; monthly_payroll_settlements | Advance insert and first settlement produce ADVANCE_ISSUED and ADVANCE_SETTLED. Payroll settlement insert produces PAYROLL_SETTLEMENT_POSTED, including approved piecework totals. |
| raw_material_receipts; raw_material_consumptions | Ledger inserts produce RAW_MATERIAL_RECEIVED and RAW_MATERIAL_ISSUED. Stock balance and low-stock alert updates are consequences of those operations. |
| showroom_stock_movements; finished_furniture | A repository-marked manual movement produces SHOWROOM_MANUAL_STOCK_MOVEMENT. A distinct retail price produces SHOWROOM_RETAIL_PRICE_CHANGED. POS stock deduction and reversal movements are already traceable through the invoice and movement ledger. |
| production_jobs | A marked workshop ticket insert produces PRODUCTION_JOB_CREATED. An actual stage transition produces STAGE_CHANGE through the existing stage trigger. |

## Adding or changing a writer

1. Trace the controller, service, repository, stored procedures, triggers, seeds and automatic side effects. Select the row whose primary key represents the business operation. Confirm that another explicit audit write or trigger does not already cover it.
2. Retain the existing authorization policy. For authenticated actions, take the ID from the verified principal and reject invalid IDs before any write. This pattern is used in the [raw-material controller](../backend/WoodFlow.Api/Controllers/RawMaterialsController.cs).

   ~~~csharp
   if (User.Identity?.IsAuthenticated != true ||
       !int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) || actorId <= 0)
       return Forbid();
   ~~~

3. Pass actorId through the service to the repository. Once the existing transaction has begun, set the actor before the business write. Use that same connection and transaction for every affected command. FinancialAuditContext.SetAsync validates the ID and uses PostgreSQL set_config with the transaction-local flag.

   ~~~csharp
   await FinancialAuditContext.SetAsync(connection, tx, actorId, ct);
   // Existing SQL and parameters belong to this command and transaction.
   await using var command = new NpgsqlCommand(sql, connection, tx);
   ~~~

4. If employees, automated processes and fixtures all insert into the same ledger, distinguish the actual initiating path. The inventory repository sets app.audit_inventory_source to MANUAL around its posting; workshop creation sets app.audit_production_source to WORKSHOP_TICKET around the job insert. Clear the marker before unrelated work, and use transaction-local scope. A browser value, carpenter ID, employee ID or display name cannot establish actor identity. An automatic operation may legitimately have a NULL actor.
5. Extend the latest public.fn_audit_changes() definition in a **new** migration. Preserve prior branches, NULL handling, update filtering, BIGINT affected_id, and the shared final insert. Add an AFTER row trigger only if the table lacks appropriate coverage. The existing stage trigger calls public.fn_trg_log_stage_change() separately. The row trigger already receives OLD and NEW for each affected row in the writer's transaction; a cursor would add an unnecessary scan.
6. Use explicit JSONB fields and the actual primary key. Insert events usually have SQL NULL old_values. For example, the workshop creation branch uses the following assignments after checking its trusted source marker:

   ~~~sql
   affected_id := NEW.job_id;
   event_action := 'PRODUCTION_JOB_CREATED';
   after_values := jsonb_build_object('stage', NEW.current_stage);
   ~~~

   Coordinate the display allowlist in AuditLogsRepository.ApprovedValues with the Audit Logs owner. Preserve existing JSON field names and response types. Exclude passwords, hashes, tokens, contact details and unrestricted notes. Prefer IS DISTINCT FROM for nullable changes. Never serialize a whole row by default.

## Migrations and verification

Existing databases apply only reviewed outstanding migrations, in dependency order. Check both named 008 migrations (carpentry and finished goods), 009 raw materials and 010 POS as applicable. The audit sequence is 011 users, 012 anonymous login, 013 financial, 014 raw materials, 015 showroom/BIGINT, 016 workshop creation, 017 stage actor, and 018 dependency checks. Migration 018 is read-only. Migration 015 requires planning for a table rewrite, an exclusive lock and the string recordId consumer rollout. Fresh installations use database/schema.sql; define dependencies before attaching triggers. Verify module-specific setup for the POS cash ledger, carpentry validation and raw-material alerts. Keep historical migrations intact.

Use the existing guarded test and the dedicated local database **woodflow_audit_automated_test** with role **woodflow_audit_tester**. Supply the test password through a private PostgreSQL passfile or the local masked prompt. From the repository root, after sandbox setup through 018:

~~~powershell
dotnet build backend/WoodFlow.Tests -c Release --no-restore
if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
$env:WOODFLOW_RUN_AUDIT_TEST = '1'
try {
    dotnet test backend/WoodFlow.Tests -c Release --no-build --filter 'FullyQualifiedName~PostgresFinancialAuditTests|FullyQualifiedName~ActorTests|FullyQualifiedName~AuditLogsTests|FullyQualifiedName~FinancialWritesRejectInvalidActorBeforeCallingService|FullyQualifiedName~WoodFlow.Tests.AuthApiTests|FullyQualifiedName~WoodFlow.Tests.PermissionTests|FullyQualifiedName~WoodFlow.Tests.RecoveryTests'
} finally {
    Remove-Item Env:\WOODFLOW_RUN_AUDIT_TEST -ErrorAction SilentlyContinue
}
~~~

The database case pins the database and role, checks server identity before writes, and rolls back its fixtures. Sequences may advance. Other selected cases exercise backend behavior in isolation. Include the expected old/new values, NULL behavior, exact row count, actor, target, unchanged updates, automatic paths and post-rollback state in new tests. [Verification record and sandbox installation command](CENTRALIZED_AUDIT.md)

## Owner action items

- **Security owner:** decide whether global assistant permission-template changes in PermissionRepository.SaveAsync require an event. Per-account overrides already have PERMISSION_CHANGED. Any global change requires security-owner approval.
- **POS and Audit Logs owners:** reversal events are stored. Historical before snapshots contain status and totalAmount; after snapshots contain status, refundAmount, restoredUnits and free-text reason. The reader currently accepts snake_case invoice creation fields. A reader-only correction can expose status, totalAmount, refundAmount and restoredUnits for the two reversal actions while preserving the creation allowlist. Keep reason excluded. Test old stored snapshots for both actions and verify that extra fields stay hidden. No POS writer change is needed.
- **Future module developers:** notify Member 10 when adding employee-management, attendance, piecework credit creation/approval, delivery dispatch/completion, independent purchasing or any other state-changing workflow. Existing employee reads, seed operations and payroll aggregation do not establish a manual posting path.

## Before submitting a new write

- [ ] Identify the business event, real writer, table, key, and any existing audit or ledger row.
- [ ] Agree the audited scope and shared files with Member 10, the module owner, and the reader owner. Obtain security-owner authorization when applicable.
- [ ] Verify actor identity, one connection and transaction, automatic-source handling, and rollback.
- [ ] Review both stored and displayed JSON fields; preserve BIGINT precision through the API.
- [ ] Check migration numbering, prerequisites, consolidated-schema parity, trigger bindings and existing consumers.
- [ ] Run the focused sandbox regression and report separately what was verified with PostgreSQL and what was verified with test doubles.
