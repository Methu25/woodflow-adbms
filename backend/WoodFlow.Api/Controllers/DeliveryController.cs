using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using WoodFlow.Api.Models;

namespace WoodFlow.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DeliveryController : ControllerBase
{
    private readonly string _connectionString;

    public DeliveryController(IConfiguration config)
    {
        _connectionString = config.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Database connection string missing.");
    }

    // GET: api/Delivery
    [HttpGet]
    public async Task<IActionResult> GetSchedules()
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        const string sql = """
            SELECT d.*, p.furniture_item, p.target_delivery_date
            FROM delivery_schedules d
            JOIN production_jobs p ON p.job_id = d.job_id
            ORDER BY d.scheduled_date ASC;
            """;

        var schedules = await conn.QueryAsync(sql);
        return Ok(schedules);
    }

    // POST: api/Delivery/schedule
    [HttpPost("schedule")]
    public async Task<IActionResult> ScheduleDelivery([FromBody] ScheduleDeliveryRequest req)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        const string sql = """
            INSERT INTO delivery_schedules
                (job_id, customer_address, customer_phone, scheduled_date, driver_name, lorry_number, balance_due)
            VALUES
                (@JobId, @CustomerAddress, @CustomerPhone, @ScheduledDate, @DriverName, @LorryNumber, @BalanceDue)
            ON CONFLICT (job_id) DO UPDATE SET
                customer_address = EXCLUDED.customer_address,
                customer_phone = EXCLUDED.customer_phone,
                scheduled_date = EXCLUDED.scheduled_date,
                driver_name = EXCLUDED.driver_name,
                lorry_number = EXCLUDED.lorry_number,
                balance_due = EXCLUDED.balance_due
            RETURNING delivery_id;
            """;

        var deliveryId = await conn.ExecuteScalarAsync<int>(sql, req);
        return Ok(new { deliveryId, message = "Delivery scheduled successfully." });
    }

    // PUT: api/Delivery/{jobId}/complete
    [HttpPut("{jobId:int}/complete")]
    public async Task<IActionResult> CompleteHandover(int jobId, [FromBody] CompleteDeliveryRequest req)
    {
        try
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            const string sql = """
                UPDATE delivery_schedules
                SET delivery_status = 'DELIVERED',
                    final_balance_collected = @FinalBalanceCollected
                WHERE job_id = @JobId;
                """;

            var rows = await conn.ExecuteAsync(sql, new { JobId = jobId, req.FinalBalanceCollected });
            if (rows == 0)
                return NotFound(new { error = $"No delivery schedule found for Job {jobId}." });

            return Ok(new { message = $"Job {jobId} marked DELIVERED and moved to Stage 6." });
        }
        catch (PostgresException ex)
        {
            return BadRequest(new { error = ex.MessageText });
        }
    }
}