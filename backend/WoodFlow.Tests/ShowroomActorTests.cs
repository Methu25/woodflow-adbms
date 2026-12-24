using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Controllers;
using Xunit;

namespace WoodFlow.Tests;

public sealed class ShowroomActorTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("invalid", true)]
    [InlineData("0", true)]
    [InlineData("-2", true)]
    [InlineData("37", false)]
    public async Task InventoryPostingsRejectInvalidActorBeforeServiceAccess(string? id, bool authenticated)
    {
        var identity = new ClaimsIdentity(authenticated ? "test" : null);
        if (id != null) identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, id));
        var controller = new FinishedGoodsController(null!) {
            ControllerContext = new ControllerContext {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
            }
        };
        Assert.IsType<ForbidResult>(await controller.Create(null!, default));
        Assert.IsType<ForbidResult>(await controller.Update(1, null!, default));
        Assert.IsType<ForbidResult>(await controller.RecordMovement(null!, default));
        Assert.IsType<ForbidResult>(await controller.ApplyAudit(null!, default));
    }
}
