using Npgsql;
using NpgsqlTypes;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class FinishingRepository(Database database) : IFinishingRepository
{
    public async Task<IReadOnlyList<KanbanJobDto>> GetKanbanBoardAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = """
            SELECT
                job_id,
                job_ticket_no,
                order_id,
                furniture_type,
                timber_type,
                COALESCE(customer_name, 'Walk-in Workshop Customer'),
                COALESCE(priority, 'NORMAL'),
                current_stage,
                target_delivery_date,
                COALESCE(is_completed, FALSE),
                latest_status,
                assigned_worker_id,
                qc_passed,
                latest_notes,
                last_stage_update,
                delivery_id,
                scheduled_date,
                driver_name,
                lorry_number,
                delivery_status,
                balance_due,
                final_balance_collected
            FROM public.vw_finishing_kanban;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var jobs = new List<KanbanJobDto>();
        while (await reader.ReadAsync(ct))
        {
            jobs.Add(new KanbanJobDto(
                JobId: reader.GetInt32(0),
                JobTicketNo: reader.GetString(1),
                OrderId: reader.IsDBNull(2) ? null : reader.GetInt32(2),
                FurnitureType: reader.GetString(3),
                TimberType: reader.GetString(4),
                CustomerName: reader.GetString(5),
                Priority: reader.GetString(6),
                CurrentStage: reader.GetString(7),
                TargetDeliveryDate: reader.IsDBNull(8) ? null : reader.GetDateTime(8),
                IsCompleted: reader.GetBoolean(9),
                LatestStatus: reader.IsDBNull(10) ? null : reader.GetString(10),
                AssignedWorkerId: reader.IsDBNull(11) ? null : reader.GetInt32(11),
                QcPassed: reader.IsDBNull(12) ? null : reader.GetBoolean(12),
                LatestNotes: reader.IsDBNull(13) ? null : reader.GetString(13),
                LastStageUpdate: reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
                DeliveryId: reader.IsDBNull(15) ? null : reader.GetInt32(15),
                ScheduledDate: reader.IsDBNull(16) ? null : reader.GetDateTime(16),
                DriverName: reader.IsDBNull(17) ? null : reader.GetString(17),
                LorryNumber: reader.IsDBNull(18) ? null : reader.GetString(18),
                DeliveryStatus: reader.IsDBNull(19) ? null : reader.GetString(19),
                BalanceDue: reader.IsDBNull(20) ? null : reader.GetDecimal(20),
                FinalBalanceCollected: reader.IsDBNull(21) ? null : reader.GetBoolean(21)
            ));
        }

        return jobs;
    }

    public async Task<IReadOnlyList<FinishingHistoryEntryDto>> GetJobHistoryAsync(int jobId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = """
            SELECT history_id, job_id, stage, assigned_worker_id, status, qc_passed, notes, logged_by, logged_at
            FROM public.finishing_stage_history
            WHERE job_id = @jobId
            ORDER BY logged_at DESC, history_id DESC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, jobId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var logs = new List<FinishingHistoryEntryDto>();
        while (await reader.ReadAsync(ct))
        {
            logs.Add(new FinishingHistoryEntryDto(
                HistoryId: reader.GetInt32(0),
                JobId: reader.GetInt32(1),
                Stage: reader.GetString(2),
                AssignedWorkerId: reader.IsDBNull(3) ? null : reader.GetInt32(3),
                Status: reader.GetString(4),
                QcPassed: reader.IsDBNull(5) ? null : reader.GetBoolean(5),
                Notes: reader.IsDBNull(6) ? null : reader.GetString(6),
                LoggedBy: reader.IsDBNull(7) ? null : reader.GetInt32(7),
                LoggedAt: reader.GetFieldValue<DateTimeOffset>(8)
            ));
        }

        return logs;
    }

    public async Task<string?> GetJobStageAsync(int jobId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = "SELECT current_stage FROM public.production_jobs WHERE job_id = @jobId;";
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, jobId);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result as string;
    }

    public async Task AdvanceStageAsync(int actorId, AdvanceStageRequest request, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await SetActorContextAsync(conn, tx, actorId, ct);

        const string sql = "CALL public.sp_advance_finishing_stage(@jobId, @targetStage, @workerId, @status, @notes, @qcPassed);";
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, request.JobId);
        cmd.Parameters.AddWithValue("targetStage", NpgsqlDbType.Varchar, request.TargetStage);
        cmd.Parameters.AddWithValue("workerId", NpgsqlDbType.Integer, (object?)request.WorkerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("status", NpgsqlDbType.Varchar, request.Status);
        cmd.Parameters.AddWithValue("notes", NpgsqlDbType.Text, (object?)request.Notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("qcPassed", NpgsqlDbType.Boolean, (object?)request.QcPassed ?? DBNull.Value);

        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<DeliveryScheduleDto>> GetDeliverySchedulesAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = """
            SELECT
                d.delivery_id,
                d.job_id,
                p.job_ticket_no,
                d.customer_address,
                d.customer_phone,
                d.scheduled_date,
                d.driver_name,
                d.lorry_number,
                d.delivery_status,
                d.balance_due,
                d.final_balance_collected,
                d.delivered_at,
                p.furniture_type,
                p.target_delivery_date
            FROM public.delivery_schedules d
            JOIN public.production_jobs p ON p.job_id = d.job_id
            ORDER BY d.scheduled_date ASC, d.delivery_id ASC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var schedules = new List<DeliveryScheduleDto>();
        while (await reader.ReadAsync(ct))
        {
            schedules.Add(new DeliveryScheduleDto(
                DeliveryId: reader.GetInt32(0),
                JobId: reader.GetInt32(1),
                JobTicketNo: reader.GetString(2),
                CustomerAddress: reader.GetString(3),
                CustomerPhone: reader.GetString(4),
                ScheduledDate: reader.GetDateTime(5),
                DriverName: reader.GetString(6),
                LorryNumber: reader.IsDBNull(7) ? null : reader.GetString(7),
                DeliveryStatus: reader.GetString(8),
                BalanceDue: reader.GetDecimal(9),
                FinalBalanceCollected: reader.GetBoolean(10),
                DeliveredAt: reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
                FurnitureType: reader.GetString(12),
                TargetDeliveryDate: reader.IsDBNull(13) ? null : reader.GetDateTime(13)
            ));
        }

        return schedules;
    }

    public async Task<decimal?> GetAuthoritativeRemainingBalanceAsync(int jobId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);

        await using (var checkCmd = new NpgsqlCommand("SELECT to_regclass('public.order_tracking') IS NOT NULL;", conn))
        {
            var hasOrderTracking = (bool?)await checkCmd.ExecuteScalarAsync(ct) ?? false;
            if (hasOrderTracking)
            {
                const string trackingSql = """
                    SELECT GREATEST(agreed_price - total_paid, 0.00)
                    FROM public.order_tracking
                    WHERE production_job_id = @jobId
                      AND current_stage <> 'CANCELLED'
                    LIMIT 1;
                    """;
                await using var trackingCmd = new NpgsqlCommand(trackingSql, conn);
                trackingCmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, jobId);
                var val = await trackingCmd.ExecuteScalarAsync(ct);
                if (val is decimal d)
                    return d;
            }
        }

        const string customOrderSql = """
            SELECT GREATEST(co.agreed_price - co.deposit_paid, 0.00)
            FROM public.production_jobs pj
            JOIN public.custom_orders co ON co.order_id = pj.order_id
            WHERE pj.job_id = @jobId
            LIMIT 1;
            """;
        await using var coCmd = new NpgsqlCommand(customOrderSql, conn);
        coCmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, jobId);
        var coVal = await coCmd.ExecuteScalarAsync(ct);
        return coVal is decimal coDec ? coDec : null;
    }

    public async Task<int> ScheduleDeliveryAsync(
        int actorId,
        ScheduleDeliveryRequest request,
        decimal effectiveBalanceDue,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await SetActorContextAsync(conn, tx, actorId, ct);

        const string upsertScheduleSql = """
            INSERT INTO public.delivery_schedules
                (job_id, customer_address, customer_phone, scheduled_date, driver_name, lorry_number, balance_due)
            VALUES
                (@jobId, @customerAddress, @customerPhone, @scheduledDate, @driverName, @lorryNumber, @balanceDue)
            ON CONFLICT (job_id) DO UPDATE SET
                customer_address = EXCLUDED.customer_address,
                customer_phone = EXCLUDED.customer_phone,
                scheduled_date = EXCLUDED.scheduled_date,
                driver_name = EXCLUDED.driver_name,
                lorry_number = EXCLUDED.lorry_number,
                balance_due = EXCLUDED.balance_due,
                updated_at = CURRENT_TIMESTAMP
            RETURNING delivery_id;
            """;

        await using var cmd = new NpgsqlCommand(upsertScheduleSql, conn, tx);
        cmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, request.JobId);
        cmd.Parameters.AddWithValue("customerAddress", NpgsqlDbType.Text, request.CustomerAddress);
        cmd.Parameters.AddWithValue("customerPhone", NpgsqlDbType.Varchar, request.CustomerPhone);
        cmd.Parameters.AddWithValue("scheduledDate", NpgsqlDbType.Date, request.ScheduledDate.Date);
        cmd.Parameters.AddWithValue("driverName", NpgsqlDbType.Varchar, request.DriverName);
        cmd.Parameters.AddWithValue("lorryNumber", NpgsqlDbType.Varchar, (object?)request.LorryNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue("balanceDue", NpgsqlDbType.Numeric, effectiveBalanceDue);

        var scalar = await cmd.ExecuteScalarAsync(ct);
        var deliveryId = scalar is int id ? id : Convert.ToInt32(scalar);

        const string qcLogSql = """
            INSERT INTO public.finishing_logs (job_id, quality_passed, inspection_notes)
            VALUES (@jobId, TRUE, @notes)
            ON CONFLICT (job_id) DO UPDATE SET
                quality_passed = TRUE,
                inspection_notes = EXCLUDED.inspection_notes;

            INSERT INTO public.finishing_stage_history (job_id, stage, status, qc_passed, notes, logged_by)
            VALUES (@jobId, 'QUALITY_INSPECTION', 'PASSED', TRUE, @notes, @actorId);
            """;
        await using (var qcCmd = new NpgsqlCommand(qcLogSql, conn, tx))
        {
            qcCmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, request.JobId);
            qcCmd.Parameters.AddWithValue("notes", NpgsqlDbType.Text, $"QC passed & delivery scheduled with driver {request.DriverName}.");
            qcCmd.Parameters.AddWithValue("actorId", NpgsqlDbType.Integer, actorId);
            await qcCmd.ExecuteNonQueryAsync(ct);
        }

        // Sync linked order_tracking to READY_FOR_DELIVERY if present
        await using (var checkCmd = new NpgsqlCommand("SELECT to_regclass('public.order_tracking') IS NOT NULL;", conn, tx))
        {
            var hasOrderTracking = (bool?)await checkCmd.ExecuteScalarAsync(ct) ?? false;
            if (hasOrderTracking)
            {
                const string syncTrackingSql = """
                    WITH updated AS (
                        UPDATE public.order_tracking
                        SET current_stage = 'READY_FOR_DELIVERY',
                            current_location = 'SHOWROOM',
                            updated_at = CURRENT_TIMESTAMP
                        WHERE production_job_id = @jobId
                          AND current_stage NOT IN ('READY_FOR_DELIVERY', 'DELIVERED', 'CANCELLED')
                        RETURNING tracking_id, current_stage
                    )
                    INSERT INTO public.order_tracking_history (
                        tracking_id, event_type, from_stage, to_stage, location, note, changed_by
                    )
                    SELECT tracking_id, 'STAGE_UPDATE', 'SPRAY_FINISHING', 'READY_FOR_DELIVERY', 'SHOWROOM',
                           @note, @actorId
                    FROM updated;
                    """;
                await using var syncCmd = new NpgsqlCommand(syncTrackingSql, conn, tx);
                syncCmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, request.JobId);
                syncCmd.Parameters.AddWithValue("note", NpgsqlDbType.Text, $"QC passed; delivery scheduled for {request.ScheduledDate:yyyy-MM-dd}.");
                syncCmd.Parameters.AddWithValue("actorId", NpgsqlDbType.Integer, actorId);
                await syncCmd.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
        return deliveryId;
    }

    public async Task<bool> CompleteDeliveryAsync(int actorId, int jobId, bool finalBalanceCollected, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await SetActorContextAsync(conn, tx, actorId, ct);

        const string sql = """
            UPDATE public.delivery_schedules
            SET delivery_status = 'DELIVERED',
                final_balance_collected = @finalBalanceCollected
            WHERE job_id = @jobId;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, jobId);
        cmd.Parameters.AddWithValue("finalBalanceCollected", NpgsqlDbType.Boolean, finalBalanceCollected);

        var rows = await cmd.ExecuteNonQueryAsync(ct);
        if (rows == 0)
        {
            await tx.RollbackAsync(ct);
            return false;
        }

        await tx.CommitAsync(ct);
        return true;
    }

    private static async Task SetActorContextAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int actorId, CancellationToken ct)
    {
        await using var actorCmd = new NpgsqlCommand("SELECT set_config('app.current_user_id', @actorId, true);", conn, tx);
        actorCmd.Parameters.AddWithValue("actorId", NpgsqlDbType.Text, actorId.ToString());
        await actorCmd.ExecuteNonQueryAsync(ct);
    }
}
