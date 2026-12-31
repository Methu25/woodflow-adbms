using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Controllers;
using WoodFlow.Api.Security;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;
using Xunit;

namespace WoodFlow.Tests;

public sealed class AnalyticsTests
{
    [Fact]
    public void AnalyticsController_RequiresOwnerOnlyPolicy()
    {
        var attr = typeof(AnalyticsController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(AuthorizationPolicies.OwnerOnly, attr.Policy);
    }

    [Fact]
    public async Task GetDailyCash_RejectsInvertedDateRange()
    {
        var controller = new AnalyticsController(new AnalyticsService(new StubAnalyticsRepository(), TimeProvider.System));
        var result = await controller.GetDailyCash(new DateOnly(2026, 12, 31), new DateOnly(2026, 12, 1), 31, default);
        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Theory]
    [InlineData("2026-13", null)]
    [InlineData("2026/12", null)]
    [InlineData("2026-12", "2026-10")]
    public async Task MonthlyEndpoints_RejectInvalidOrInvertedMonthFilters(string? fromMonth, string? toMonth)
    {
        var controller = new AnalyticsController(new AnalyticsService(new StubAnalyticsRepository(), TimeProvider.System));
        Assert.IsType<BadRequestObjectResult>(await controller.GetMonthlyRevenue(fromMonth, toMonth, 12, default));
        Assert.IsType<BadRequestObjectResult>(await controller.GetMonthlyExpenses(fromMonth, toMonth, 12, default));
        Assert.IsType<BadRequestObjectResult>(await controller.GetMonthlyProfit(fromMonth, toMonth, 12, false, default));
    }

    [Fact]
    public async Task GetDashboard_HandlesEmptyDatasetsSafely_AndRespectsRefreshTtl()
    {
        var repo = new StubAnalyticsRepository();
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 31, 6, 0, 0, TimeSpan.Zero));
        var service = new AnalyticsService(repo, clock);

        var first = await service.GetDashboardAsync(6, forceRefresh: false, default);
        var second = await service.GetDashboardAsync(6, forceRefresh: false, default);
        var forced = await service.GetDashboardAsync(6, forceRefresh: true, default);

        Assert.Equal(1, repo.RefreshCount - 1); // 1st refreshed, 2nd skipped via TTL, 3rd forced => total 2
        Assert.Equal(2, repo.RefreshCount);
        Assert.Equal("2026-12", first.CurrentMonth);
        Assert.Equal(0m, first.TotalOutstandingBalance);
        Assert.Equal(0m, first.CurrentMonthProfit.NetProfit);
        Assert.Equal(0, second.WorkshopProgress.TotalJobs);
        Assert.Equal(0, forced.OutstandingCustomerCount);
    }

    [Fact]
    public async Task GetDashboard_PicksCurrentColomboMonthFromTrends()
    {
        var repo = new StubAnalyticsRepository
        {
            ProfitRows =
            [
                new MonthlyProfitSummaryDto("2026-12", 4, 2, 180000m, 75000m, 255000m, 95000m, 60000m, 5000m, 160000m, 160000m, 95000m),
                new MonthlyProfitSummaryDto("2026-11", 2, 0, 90000m, 0m, 90000m, 30000m, 0m, 2000m, 32000m, 60000m, 58000m),
            ]
        };
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 31, 19, 0, 0, TimeSpan.Zero)); // 2027-01-01 00:30 Colombo
        var service = new AnalyticsService(repo, clock);

        var janDashboard = await service.GetDashboardAsync(6, forceRefresh: true, default);
        Assert.Equal("2027-01", janDashboard.CurrentMonth);
        Assert.Equal(0m, janDashboard.CurrentMonthProfit.TotalNetRevenue);

        var decClock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero)); // 2026-12-31 17:30 Colombo
        var decService = new AnalyticsService(repo, decClock);
        var decDashboard = await decService.GetDashboardAsync(6, forceRefresh: true, default);
        Assert.Equal("2026-12", decDashboard.CurrentMonth);
        Assert.Equal(95000m, decDashboard.CurrentMonthProfit.NetProfit);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubAnalyticsRepository : IAnalyticsRepository
    {
        public int RefreshCount { get; private set; }
        public IReadOnlyList<MonthlyProfitSummaryDto> ProfitRows { get; init; } = [];

        public Task<IReadOnlyList<DailyCashSummaryDto>> GetDailyCashAsync(DateOnly? from, DateOnly? to, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DailyCashSummaryDto>>([]);

        public Task<DailyCashSummaryDto> GetTodayCashAsync(DateOnly today, CancellationToken ct) =>
            Task.FromResult(new DailyCashSummaryDto(today, 0m, 0m, 0m, 0m, "NOT_OPENED", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m));

        public Task<CustomerOutstandingResponseDto> GetCustomerOutstandingAsync(string? search, int limit, CancellationToken ct) =>
            Task.FromResult(new CustomerOutstandingResponseDto(0m, 0, []));

        public Task<IReadOnlyList<MonthlyRevenueSummaryDto>> GetMonthlyRevenueAsync(string? fromMonth, string? toMonth, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MonthlyRevenueSummaryDto>>([]);

        public Task<IReadOnlyList<MonthlyExpenseSummaryDto>> GetMonthlyExpensesAsync(string? fromMonth, string? toMonth, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MonthlyExpenseSummaryDto>>([]);

        public Task<IReadOnlyList<MonthlyProfitSummaryDto>> GetMonthlyProfitAsync(string? fromMonth, string? toMonth, int limit, CancellationToken ct) =>
            Task.FromResult(ProfitRows);

        public Task<WorkshopProgressSummaryDto> GetWorkshopProgressAsync(CancellationToken ct) =>
            Task.FromResult(new WorkshopProgressSummaryDto(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

        public Task RefreshMaterializedViewsAsync(CancellationToken ct)
        {
            RefreshCount++;
            return Task.CompletedTask;
        }
    }
}
