using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;

namespace WoodFlow.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DeliveryController(IFinishingService finishingService) : ControllerBase
{
    private int? ActorId =>
        User.Identity?.IsAuthenticated == true &&
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) &&
        id > 0
            ? id
            : null;

    [HttpGet]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<IReadOnlyList<DeliveryScheduleDto>>> GetSchedules(CancellationToken ct)
    {
        try
        {
            return Ok(await finishingService.GetDeliverySchedulesAsync(ct));
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "42703")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "Delivery schedules schema is not aligned with woodflow_db yet."
            });
        }
    }

    [HttpPost("schedule")]
    [Authorize(Policy = "production.edit")]
    public async Task<IActionResult> ScheduleDelivery([FromBody] ScheduleDeliveryRequest req, CancellationToken ct)
    {
        if (ActorId is not int actorId)
            return Forbid();

        try
        {
            var result = await finishingService.ScheduleDeliveryAsync(actorId, req, ct);
            return Ok(result);
        }
        catch (FinishingBusinessException ex)
        {
            return StatusCode(ex.StatusCode, new { error = ex.Message });
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "42703")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "Delivery schedules schema is not aligned with woodflow_db yet."
            });
        }
        catch (PostgresException ex)
        {
            return BadRequest(new { error = ex.MessageText });
        }
    }

    [HttpPut("{jobId:int}/complete")]
    [Authorize(Policy = "production.edit")]
    public async Task<IActionResult> CompleteHandover(int jobId, [FromBody] CompleteDeliveryRequest req, CancellationToken ct)
    {
        if (ActorId is not int actorId)
            return Forbid();

        try
        {
            var result = await finishingService.CompleteDeliveryAsync(actorId, jobId, req, ct);
            return Ok(result);
        }
        catch (FinishingBusinessException ex)
        {
            return StatusCode(ex.StatusCode, new { error = ex.Message });
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "42703")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "Delivery schedules schema is not aligned with woodflow_db yet."
            });
        }
        catch (PostgresException ex)
        {
            return BadRequest(new { error = ex.MessageText });
        }
    }
}
