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
public sealed class WorkshopFinishingController(IFinishingService finishingService) : ControllerBase
{
    private int? ActorId =>
        User.Identity?.IsAuthenticated == true &&
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) &&
        id > 0
            ? id
            : null;

    [HttpGet("kanban")]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<IReadOnlyList<KanbanJobDto>>> GetKanbanBoard(CancellationToken ct)
    {
        try
        {
            return Ok(await finishingService.GetKanbanBoardAsync(ct));
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "42703")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "Finishing Kanban schema is not aligned with woodflow_db yet. Apply migration 027_finishing_delivery.sql first."
            });
        }
    }

    [HttpPost("advance")]
    [Authorize(Policy = "production.edit")]
    public async Task<IActionResult> AdvanceStage([FromBody] AdvanceStageRequest req, CancellationToken ct)
    {
        if (ActorId is not int actorId)
            return Forbid();

        try
        {
            var result = await finishingService.AdvanceStageAsync(actorId, req, ct);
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
                error = "Finishing Kanban schema is not aligned with woodflow_db yet."
            });
        }
        catch (PostgresException ex)
        {
            return BadRequest(new { error = ex.MessageText });
        }
    }

    [HttpGet("{jobId:int}/history")]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<IReadOnlyList<FinishingHistoryEntryDto>>> GetJobHistory(int jobId, CancellationToken ct)
    {
        try
        {
            return Ok(await finishingService.GetJobHistoryAsync(jobId, ct));
        }
        catch (FinishingBusinessException ex)
        {
            return StatusCode(ex.StatusCode, new { error = ex.Message });
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "42703")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "Finishing log history table is not aligned with woodflow_db yet."
            });
        }
    }
}
