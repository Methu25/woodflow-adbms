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
public sealed class DeliveryController(Database database) : ControllerBase
{
    private int? ActorId =>
        User.Identity?.IsAuthenticated == true &&
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) &&
        id > 0
            ? id
            : null;

    // GET: api/Delivery
    [HttpGet]
    [Authorize(Policy = "production.view")]
    public async Task<IActionResult> GetSchedules(CancellationToken ct)
    {
        try
        {
            await using var conn = await database.OpenAsync(ct);
            const string sql = """
                SELECT
                    d.delivery_id,
                    d.job_id,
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
                FROM delivery_schedules d
                JOIN production_jobs p ON p.job_id = d.job_id
                ORDER BY d.scheduled_date ASC;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var schedules = new List<object>();
            while (await reader.ReadAsync(ct))
            {
                schedules.Add(new
                {
                    deliveryId = reader.GetInt32(0),
                    jobId = reader.GetInt32(1),
                    customerAddress = reader.GetString(2),
                    customerPhone = reader.GetString(3),
                    scheduledDate = reader.GetFieldValue<DateTime>(4),
                    driverName = reader.GetString(5),
                    lorryNumber = reader.IsDBNull(6) ? null : reader.GetString(6),
                    deliveryStatus = reader.GetString(7),
                    balanceDue = reader.GetDecimal(8),
                    finalBalanceCollected = reader.GetBoolean(9),
                    deliveredAt = reader.IsDBNull(10) ? (DateTime?)null : reader.GetFieldValue<DateTime>(10),
                    furnitureItem = reader.GetString(11),
                    targetDeliveryDate = reader.IsDBNull(12) ? (DateTime?)null : reader.GetFieldValue<DateTime>(12)
                });
            }

            return Ok(schedules);
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "42703")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "Delivery schedules schema is not aligned with woodflow_db yet."
            });
        }
    }

    // POST: api/Delivery/schedule
    [HttpPost("schedule")]
    [Authorize(Policy = "production.edit")]
    public async Task<IActionResult> ScheduleDelivery([FromBody] ScheduleDeliveryRequest req, CancellationToken ct)
    {
        if (ActorId is null)
            return Forbid();

        try
        {
            await using var conn = await database.OpenAsync(ct);
            const string sql = """
                INSERT INTO delivery_schedules
                    (job_id, customer_address, customer_phone, scheduled_date, driver_name, lorry_number, balance_due)
                VALUES
                    (@jobId, @customerAddress, @customerPhone, @scheduledDate, @driverName, @lorryNumber, @balanceDue)
                ON CONFLICT (job_id) DO UPDATE SET
                    customer_address = EXCLUDED.customer_address,
                    customer_phone = EXCLUDED.customer_phone,
                    scheduled_date = EXCLUDED.scheduled_date,
                    driver_name = EXCLUDED.driver_name,
                    lorry_number = EXCLUDED.lorry_number,
                    balance_due = EXCLUDED.balance_due
                RETURNING delivery_id;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, req.JobId);
            cmd.Parameters.AddWithValue("customerAddress", NpgsqlDbType.Text, req.CustomerAddress);
            cmd.Parameters.AddWithValue("customerPhone", NpgsqlDbType.Varchar, req.CustomerPhone);
            cmd.Parameters.AddWithValue("scheduledDate", NpgsqlDbType.Date, req.ScheduledDate.Date);
            cmd.Parameters.AddWithValue("driverName", NpgsqlDbType.Varchar, req.DriverName);
            cmd.Parameters.AddWithValue("lorryNumber", NpgsqlDbType.Varchar, (object?)req.LorryNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue("balanceDue", NpgsqlDbType.Numeric, req.BalanceDue);

            var scalar = await cmd.ExecuteScalarAsync(ct);
            var deliveryId = scalar is int id ? id : Convert.ToInt32(scalar);
            return Ok(new { deliveryId, message = "Delivery scheduled successfully." });
        }
        catch (PostgresException ex)
        {
            return BadRequest(new { error = ex.MessageText });
        }
    }

    // PUT: api/Delivery/{jobId}/complete
    [HttpPut("{jobId:int}/complete")]
    [Authorize(Policy = "production.edit")]
    public async Task<IActionResult> CompleteHandover(int jobId, [FromBody] CompleteDeliveryRequest req, CancellationToken ct)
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

            const string sql = """
                UPDATE delivery_schedules
                SET delivery_status = 'DELIVERED',
                    final_balance_collected = @finalBalanceCollected
                WHERE job_id = @jobId;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("jobId", NpgsqlDbType.Integer, jobId);
            cmd.Parameters.AddWithValue("finalBalanceCollected", NpgsqlDbType.Boolean, req.FinalBalanceCollected);

            var rows = await cmd.ExecuteNonQueryAsync(ct);
            if (rows == 0)
            {
                await tx.RollbackAsync(ct);
                return NotFound(new { error = $"No delivery schedule found for Job {jobId}." });
            }

            await tx.CommitAsync(ct);
            return Ok(new { message = $"Job {jobId} marked DELIVERED and moved to Stage 6." });
        }
        catch (PostgresException ex)
        {
            return BadRequest(new { error = ex.MessageText });
        }
    }
}
