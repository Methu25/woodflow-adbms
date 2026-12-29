using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Controllers;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;
using Xunit;

namespace WoodFlow.Tests;

public sealed class RawMaterialActorTests
{
    private static readonly PostGoodsReceiptRequest Receipt = new(5, null, 3, 2, 10, "999", null);
    private static readonly IssueMaterialRequest Issue = new("JOB-5", 5, 1, "999", null);

    private static RawMaterialsController Controller(string? id, bool authenticated, IRawMaterialRepository repository)
    {
        var identity = new ClaimsIdentity(authenticated ? "test" : null);
        if (id is not null) identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, id));
        return new RawMaterialsController(new RawMaterialService(repository)) {
            ControllerContext = new ControllerContext {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
            }
        };
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("invalid", true)]
    [InlineData("0", true)]
    [InlineData("-7", true)]
    [InlineData("37", false)]
    public async Task BothPostsForbidInvalidActorsBeforeRepositoryAccess(string? id, bool authenticated)
    {
        var controller = Controller(id, authenticated, null!);
        Assert.IsType<ForbidResult>((await controller.PostGoodsReceipt(Receipt, default)).Result);
        Assert.IsType<ForbidResult>((await controller.IssueMaterial(Issue, default)).Result);
    }

    // Stop at the repository boundary so neither path needs database fixtures.
    public class RecordingRepository : DispatchProxy
    {
        public List<(string Method, int Actor)> Calls { get; } = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Calls.Add((method!.Name, (int)args![0]!));
            throw new RepositoryReachedException();
        }
    }

    private sealed class RepositoryReachedException : Exception { }

    [Fact]
    public async Task BothPostsPassAuthenticatedIdThroughServiceToRepository()
    {
        var repository = DispatchProxy.Create<IRawMaterialRepository, RecordingRepository>();
        var controller = Controller("37", true, repository);
        await Assert.ThrowsAsync<RepositoryReachedException>(() => controller.PostGoodsReceipt(Receipt, default));
        await Assert.ThrowsAsync<RepositoryReachedException>(() => controller.IssueMaterial(Issue, default));
        Assert.Collection(((RecordingRepository)repository).Calls,
            call => Assert.Equal((nameof(repository.RecordGoodsReceiptAsync), 37), call),
            call => Assert.Equal((nameof(repository.RecordConsumptionAsync), 37), call));
    }
}
