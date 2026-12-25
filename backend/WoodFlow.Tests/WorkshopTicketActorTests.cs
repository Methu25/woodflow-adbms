using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Controllers;
using WoodFlow.Application.Carpentry;
using Xunit;

namespace WoodFlow.Tests;

public sealed class WorkshopTicketActorTests
{
    private static readonly CreateJobTicketRequest Ticket = new("Chair", "Teak", "Customer", "NORMAL", "Standard", null, 1, null);

    private static WorkshopCarpentryController Controller(IWorkshopCarpentryService service, string? id, bool authenticated)
    {
        var identity = new ClaimsIdentity(authenticated ? "test" : null);
        if (id != null) identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, id));
        return new WorkshopCarpentryController(service) {
            ControllerContext = new ControllerContext {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
            }
        };
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("invalid", true)]
    [InlineData("0", true)]
    [InlineData("-2", true)]
    [InlineData("37", false)]
    public async Task InvalidActorCannotReachTicketWriter(string? id, bool authenticated)
    {
        var controller = Controller(null!, id, authenticated);
        Assert.IsType<ForbidResult>((await controller.ApproveDesign(8, new(null, null))).Result);
        Assert.IsType<ForbidResult>((await controller.CompleteFramework(8, new(null))).Result);
        var result = await controller.CreateJob(Ticket);
        Assert.IsType<ForbidResult>(result.Result);
    }

    public class TicketWriter : DispatchProxy
    {
        public string ExpectedMethod { get; set; } = nameof(IWorkshopCarpentryService.CreateJobTicketAsync);

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Assert.Equal(ExpectedMethod, method!.Name);
            Assert.Equal(37, Assert.IsType<int>(args![0]));
            if (ExpectedMethod == nameof(IWorkshopCarpentryService.CreateJobTicketAsync)) Assert.Same(Ticket, args[1]);
            else Assert.Equal(8, Assert.IsType<int>(args[1]));
            return Task.FromResult(new ProductionJobSummaryDto(8, "JOB-8", null, "Chair", "Teak",
                "DESIGN_APPROVAL", "Customer", "NORMAL", "Standard", null, DateTime.UtcNow, false, null,
                null, null, null, 1, false, false, false));
        }
    }

    [Fact]
    public async Task AuthenticatedAccountReachesTicketWriter()
    {
        var writer = DispatchProxy.Create<IWorkshopCarpentryService, TicketWriter>();
        var result = await Controller(writer, "37", true).CreateJob(Ticket);
        Assert.IsType<CreatedAtActionResult>(result.Result);
        var controller = Controller(writer, "37", true);
        ((TicketWriter)writer).ExpectedMethod = nameof(writer.ApproveDesignAsync);
        Assert.IsType<OkObjectResult>((await controller.ApproveDesign(8, new(null, null))).Result);
        ((TicketWriter)writer).ExpectedMethod = nameof(writer.CompleteFrameworkAsync);
        Assert.IsType<OkObjectResult>((await controller.CompleteFramework(8, new(null))).Result);
    }
}
