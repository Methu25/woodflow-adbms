using System.Security.Claims;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Application.Carpentry;

namespace WoodFlow.Api.Controllers;

[ApiController]
[Route("api/workshop")]
[Authorize]
public class WorkshopCarpentryController : ControllerBase
{
    private readonly IWorkshopCarpentryService _carpentryService;

    public WorkshopCarpentryController(IWorkshopCarpentryService carpentryService)
    {
        _carpentryService = carpentryService;
    }

    private int? ActorId => User.Identity?.IsAuthenticated == true &&
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id > 0 ? id : null;

    [HttpGet("jobs")]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<IReadOnlyList<ProductionJobSummaryDto>>> GetJobs(
        [FromQuery] string? stage,
        [FromQuery] string? timberType,
        [FromQuery] string? search)
    {
        var jobs = await _carpentryService.GetJobsAsync(stage, timberType, search);
        return Ok(jobs);
    }

    [HttpGet("jobs/{id:int}")]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<ProductionJobSummaryDto>> GetJobById(int id)
    {
        var job = await _carpentryService.GetJobByIdAsync(id);
        if (job == null) return NotFound(new { message = $"Job #{id} not found." });
        return Ok(job);
    }

    [HttpPost("jobs")]
    [Authorize(Policy = "production.create")]
    public async Task<ActionResult<ProductionJobSummaryDto>> CreateJob([FromBody] CreateJobTicketRequest request)
    {
        if (ActorId is not int actorId)
            return Forbid();

        if (string.IsNullOrWhiteSpace(request.FurnitureType) || string.IsNullOrWhiteSpace(request.TimberType))
        {
            return BadRequest(new { message = "Furniture type and timber type are required." });
        }

        var created = await _carpentryService.CreateJobTicketAsync(actorId, request);
        return CreatedAtAction(nameof(GetJobById), new { id = created.JobId }, created);
    }

    [HttpPut("jobs/{id:int}/design-signoff")]
    [Authorize(Policy = "production.edit")]
    public async Task<ActionResult<ProductionJobSummaryDto>> ApproveDesign(int id, [FromBody] ApproveDesignRequest request)
    {
        if (ActorId is not int actorId) return Forbid();

        var updated = await _carpentryService.ApproveDesignAsync(actorId, id, request);
        return Ok(updated);
    }

    [HttpPut("jobs/{id:int}/assign-carpenter")]
    [Authorize(Policy = "production.edit")]
    public async Task<ActionResult<ProductionJobSummaryDto>> AssignCarpenter(int id, [FromBody] AssignCarpenterRequest request)
    {
        if (request.CarpenterId <= 0) return BadRequest(new { message = "Valid craftsman ID required." });
        var updated = await _carpentryService.AssignCarpenterAsync(id, request);
        return Ok(updated);
    }

    [HttpPut("jobs/{id:int}/checklist")]
    [Authorize(Policy = "production.edit")]
    public async Task<ActionResult<ProductionJobSummaryDto>> UpdateChecklist(int id, [FromBody] FrameworkChecklistRequest request)
    {
        var updated = await _carpentryService.UpdateChecklistAsync(id, request);
        return Ok(updated);
    }

    [HttpPut("jobs/{id:int}/framework-complete")]
    [Authorize(Policy = "production.edit")]
    public async Task<ActionResult<ProductionJobSummaryDto>> CompleteFramework(int id, [FromBody] CompleteFrameworkRequest request)
    {
        if (ActorId is not int actorId) return Forbid();

        try
        {
            var updated = await _carpentryService.CompleteFrameworkAsync(actorId, id, request);
            return Ok(updated);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("jobs/{id:int}/history")]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<IReadOnlyList<JobStageHistoryDto>>> GetJobHistory(int id)
    {
        var history = await _carpentryService.GetJobHistoryAsync(id);
        return Ok(history);
    }

    [HttpGet("craftsmen")]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<IReadOnlyList<CraftsmanOptionDto>>> GetCraftsmen()
    {
        var craftsmen = await _carpentryService.GetCraftsmenAsync();
        return Ok(craftsmen);
    }
}
