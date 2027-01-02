using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Controllers;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;
using WoodFlow.Domain;
using Xunit;

namespace WoodFlow.Tests;

public sealed class WorkshopFinishingTests
{
    private sealed class InMemoryFinishingRepository : IFinishingRepository
    {
        public readonly Dictionary<int, string> JobStages = new();
        public readonly Dictionary<int, decimal?> AuthoritativeBalances = new();
        public readonly Dictionary<int, DeliveryScheduleDto> Deliveries = new();
        public readonly List<FinishingHistoryEntryDto> History = [];
        public AdvanceStageRequest? LastAdvanceRequest { get; private set; }
        public int LastActorId { get; private set; }
        private int _nextDeliveryId = 100;

        public Task<IReadOnlyList<KanbanJobDto>> GetKanbanBoardAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<KanbanJobDto>>([]);

        public Task<IReadOnlyList<FinishingHistoryEntryDto>> GetJobHistoryAsync(int jobId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FinishingHistoryEntryDto>>(History.Where(h => h.JobId == jobId).ToList());

        public Task<string?> GetJobStageAsync(int jobId, CancellationToken ct) =>
            Task.FromResult(JobStages.TryGetValue(jobId, out var stage) ? stage : null);

        public Task AdvanceStageAsync(int actorId, AdvanceStageRequest request, CancellationToken ct)
        {
            LastActorId = actorId;
            LastAdvanceRequest = request;
            JobStages[request.JobId] = request.TargetStage;
            History.Add(new FinishingHistoryEntryDto(
                History.Count + 1, request.JobId, request.TargetStage, request.WorkerId,
                request.Status, request.QcPassed, request.Notes, actorId, DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<DeliveryScheduleDto>> GetDeliverySchedulesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DeliveryScheduleDto>>(Deliveries.Values.ToList());

        public Task<decimal?> GetAuthoritativeRemainingBalanceAsync(int jobId, CancellationToken ct) =>
            Task.FromResult(AuthoritativeBalances.TryGetValue(jobId, out var bal) ? bal : null);

        public Task<int> ScheduleDeliveryAsync(
            int actorId, ScheduleDeliveryRequest request, decimal effectiveBalanceDue, CancellationToken ct)
        {
            LastActorId = actorId;
            var id = ++_nextDeliveryId;
            Deliveries[request.JobId] = new DeliveryScheduleDto(
                id, request.JobId, $"JOB-FIN-{request.JobId}", request.CustomerAddress,
                request.CustomerPhone, request.ScheduledDate, request.DriverName,
                request.LorryNumber, "SCHEDULED", effectiveBalanceDue, false, null, "Teak Bed", null);
            return Task.FromResult(id);
        }

        public Task<bool> CompleteDeliveryAsync(int actorId, int jobId, bool finalBalanceCollected, CancellationToken ct)
        {
            LastActorId = actorId;
            if (!Deliveries.TryGetValue(jobId, out var existing))
                return Task.FromResult(false);
            if (!finalBalanceCollected && existing.BalanceDue > 0m)
                throw new FinishingBusinessException($"Remaining balance LKR {existing.BalanceDue:N2} not collected.");
            JobStages[jobId] = FinishingStages.Delivery;
            return Task.FromResult(true);
        }
    }

    [Fact]
    public async Task AdvanceStage_AllowsSequentialFinishingTransitions()
    {
        var repo = new InMemoryFinishingRepository();
        repo.JobStages[1] = FinishingStages.TimberCuttingFramework;
        var svc = new FinishingService(repo);

        await svc.AdvanceStageAsync(7, new AdvanceStageRequest(1, FinishingStages.CushioningUpholstery, null, "IN_PROGRESS", "Handed over", null), default);
        Assert.Equal(FinishingStages.CushioningUpholstery, repo.JobStages[1]);
        Assert.Equal(7, repo.LastActorId);

        await svc.AdvanceStageAsync(7, new AdvanceStageRequest(1, FinishingStages.SandingSprayPolishing, null, "IN_PROGRESS", "Foam complete", null), default);
        Assert.Equal(FinishingStages.SandingSprayPolishing, repo.JobStages[1]);

        await svc.AdvanceStageAsync(7, new AdvanceStageRequest(1, FinishingStages.QualityInspection, null, "IN_PROGRESS", "Lacquer cured", null), default);
        Assert.Equal(FinishingStages.QualityInspection, repo.JobStages[1]);
    }

    [Theory]
    [InlineData(FinishingStages.DesignApproval, FinishingStages.CushioningUpholstery)]
    [InlineData(FinishingStages.TimberCuttingFramework, FinishingStages.QualityInspection)]
    [InlineData(FinishingStages.CushioningUpholstery, FinishingStages.Delivery)]
    public async Task AdvanceStage_RejectsSkippedOrPrematureTransitions(string currentStage, string targetStage)
    {
        var repo = new InMemoryFinishingRepository();
        repo.JobStages[2] = currentStage;
        var svc = new FinishingService(repo);

        await Assert.ThrowsAsync<FinishingBusinessException>(() =>
            svc.AdvanceStageAsync(7, new AdvanceStageRequest(2, targetStage, null, "IN_PROGRESS", null, null), default));
    }

    [Theory]
    [InlineData(FinishingStages.CushioningUpholstery)]
    [InlineData(FinishingStages.SandingSprayPolishing)]
    public async Task QcFail_RoutesBackToStage3OrStage4(string reworkStage)
    {
        var repo = new InMemoryFinishingRepository();
        repo.JobStages[3] = FinishingStages.QualityInspection;
        var svc = new FinishingService(repo);

        var result = await svc.AdvanceStageAsync(
            9,
            new AdvanceStageRequest(3, reworkStage, null, "FAILED", "Surface blemish", true),
            default);

        Assert.Contains(reworkStage, result.Message);
        Assert.Equal(reworkStage, repo.JobStages[3]);
        Assert.False(repo.LastAdvanceRequest?.QcPassed);
    }

    [Fact]
    public async Task QcFail_RejectsRollbackToDeliveryOrFromNonQcStage()
    {
        var repo = new InMemoryFinishingRepository();
        repo.JobStages[4] = FinishingStages.QualityInspection;
        repo.JobStages[5] = FinishingStages.CushioningUpholstery;
        var svc = new FinishingService(repo);

        await Assert.ThrowsAsync<FinishingBusinessException>(() =>
            svc.AdvanceStageAsync(9, new AdvanceStageRequest(4, FinishingStages.Delivery, null, "FAILED", "Bad", false), default));

        await Assert.ThrowsAsync<FinishingBusinessException>(() =>
            svc.AdvanceStageAsync(9, new AdvanceStageRequest(5, FinishingStages.CushioningUpholstery, null, "FAILED", "Bad", false), default));
    }

    [Fact]
    public async Task ScheduleDelivery_EnforcesStageAndAuthoritativeBalanceGuard()
    {
        var repo = new InMemoryFinishingRepository();
        repo.JobStages[10] = FinishingStages.CushioningUpholstery;
        repo.JobStages[11] = FinishingStages.QualityInspection;
        repo.AuthoritativeBalances[11] = 65000m;
        var svc = new FinishingService(repo);

        // Cannot schedule before Stage 5 QC
        await Assert.ThrowsAsync<FinishingBusinessException>(() =>
            svc.ScheduleDeliveryAsync(5, new ScheduleDeliveryRequest(10, "No 45, Kottawa", "0771234567", DateTime.Today, "Kamal", null, 0m), default));

        // Cannot schedule with negative balance
        await Assert.ThrowsAsync<FinishingBusinessException>(() =>
            svc.ScheduleDeliveryAsync(5, new ScheduleDeliveryRequest(11, "No 45, Kottawa", "0771234567", DateTime.Today, "Kamal", null, -100m), default));

        // Cannot under-report authoritative custom order remaining balance
        await Assert.ThrowsAsync<FinishingBusinessException>(() =>
            svc.ScheduleDeliveryAsync(5, new ScheduleDeliveryRequest(11, "No 45, Kottawa", "0771234567", DateTime.Today, "Kamal", null, 10000m), default));

        // Succeeds with exact authoritative remaining balance
        var scheduled = await svc.ScheduleDeliveryAsync(
            5, new ScheduleDeliveryRequest(11, "No 45, Kottawa", "0771234567", DateTime.Today, "Kamal", "WP LH-4521", 65000m), default);
        Assert.True(scheduled.DeliveryId > 0);
        Assert.Equal(65000m, repo.Deliveries[11].BalanceDue);
    }

    [Fact]
    public void Controllers_EnforceProductionViewAndEditPolicies()
    {
        AssertPolicy(typeof(WorkshopFinishingController), nameof(WorkshopFinishingController.GetKanbanBoard), "production.view");
        AssertPolicy(typeof(WorkshopFinishingController), nameof(WorkshopFinishingController.GetJobHistory), "production.view");
        AssertPolicy(typeof(WorkshopFinishingController), nameof(WorkshopFinishingController.AdvanceStage), "production.edit");

        AssertPolicy(typeof(DeliveryController), nameof(DeliveryController.GetSchedules), "production.view");
        AssertPolicy(typeof(DeliveryController), nameof(DeliveryController.ScheduleDelivery), "production.edit");
        AssertPolicy(typeof(DeliveryController), nameof(DeliveryController.CompleteHandover), "production.edit");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("0", true)]
    [InlineData("12", false)]
    public async Task MutationEndpoints_ForbidInvalidOrUnauthenticatedActor(string? id, bool authenticated)
    {
        var identity = new ClaimsIdentity(authenticated ? "test" : null);
        if (id is not null)
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, id));

        var httpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        var svc = new FinishingService(new InMemoryFinishingRepository());

        var finishingController = new WorkshopFinishingController(svc)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        var deliveryController = new DeliveryController(svc)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        Assert.IsType<ForbidResult>(await finishingController.AdvanceStage(
            new AdvanceStageRequest(1, FinishingStages.CushioningUpholstery, null, "IN_PROGRESS", null, null), default));
        Assert.IsType<ForbidResult>(await deliveryController.ScheduleDelivery(
            new ScheduleDeliveryRequest(1, "No 45, Kottawa", "0771234567", DateTime.Today, "Kamal", null, 0m), default));
        Assert.IsType<ForbidResult>(await deliveryController.CompleteHandover(
            1, new CompleteDeliveryRequest(true), default));
    }

    private static void AssertPolicy(Type controllerType, string methodName, string expectedPolicy)
    {
        var method = controllerType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(method);
        var authorize = method!.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList();
        Assert.Contains(authorize, a => a.Policy == expectedPolicy);
    }
}
