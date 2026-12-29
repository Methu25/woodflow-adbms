using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Security;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Api.Controllers;

[ApiController]
[Route("api/notifications")]
[Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class NotificationsController(IOwnerNotificationRepository repository) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<OwnerNotificationFeedDto>> GetRecent(
        CancellationToken ct,
        [FromQuery] int limit = 50) =>
        Ok(await repository.GetRecentAsync(limit, ct));

    [HttpPost("{id:long:min(1)}/read")]
    public async Task<IActionResult> MarkRead(long id, CancellationToken ct) =>
        await repository.MarkReadAsync(id, ct)
            ? NoContent()
            : NotFound(new { message = "Notification not found." });

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        var updated = await repository.MarkAllReadAsync(ct);
        return Ok(new { markedRead = updated });
    }
}
