using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Security;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Api.Controllers;

[ApiController, Route("api/audit-logs")]
[Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuditLogsController(IAuditLogsRepository repository) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] AuditLogQuery query, CancellationToken ct)
    {
        if (query.From > query.To) return BadRequest(new { message = "Invalid date range." });
        return Ok(await repository.ListAsync(query, ct));
    }
}
