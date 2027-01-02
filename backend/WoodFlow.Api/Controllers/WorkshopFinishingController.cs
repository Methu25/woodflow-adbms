using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using WoodFlow.Api.Models;

namespace WoodFlow.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class WorkshopFinishingController : ControllerBase
{
    private readonly string _connectionString;

    public WorkshopFinishingController(IConfiguration config)
    {
        _connectionString = config.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Database connection string missing.");
    }

    // GET: api/WorkshopFinishing/kanban
    [HttpGet("kanban")]
    public async Task<ActionResult<IEnumerable<KanbanJobDto>>> GetKanbanBoard()
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        const string sql = """
            SELECT
                job_id AS JobId,
                order_id AS OrderId,
                furniture_item AS FurnitureItem,
                wood_type AS WoodType,
                current_stage AS CurrentStage,
                target_delivery_date AS TargetDeliveryDate,
                latest_status AS LatestStatus,
                assigned_worker_id AS AssignedWorkerId,
                qc_passed AS QcPassed,
                latest_notes AS LatestNotes,
                last_stage_update AS LastStageUpdate,
                delivery_id AS DeliveryId,
                scheduled_date AS ScheduledDate,
                driver_name AS DriverName,
                delivery_status AS DeliveryStatus,
                balance_due AS BalanceDue,
                final_balance_collected AS FinalBalanceCollected
            FROM vw_finishing_kanban;
            """;

        var jobs = await conn.QueryAsync<KanbanJobDto>(sql);
        return Ok(jobs);
    }

    // POST: api/WorkshopFinishing/advance
    [HttpPost("advance")]
    public async Task<IActionResult> AdvanceStage([FromBody] AdvanceStageRequest req)
    {
        try
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            const string sql = """
                CALL sp_advance_finishing_stage(
                    @JobId, @TargetStage, @WorkerId, @Status, @Notes, @QcPassed
                );
                """;

            await conn.ExecuteAsync(sql, req);
            return Ok(new { message = $"Job {req.JobId} moved to Stage {req.TargetStage}." });
        }
        catch (PostgresException ex)
        {
            return BadRequest(new { error = ex.MessageText });
        }
    }

    // GET: api/WorkshopFinishing/{jobId}/history
    [HttpGet("{jobId:int}/history")]
    public async Task<IActionResult> GetJobHistory(int jobId)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        const string sql = """
            SELECT finishing_id, stage, assigned_worker_id, status, qc_passed, notes, logged_at
            FROM finishing_logs
            WHERE job_id = @jobId
            ORDER BY logged_at DESC;
            """;

        var logs = await conn.QueryAsync(sql, new { jobId });
        return Ok(logs);
    }
}