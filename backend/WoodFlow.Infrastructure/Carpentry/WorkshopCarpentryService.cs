using WoodFlow.Infrastructure.Repositories;
using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Npgsql;
using WoodFlow.Application.Carpentry;

namespace WoodFlow.Infrastructure.Carpentry;

public class WorkshopCarpentryService : IWorkshopCarpentryService
{
    private readonly string _connectionString;

    public WorkshopCarpentryService(IConfiguration configuration)
    {
        _connectionString = configuration.GetConnectionString("WoodFlowDb")
            ?? throw new InvalidOperationException("WoodFlowDb connection string is not configured.");
    }

    public async Task<IReadOnlyList<ProductionJobSummaryDto>> GetJobsAsync(string? stage, string? timberType, string? search)
    {
        var list = new List<ProductionJobSummaryDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var sql = @"
            SELECT 
                pj.job_id, pj.job_ticket_no, pj.order_id, pj.furniture_type, pj.timber_type,
                pj.current_stage, COALESCE(pj.customer_name, 'Walk-in Workshop Customer') AS customer_name,
                COALESCE(pj.priority, 'NORMAL') AS priority, COALESCE(pj.dimensions_spec, 'Standard') AS dimensions_spec,
                pj.design_notes, pj.created_at,
                COALESCE(fl.design_approved, FALSE) AS design_approved,
                fl.design_approved_date, fl.framework_completed_date, fl.lead_carpenter_id,
                e.full_name AS lead_carpenter_name,
                COALESCE(fl.estimated_board_feet, 0.0) AS estimated_board_feet,
                COALESCE(fl.cutting_checklist_completed, FALSE) AS cutting_checklist_completed,
                COALESCE(fl.jointing_checklist_completed, FALSE) AS jointing_checklist_completed,
                COALESCE(fl.assembly_checklist_completed, FALSE) AS assembly_checklist_completed
            FROM production_jobs pj
            LEFT JOIN framework_logs fl ON pj.job_id = fl.job_id
            LEFT JOIN employees e ON fl.lead_carpenter_id = e.employee_id
            WHERE (@Stage IS NULL OR pj.current_stage = @Stage)
              AND (@TimberType IS NULL OR pj.timber_type ILIKE @TimberType)
              AND (@Search IS NULL OR pj.job_ticket_no ILIKE @Search OR pj.furniture_type ILIKE @Search OR pj.customer_name ILIKE @Search)
            ORDER BY pj.created_at DESC;";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("Stage", (object?)stage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("TimberType", string.IsNullOrWhiteSpace(timberType) ? DBNull.Value : $"%{timberType}%");
        cmd.Parameters.AddWithValue("Search", string.IsNullOrWhiteSpace(search) ? DBNull.Value : $"%{search}%");

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(MapJob(reader));
        }

