using System.Reflection;
using System.Text.Json;
using Npgsql;
using WoodFlow.Infrastructure.Repositories;
using Xunit;

namespace WoodFlow.Tests;

public sealed class AuditPostgresFactAttribute : FactAttribute
{
    public AuditPostgresFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("WOODFLOW_RUN_AUDIT_TEST") != "1")
            Skip = "Requires the dedicated local audit database and explicit opt-in.";
    }
}

public sealed class PostgresFinancialAuditTests
{
    [AuditPostgresFact, Trait("Category", "PostgreSQL")]
    public async Task AuditEventsUseTransactionActorAndRollBackWithBusinessRows()
    {
        const string database = "woodflow_audit_automated_test";
        const string role = "woodflow_audit_tester";
        var settings = new NpgsqlConnectionStringBuilder {
            Host = "localhost", Database = database, Username = role, Pooling = false,
            Enlist = false, ApplicationName = "WoodFlow audit verification"
        };
        await using var connection = new NpgsqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        async Task<T> Scalar<T>(string sql, params object[] values)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var value in values) command.Parameters.Add(new NpgsqlParameter { Value = value });
            return (T)(await command.ExecuteScalarAsync() ?? throw new InvalidOperationException("Expected a row."));
        }

        Assert.True(await Scalar<bool>("SELECT current_database() = $1 AND current_user = $2", database, role),
            "The connected database and role must match the dedicated audit test configuration.");
        await Scalar<string>("SELECT set_config('search_path','pg_catalog, public',true)");
        // Resolve all carpentry 008 columns used by ticket creation and its return query before fixture writes.
        await using (var prerequisites = new NpgsqlCommand("""
            SELECT j.customer_name,j.priority,j.dimensions_spec,j.design_notes,
                   f.estimated_board_feet,f.timber_requirements_notes,f.cutting_checklist_completed,
                   f.jointing_checklist_completed,f.assembly_checklist_completed
            FROM public.production_jobs j JOIN public.framework_logs f ON f.job_id=j.job_id LIMIT 0
            """, connection, tx))
            await prerequisites.ExecuteNonQueryAsync();
        int actor = await Scalar<int>("SELECT user_id FROM users WHERE username='kasun_cashier' AND user_id <> 1 AND is_active");
        // Bind the actual internal helper without widening its production visibility.
        var setter = typeof(PosCounterRepository).Assembly
            .GetType("WoodFlow.Infrastructure.Repositories.FinancialAuditContext", true)!
            .GetMethod("SetAsync", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<NpgsqlConnection, NpgsqlTransaction, int, CancellationToken, Task>>();
        await setter(connection, tx, actor, default);

        var rows = new List<(string Table, string Key, long Id)>();
        async Task<int> Insert(string table, string key, string fields, params object[] values)
        {
            int id = await Scalar<int>($"INSERT INTO {table} {fields} RETURNING {key}", values);
            rows.Add((table, key, id));
            return id;
        }
        async Task Event(string table, long id, string action, object? before, object after, int total)
        {
            var count = await Scalar<long>("SELECT count(*) FROM audit_logs WHERE entity_name=$1 AND entity_id=$2", table, id);
            Assert.True(count == total, $"{table}/{id} expected {total} audit rows after {action}, found {count}.");
            var matches = await Scalar<long>("""
                SELECT count(*) FROM audit_logs WHERE entity_name=$1 AND entity_id=$2 AND action=$3 AND user_id=$4
                  AND old_values IS NOT DISTINCT FROM NULLIF($5::jsonb,'null'::jsonb) AND new_values=$6::jsonb
                """, table, id, action, actor, JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
            Assert.True(matches == 1, $"{action} on {table}/{id} has incorrect actor or snapshots.");
        }

        string label = "audit_" + Guid.NewGuid().ToString("N")[..20];
        var active = new { username = label, role = "ASSISTANT", account_status = "ACTIVE", is_active = true };
        int user = await Insert("users", "user_id",
            "(username,password_hash,full_name,role) VALUES ($1,'unusable','Audit fixture','ASSISTANT')", label);
        await Event("users", user, "INSERT", null, active, 1);
        var suspended = active with { account_status = "SUSPENDED", is_active = false };
        await Scalar<int>("UPDATE users SET account_status='SUSPENDED' WHERE user_id=$1 RETURNING user_id", user);
        await Event("users", user, "UPDATE", active, suspended, 2);
        await Scalar<int>("UPDATE users SET full_name='Changed unaudited field' WHERE user_id=$1 RETURNING user_id", user);
        await Event("users", user, "UPDATE", active, suspended, 2);

        int invoice = await Insert("showroom_invoices", "invoice_id",
            "(invoice_number,subtotal_amount,discount_percent,discount_amount,total_amount,payment_mode,billed_by) VALUES ($1,100,5,5,95,'CARD',$2)", label, actor);
        await Event("showroom_invoices", invoice, "POS_INVOICE_CREATED", null, new {
            subtotal_amount = 100, discount_percent = 5, discount_amount = 5, total_amount = 95,
            payment_mode = "CARD", invoice_status = "PAID"
        }, 1);

        int till = await Insert("pos_till_sessions", "session_id",
            "(session_date,opening_float,expected_cash_amount,counted_cash_amount) VALUES ('2099-12-31',100,100,100)");
        var opened = new { opening_float = 100, expected_cash_amount = 100, counted_cash_amount = 100,
            variance_amount = 0, safe_deposit_cash = 0, session_status = "OPEN" };
        var corrected = opened with { counted_cash_amount = 110, variance_amount = 10 };
        await Scalar<int>("UPDATE pos_till_sessions SET counted_cash_amount=110,variance_amount=10 WHERE session_id=$1 RETURNING session_id", till);
        await Event("pos_till_sessions", till, "TILL_COUNT_CORRECTED", opened, corrected, 1);
        await Scalar<int>("UPDATE pos_till_sessions SET session_status='CLOSED',safe_deposit_cash=10 WHERE session_id=$1 RETURNING session_id", till);
        await Event("pos_till_sessions", till, "TILL_CLOSED", corrected, corrected with { session_status = "CLOSED", safe_deposit_cash = 10 }, 2);

        int employee = await Insert("employees", "employee_id",
            "(full_name,nic_number,phone_number,employment_type,base_monthly_salary) VALUES ('Audit fixture',$1,'0000000000','MONTHLY_SALARIED',100)", label[..15]);
        int advance = await Insert("worker_advances", "advance_id",
            "(employee_id,amount,issued_by) VALUES ($1,20,$2)", employee, actor);
        var issued = new { employee_id = employee, amount = 20, is_settled = false };
        await Event("worker_advances", advance, "ADVANCE_ISSUED", null, issued, 1);
        await Scalar<int>("UPDATE worker_advances SET request_date=request_date WHERE advance_id=$1 RETURNING advance_id", advance);
        await Event("worker_advances", advance, "ADVANCE_ISSUED", null, issued, 1);
        const string creditFields = "(employee_id,stage_assigned,agreed_labor_cost,is_approved) VALUES ($1,'Audit fixture',$2,$3)";
        await Insert("piecework_credits", "credit_id", creditFields, employee, 35m, true);
        await Insert("piecework_credits", "credit_id", creditFields, employee, 50m, false);
        Assert.Equal(115m, await Scalar<decimal>(
            "CALL public.sp_settle_monthly_payroll($1,'2099-12',NULL)", employee));
        var settled = issued with { is_settled = true };
        await Event("worker_advances", advance, "ADVANCE_SETTLED", issued, settled, 2);
        await Scalar<int>("UPDATE worker_advances SET is_settled=true WHERE advance_id=$1 RETURNING advance_id", advance);
        await Event("worker_advances", advance, "ADVANCE_SETTLED", issued, settled, 2);

        Assert.Equal(1L, await Scalar<long>(
            "SELECT count(*) FROM monthly_payroll_settlements WHERE employee_id=$1", employee));
        int payroll = await Scalar<int>("SELECT settlement_id FROM monthly_payroll_settlements WHERE employee_id=$1", employee);
        rows.Add(("monthly_payroll_settlements", "settlement_id", payroll));
        await Event("monthly_payroll_settlements", payroll, "PAYROLL_SETTLEMENT_POSTED", null, new {
            employee_id = employee, settlement_period = "2099-12", base_salary_paid = 100,
            total_piecework_earned = 35, advances_deducted = 20, net_payout = 115
        }, 1);

        int material = await Insert("raw_materials", "material_id",
            "(material_code,material_name,unit_of_measure,unit_cost) VALUES ($1,'Audit fixture','METERS',4.25)", label);
        int supplier = await Insert("suppliers", "supplier_id",
            "(supplier_code,company_name) VALUES ($1,'Audit supplier')", label[..20]);
        int receipt = await Insert("raw_material_receipts", "receipt_id",
            "(grn_number,material_id,supplier_id,quantity_received,unit_cost) VALUES ($1,$2,$3,12.50,4.25)", label, material, supplier);
        await Event("raw_material_receipts", receipt, "RAW_MATERIAL_RECEIVED", null, new {
            material_id = material, supplier_id = supplier, quantity_received = 12.50m, unit_cost = 4.25m
        }, 1);
        int consumption = await Insert("raw_material_consumptions", "consumption_id",
            "(material_id,quantity_issued,unit_cost_at_time) VALUES ($1,2.75,4.25)", material);
        await Event("raw_material_consumptions", consumption, "RAW_MATERIAL_ISSUED", null, new {
            material_id = material, quantity_issued = 2.75m, unit_cost_at_time = 4.25m
        }, 1);

        int product = await Insert("finished_furniture", "product_id",
            "(sku_code,item_name,category,retail_price,current_stock) VALUES ($1,'Audit item','Bed',125,5)", label);
        await Insert("showroom_invoice_items", "item_id",
            "(invoice_id,product_id,quantity,unit_price) VALUES ($1,$2,1,100)", invoice, product);
        Assert.Equal(4, await Scalar<int>("SELECT current_stock FROM finished_furniture WHERE product_id=$1", product));
        long saleMovement = await Scalar<long>("""
            SELECT movement_id FROM showroom_stock_movements
            WHERE product_id=$1 AND movement_type='POS_SALE' AND stock_before=5 AND stock_after=4
            """, product);
        rows.Add(("showroom_stock_movements", "movement_id", saleMovement));
        Assert.Equal(0L, await Scalar<long>(
            "SELECT count(*) FROM audit_logs WHERE entity_name='showroom_stock_movements' AND entity_id=$1", saleMovement));
        await Scalar<int>("UPDATE finished_furniture SET retail_price=150 WHERE product_id=$1 RETURNING product_id", product);
        await Event("finished_furniture", product, "SHOWROOM_RETAIL_PRICE_CHANGED",
            new { retail_price = 125 }, new { retail_price = 150 }, 1);
        await Scalar<int>("UPDATE finished_furniture SET retail_price=150 WHERE product_id=$1 RETURNING product_id", product);
        await Event("finished_furniture", product, "SHOWROOM_RETAIL_PRICE_CHANGED",
            new { retail_price = 125 }, new { retail_price = 150 }, 1);

        // Same movement type and actor for both writes: only the source marker differs.
        const string movementSql = """
            INSERT INTO showroom_stock_movements(movement_id,product_id,movement_type,quantity_changed,stock_before,stock_after)
            VALUES ($1,$2,'POS_SALE',-1,5,4) RETURNING movement_id
            """;
        const long largeId = 9007199254740993L;
        long automatic = await Scalar<long>(movementSql, largeId + 1, product);
        rows.Add(("showroom_stock_movements", "movement_id", automatic));
        Assert.Equal(0L, await Scalar<long>(
            "SELECT count(*) FROM audit_logs WHERE entity_name='showroom_stock_movements' AND entity_id=$1", automatic));
        await Scalar<string>("SELECT set_config('app.audit_inventory_source','MANUAL',true)");
        long manual = await Scalar<long>(movementSql, largeId, product);
        rows.Add(("showroom_stock_movements", "movement_id", manual));
        await Event("showroom_stock_movements", manual, "SHOWROOM_MANUAL_STOCK_MOVEMENT", null,
            new { product_id = product, movement_type = "POS_SALE", quantity_changed = -1, stock_before = 5, stock_after = 4 }, 1);
        Assert.Equal("9007199254740993", await Scalar<string>(
            "SELECT entity_id::text FROM audit_logs WHERE entity_name='showroom_stock_movements' AND entity_id=$1", manual));

        const string jobFields = "(job_ticket_no,furniture_type,timber_type) VALUES ($1,'Chair','Teak')";
        int automaticJob = await Insert("production_jobs", "job_id", jobFields, label);
        Assert.Equal(0L, await Scalar<long>(
            "SELECT count(*) FROM audit_logs WHERE entity_name='production_jobs' AND entity_id=$1", automaticJob));
        await Scalar<string>("SELECT set_config('app.audit_production_source','WORKSHOP_TICKET',true)");
        int workshopJob = await Insert("production_jobs", "job_id", jobFields, label + "-W");
        await Event("production_jobs", workshopJob, "PRODUCTION_JOB_CREATED", null, new { stage = "DESIGN_APPROVAL" }, 1);

        await tx.SaveAsync("before_stage_change");
        await Insert("framework_logs", "framework_id", "(job_id,design_approved) VALUES ($1,true)", workshopJob);
        const string approveStage = """
            UPDATE production_jobs SET current_stage='TIMBER_CUTTING_FRAMEWORK' WHERE job_id=$1 RETURNING current_stage
            """;
        var design = new { stage = "DESIGN_APPROVAL" };
        var framework = new { stage = "TIMBER_CUTTING_FRAMEWORK" };
        Assert.Equal(framework.stage, await Scalar<string>(approveStage, workshopJob));
        await Event("production_jobs", workshopJob, "STAGE_CHANGE", design, framework, 2);
        Assert.Equal(framework.stage, await Scalar<string>(approveStage, workshopJob));
        await Event("production_jobs", workshopJob, "STAGE_CHANGE", design, framework, 2);
        await Scalar<string>("SELECT set_config('app.current_user_id','',true)");
        await Insert("framework_logs", "framework_id", "(job_id,design_approved) VALUES ($1,true)", automaticJob);
        Assert.Equal(framework.stage, await Scalar<string>(approveStage, automaticJob));
        Assert.Equal(1L, await Scalar<long>("""
            SELECT count(*) FROM audit_logs WHERE entity_name='production_jobs' AND entity_id=$1
                AND action='STAGE_CHANGE' AND user_id IS NULL
            """, automaticJob));
        await tx.RollbackAsync("before_stage_change");
        Assert.Equal(design.stage, await Scalar<string>("SELECT current_stage FROM production_jobs WHERE job_id=$1", workshopJob));
        await Event("production_jobs", workshopJob, "PRODUCTION_JOB_CREATED", null, design, 1);

        await tx.RollbackAsync();
        await using var context = new NpgsqlCommand("""
            SELECT nullif(current_setting('app.current_user_id',true),'') IS NULL
               AND nullif(current_setting('app.audit_production_source',true),'') IS NULL
            """, connection);
        Assert.Equal(true, await context.ExecuteScalarAsync());
        foreach (var (table, key, id) in rows)
        {
            await using var check = new NpgsqlCommand($"""
                SELECT NOT EXISTS (SELECT FROM public.{table} WHERE {key}=$1)
                   AND NOT EXISTS (SELECT FROM public.audit_logs WHERE entity_name=$2 AND entity_id=$1)
                """, connection);
            check.Parameters.Add(new NpgsqlParameter { Value = id });
            check.Parameters.Add(new NpgsqlParameter { Value = table });
            Assert.True((bool)(await check.ExecuteScalarAsync())!, $"Rollback left a fixture or audit entry for {table}/{id}.");
        }
    }
}
