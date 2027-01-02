using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using NpgsqlTypes;
using WoodFlow.Api.Models;
using WoodFlow.Infrastructure;

namespace WoodFlow.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WorkshopFinishingController(Database database) : ControllerBase
{
    private int? ActorId =>
        User.Identity?.IsAuthenticated == true &&
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) &&
        id > 0
            ? id
            : null;

    // GET: api/WorkshopFinishing/kanban
    [HttpGet("kanban")]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<IReadOnlyList<KanbanJobDto>>> GetKanbanBoard(CancellationToken ct)
    {
        try
        {
            await using var conn = await database.OpenAsync(ct);
            const string sql = """
                SELECT
                    job_id,
                    COALESCE(order_id, 0),
                    furniture_item,
                    wood_type,
                    current_stage,
                    target_delivery_date,
                    latest_status,
                    assigned_worker_id,
                    qc_passed,
                    latest_notes,
                    last_stage_update,
                    delivery_id,
                    scheduled_date,
                    driver_name,
                    delivery_status,
                    balance_due,
                    final_balance_collected
                FROM vw_finishing_kanban;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var jobs = new List<KanbanJobDto>();
            while (await reader.ReadAsync(ct))
            {
                jobs.Add(new KanbanJobDto(
                    JobId: reader.GetInt32(0),
                    OrderId: reader.GetInt32(1),
                    FurnitureItem: reader.GetString(2),
                    WoodType: reader.GetString(3),
                    CurrentStage: reader.GetInt32(4),
                    TargetDeliveryDate: reader.GetFieldValue<DateTime>(5),
                    LatestStatus: reader.IsDBNull(6) ? null : reader.GetString(6),
                    AssignedWorkerId: reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    QcPassed: reader.IsDBNull(8) ? null : reader.GetBoolean(8),
                    LatestNotes: reader.IsDBNull(9) ? null : reader.GetString(9),
                    LastStageUpdate: reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTime>(10),
                    DeliveryId: reader.IsDBNull(11) ? null : reader.GetInt32(11),
                    ScheduledDate: reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTime>(12),
                    DriverName: reader.IsDBNull(13) ? null : reader.GetString(13),
                    DeliveryStatus: reader.IsDBNull(14) ? null : reader.GetString(14),
                    BalanceDue: reader.IsDBNull(15) ? null : reader.GetDecimal(15),
                    FinalBalanceCollected: reader.IsDBNull(16) ? null : reader.GetBoolean(16)
                ));
            }

            return Ok(jobs);
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "42703")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "Finishing Kanban schema is not aligned with woodflow_db yet. Apply the updated Finishing & Delivery migration first."
            });
        }
    }

    // POST: api/WorkshopFinishing/advance
    [HttpPost("advance")]
    [Authorize(Policy = "production.edit")]
    public async Task<IActionResult> AdvanceStage([FromBody] AdvanceStageRequest req, CancellationToken ct)
    {
        if (ActorId is not int actorId)
            return Forbid();

        try
        {
            await using var conn = await database.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);

            await using (var actorCmd = new NpgsqlCommand("SELECT set_config('app.current_user_id', @actorId, true);", conn, tx))
            {
                actorCmd.Parameters.AddWithValue("actorId", NpgsqlDbType.Text, actorId.ToString());
                await actorCmd.ExecuteNonQueryAsync(ct);
            }

            const string sql = "CALL sp_advance_finishing_stage(@jobId, @targetStage, @workerId, @status, @notes, @qcPassed);";
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, req.JobId);
            cmd.Parameters.AddWithValue("targetStage", NpgsqlDbType.Integer, req.TargetStage);
            cmd.Parameters.AddWithValue("workerId", NpgsqlDbType.Integer, (object?)req.WorkerId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("status", NpgsqlDbType.Varchar, req.Status);
            cmd.Parameters.AddWithValue("notes", NpgsqlDbType.Text, (object?)req.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("qcPassed", NpgsqlDbType.Boolean, (object?)req.QcPassed ?? DBNull.Value);

            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return Ok(new { message = $"Job {req.JobId} moved to Stage {req.TargetStage}." });
        }
        catch (PostgresException ex)
        {
            return BadRequest(new { error = ex.MessageText });
        }
    }

    // GET: api/WorkshopFinishing/{jobId}/history
    [HttpGet("{jobId:int}/history")]
    [Authorize(Policy = "production.view")]
    public async Task<IActionResult> GetJobHistory(int jobId, CancellationToken ct)
    {
        try
        {
            await using var conn = await database.OpenAsync(ct);
            const string sql = """
                SELECT finishing_id, stage, assigned_worker_id, status, qc_passed, notes, logged_at
                FROM finishing_logs
                WHERE job_id = @jobId
                ORDER BY logged_at DESC;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, jobId);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var logs = new List<object>();
            while (await reader.ReadAsync(ct))
            {
                logs.Add(new
                {
                    finishingId = reader.GetInt32(0),
                    stage = reader.GetInt32(1),
                    assignedWorkerId = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2),
                    status = reader.GetString(3),
                    qcPassed = reader.IsDBNull(4) ? (bool?)null : reader.GetBoolean(4),
                    notes = reader.IsDBNull(5) ? null : reader.GetString(5),
                    loggedAt = reader.GetFieldValue<DateTime>(6)
                });
            }

            return Ok(logs);
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "42703")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "Finishing log history columns are not aligned with woodflow_db yet."
            });
        }
    }
}