        return list;
    }

    public async Task<ProductionJobSummaryDto?> GetJobByIdAsync(int id)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var sql = @"
            SELECT 
                pj.job_id, pj.job_ticket_no, pj.order_id, pj.furniture_type, pj.timber_type,
                pj.current_stage, COALESCE(pj.customer_name, 'Walk-in Workshop Customer') AS customer_name,
                COALESCE(pj.priority, 'NORMAL') AS priority, COALESCE(pj.dimensions_spec, 'Standard') AS dimensions_spec,
                pj.design_notes, pj.created_at,
                COALESCE(fl.design_approved, FALSE) AS design_approved,
                fl.design_approved_date, fl.framework_completed_date, fl.lead_carpenter_id,
                e.full_name AS lead_carpenter_name,
                COALESCE(fl.estimated_board_feet, 0.0) AS estimated_board_feet,
                COALESCE(fl.cutting_checklist_completed, FALSE) AS cutting_checklist_completed,
                COALESCE(fl.jointing_checklist_completed, FALSE) AS jointing_checklist_completed,
                COALESCE(fl.assembly_checklist_completed, FALSE) AS assembly_checklist_completed
            FROM production_jobs pj
            LEFT JOIN framework_logs fl ON pj.job_id = fl.job_id
            LEFT JOIN employees e ON fl.lead_carpenter_id = e.employee_id
            WHERE pj.job_id = @Id;";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("Id", id);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (await reader.ReadAsync())
        {
            return MapJob(reader);
        }

        return null;
    }

    public async Task<ProductionJobSummaryDto> CreateJobTicketAsync(int actorId, CreateJobTicketRequest request)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        try
        {
            var ticketNo = $"JOB-{DateTime.UtcNow:yyMM}-{new Random().Next(1000, 9999)}";

            var insertJobSql = @"
                INSERT INTO production_jobs (
                    job_ticket_no, furniture_type, timber_type, current_stage, 
                    customer_name, priority, dimensions_spec, design_notes
                ) VALUES (
                    @TicketNo, @FurnitureType, @TimberType, 'DESIGN_APPROVAL',
                    @CustomerName, @Priority, @DimensionsSpec, @DesignNotes
                ) RETURNING job_id;";

            await using var cmdJob = new NpgsqlCommand(insertJobSql, conn, tx);
            cmdJob.Parameters.AddWithValue("TicketNo", ticketNo);
            cmdJob.Parameters.AddWithValue("FurnitureType", request.FurnitureType);
            cmdJob.Parameters.AddWithValue("TimberType", request.TimberType);
            cmdJob.Parameters.AddWithValue("CustomerName", request.CustomerName);
            cmdJob.Parameters.AddWithValue("Priority", request.Priority);
            cmdJob.Parameters.AddWithValue("DimensionsSpec", request.DimensionsSpec);
            cmdJob.Parameters.AddWithValue("DesignNotes", (object?)request.DesignNotes ?? DBNull.Value);

            await FinancialAuditContext.SetAsync(conn, tx, actorId, default);
            await using var source = new NpgsqlCommand(
                "SELECT set_config('app.audit_production_source', @source, true)", conn, tx);
            var sourceValue = source.Parameters.AddWithValue("source", "WORKSHOP_TICKET");
            await source.ExecuteNonQueryAsync();
            var jobId = (int)(await cmdJob.ExecuteScalarAsync())!;
            sourceValue.Value = "";
            await source.ExecuteNonQueryAsync();

            var insertLogSql = @"
                INSERT INTO framework_logs (
                    job_id, design_approved, estimated_board_feet, timber_requirements_notes
                ) VALUES (
                    @JobId, FALSE, @BoardFeet, @TimberNotes
                );";

            await using var cmdLog = new NpgsqlCommand(insertLogSql, conn, tx);
            cmdLog.Parameters.AddWithValue("JobId", jobId);
            cmdLog.Parameters.AddWithValue("BoardFeet", request.EstimatedBoardFeet);
            cmdLog.Parameters.AddWithValue("TimberNotes", (object?)request.TimberRequirementsNotes ?? DBNull.Value);

            await cmdLog.ExecuteNonQueryAsync();
            await tx.CommitAsync();

            return (await GetJobByIdAsync(jobId))!;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<ProductionJobSummaryDto> ApproveDesignAsync(int actorId, int jobId, ApproveDesignRequest request)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, default);
            var updateLogSql = @"
                INSERT INTO framework_logs (job_id, design_approved, design_approved_date)
                VALUES (@JobId, TRUE, NOW())
                ON CONFLICT (job_id) DO UPDATE SET
                    design_approved = TRUE,
                    design_approved_date = NOW();";

            await using var cmdLog = new NpgsqlCommand(updateLogSql, conn, tx);
            cmdLog.Parameters.AddWithValue("JobId", jobId);
            await cmdLog.ExecuteNonQueryAsync();

            var updateJobSql = @"
                UPDATE production_jobs
                SET current_stage = 'TIMBER_CUTTING_FRAMEWORK',
                    design_notes = COALESCE(@DesignNotes, design_notes),
                    dimensions_spec = COALESCE(@DimensionsSpec, dimensions_spec)
                WHERE job_id = @JobId;";

            await using var cmdJob = new NpgsqlCommand(updateJobSql, conn, tx);
            cmdJob.Parameters.AddWithValue("JobId", jobId);
            cmdJob.Parameters.AddWithValue("DesignNotes", (object?)request.DesignNotes ?? DBNull.Value);
            cmdJob.Parameters.AddWithValue("DimensionsSpec", (object?)request.DimensionsSpec ?? DBNull.Value);

            await cmdJob.ExecuteNonQueryAsync();
            await tx.CommitAsync();

            return (await GetJobByIdAsync(jobId))!;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<ProductionJobSummaryDto> AssignCarpenterAsync(int jobId, AssignCarpenterRequest request)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var sql = @"
            INSERT INTO framework_logs (job_id, lead_carpenter_id)
            VALUES (@JobId, @CarpenterId)
            ON CONFLICT (job_id) DO UPDATE SET
                lead_carpenter_id = @CarpenterId;";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("JobId", jobId);
        cmd.Parameters.AddWithValue("CarpenterId", request.CarpenterId);
        await cmd.ExecuteNonQueryAsync();

        return (await GetJobByIdAsync(jobId))!;
    }

    public async Task<ProductionJobSummaryDto> UpdateChecklistAsync(int jobId, FrameworkChecklistRequest request)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var sql = @"
            UPDATE framework_logs
            SET cutting_checklist_completed = @Cutting,
                jointing_checklist_completed = @Jointing,
                assembly_checklist_completed = @Assembly,
                timber_cut_date = CASE WHEN @Cutting = TRUE AND timber_cut_date IS NULL THEN NOW() ELSE timber_cut_date END
            WHERE job_id = @JobId;";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("JobId", jobId);
        cmd.Parameters.AddWithValue("Cutting", request.CuttingCompleted);
        cmd.Parameters.AddWithValue("Jointing", request.JointingCompleted);
        cmd.Parameters.AddWithValue("Assembly", request.AssemblyCompleted);
        await cmd.ExecuteNonQueryAsync();

        return (await GetJobByIdAsync(jobId))!;
    }

    public async Task<ProductionJobSummaryDto> CompleteFrameworkAsync(int actorId, int jobId, CompleteFrameworkRequest request)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, default);
            var updateLogSql = @"
                UPDATE framework_logs
                SET framework_completed_date = NOW(),
                    assembly_checklist_completed = TRUE,
                    lead_carpenter_id = COALESCE(lead_carpenter_id, 1),
                    design_approved = TRUE
                WHERE job_id = @JobId;";

            await using var cmdLog = new NpgsqlCommand(updateLogSql, conn, tx);
            cmdLog.Parameters.AddWithValue("JobId", jobId);
            await cmdLog.ExecuteNonQueryAsync();

            // Advance to Stage 3 (CUSHIONING_UPHOLSTERY) or Stage 4 (SANDING_SPRAY_POLISHING)
            // trg_validate_framework_signoff will trigger here to validate requirements
            var advanceJobSql = @"
                UPDATE production_jobs
                SET current_stage = 'CUSHIONING_UPHOLSTERY'
                WHERE job_id = @JobId;";

            await using var cmdJob = new NpgsqlCommand(advanceJobSql, conn, tx);
            cmdJob.Parameters.AddWithValue("JobId", jobId);
            await cmdJob.ExecuteNonQueryAsync();

            await tx.CommitAsync();

            return (await GetJobByIdAsync(jobId))!;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<IReadOnlyList<JobStageHistoryDto>> GetJobHistoryAsync(int jobId)
    {
        var list = new List<JobStageHistoryDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var sql = @"
            SELECT log_id, action, entity_name, entity_id,
                   old_values::text AS old_values, new_values::text AS new_values, created_at
            FROM public.audit_logs
            WHERE (entity_name = 'production_jobs' AND entity_id = @JobId)
            ORDER BY created_at DESC, log_id DESC;";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("JobId", jobId);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new JobStageHistoryDto(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetDateTime(6)
            ));
        }

        return list;
    }

    public async Task<IReadOnlyList<CraftsmanOptionDto>> GetCraftsmenAsync()
    {
        var list = new List<CraftsmanOptionDto>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();

        var sql = @"
            SELECT employee_id, full_name, employment_type
            FROM employees
            WHERE is_active = TRUE
            ORDER BY full_name ASC;";

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new CraftsmanOptionDto(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2)
            ));
        }

        return list;
    }

    private static ProductionJobSummaryDto MapJob(NpgsqlDataReader r)
    {
        return new ProductionJobSummaryDto(
            r.GetInt32(0),
            r.GetString(1),
            r.IsDBNull(2) ? null : r.GetInt32(2),
            r.GetString(3),
            r.GetString(4),
            r.GetString(5),
            r.GetString(6),
            r.GetString(7),
            r.GetString(8),
            r.IsDBNull(9) ? null : r.GetString(9),
            r.GetDateTime(10),
            r.GetBoolean(11),
            r.IsDBNull(12) ? null : r.GetDateTime(12),
            r.IsDBNull(13) ? null : r.GetDateTime(13),
            r.IsDBNull(14) ? null : r.GetInt32(14),
            r.IsDBNull(15) ? null : r.GetString(15),
            r.GetDecimal(16),
            r.GetBoolean(17),
            r.GetBoolean(18),
            r.GetBoolean(19)
        );
    }
}
