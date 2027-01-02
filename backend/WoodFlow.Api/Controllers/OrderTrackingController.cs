using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Security;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;

namespace WoodFlow.Api.Controllers;

[ApiController]
[Route("api/tracking")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class OrderTrackingController(IOrderTrackingService trackingService) : ControllerBase
{
    private int? ActorId =>
        User.Identity?.IsAuthenticated == true &&
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) &&
        id > 0
            ? id
            : null;

    [HttpGet("dashboard")]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<TrackingDashboardDto>> GetDashboard(CancellationToken ct) =>
        Ok(await trackingService.GetDashboardAsync(ct));

    [HttpGet("orders")]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<IReadOnlyList<TrackedOrderDto>>> GetOrders(
        [FromQuery] string? stage,
        [FromQuery] bool historyOnly = false,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        try
        {
            return Ok(await trackingService.GetOrdersAsync(stage, historyOnly, search, ct));
        }
        catch (TrackingBusinessException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
    }

    [HttpGet("orders/{id:int}")]
    [Authorize(Policy = "production.view")]
    public async Task<ActionResult<TrackedOrderDetailDto>> GetOrderDetail(int id, CancellationToken ct)
    {
        var detail = await trackingService.GetOrderDetailAsync(id, ct);
        return detail is null ? NotFound(new { message = $"Tracked order #{id} not found." }) : Ok(detail);
    }

    [HttpPut("orders/{id:int}/stage")]
    [Authorize(Policy = "production.edit")]
    public async Task<ActionResult<TrackedOrderDetailDto>> UpdateStage(
        int id,
        [FromBody] UpdateTrackingStageRequest request,
        CancellationToken ct)
    {
        if (ActorId is not int actorId)
            return Forbid();

        try
        {
            return Ok(await trackingService.UpdateStageAsync(id, request, actorId, ct));
        }
        catch (TrackingBusinessException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
    }

    [HttpPut("orders/{id:int}")]
    [Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
    public async Task<ActionResult<TrackedOrderDetailDto>> EditOrder(
        int id,
        [FromBody] EditTrackedOrderRequest request,
        CancellationToken ct)
    {
        if (ActorId is not int actorId)
            return Forbid();

        try
        {
            return Ok(await trackingService.EditOrderAsync(id, request, actorId, ct));
        }
        catch (TrackingBusinessException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
    }

    [HttpPost("orders/{id:int}/cancel")]
    [Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
    public async Task<ActionResult<TrackedOrderDetailDto>> CancelOrder(
        int id,
        [FromBody] CancelTrackedOrderRequest request,
        CancellationToken ct)
    {
        if (ActorId is not int actorId)
            return Forbid();

        try
        {
            return Ok(await trackingService.CancelOrderAsync(id, request, actorId, ct));
        }
        catch (TrackingBusinessException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
    }
}
