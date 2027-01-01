using System.Text.RegularExpressions;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Application.Services;

public sealed partial class AnalyticsService(IAnalyticsRepository repository, TimeProvider timeProvider)
{
    private static readonly TimeSpan ColomboOffset = TimeSpan.FromHours(5.5);

    public async Task<ExecutiveDashboardDto> GetDashboardAsync(int months, CancellationToken ct)
    {
        var clampedMonths = Math.Clamp(months, 1, 24);
        var colomboNow = timeProvider.GetUtcNow().ToOffset(ColomboOffset);
        var today = DateOnly.FromDateTime(colomboNow.DateTime);
        var currentMonth = $"{colomboNow.Year:D4}-{colomboNow.Month:D2}";

        var todayCash = await repository.GetTodayCashAsync(today, ct);
        var outstanding = await repository.GetCustomerOutstandingAsync(null, 10, ct);
        var trends = await repository.GetMonthlyProfitAsync(null, null, clampedMonths, ct);
        var workshop = await repository.GetWorkshopProgressAsync(ct);

        var currentProfit = trends.FirstOrDefault(m => m.ReportMonth == currentMonth)
            ?? new MonthlyProfitSummaryDto(currentMonth, 0, 0, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);

        return new ExecutiveDashboardDto(
            today,
            currentMonth,
            todayCash,
            outstanding.TotalOutstandingBalance,
            outstanding.CustomerCount,
            currentProfit,
            workshop,
            trends,
            outstanding.Customers
        );
    }

    public Task<IReadOnlyList<DailyCashSummaryDto>> GetDailyCashAsync(
        DateOnly? from, DateOnly? to, int limit, CancellationToken ct) =>
        repository.GetDailyCashAsync(from, to, Math.Clamp(limit, 1, 366), ct);

    public Task<CustomerOutstandingResponseDto> GetCustomerOutstandingAsync(
        string? search, int limit, CancellationToken ct) =>
        repository.GetCustomerOutstandingAsync(search?.Trim(), Math.Clamp(limit, 1, 200), ct);

    public Task<IReadOnlyList<MonthlyRevenueSummaryDto>> GetMonthlyRevenueAsync(
        string? fromMonth, string? toMonth, int limit, CancellationToken ct) =>
        repository.GetMonthlyRevenueAsync(fromMonth, toMonth, Math.Clamp(limit, 1, 60), ct);

    public Task<IReadOnlyList<MonthlyExpenseSummaryDto>> GetMonthlyExpensesAsync(
        string? fromMonth, string? toMonth, int limit, CancellationToken ct) =>
        repository.GetMonthlyExpensesAsync(fromMonth, toMonth, Math.Clamp(limit, 1, 60), ct);

    public Task<IReadOnlyList<MonthlyProfitSummaryDto>> GetMonthlyProfitAsync(
        string? fromMonth, string? toMonth, int limit, CancellationToken ct) =>
        repository.GetMonthlyProfitAsync(fromMonth, toMonth, Math.Clamp(limit, 1, 60), ct);

    public Task<WorkshopProgressSummaryDto> GetWorkshopProgressAsync(CancellationToken ct) =>
        repository.GetWorkshopProgressAsync(ct);

    public async Task<AnalyticsRefreshResponseDto> RefreshMaterializedViewsAsync(CancellationToken ct)
    {
        await repository.RefreshMaterializedViewsAsync(ct);
        return new AnalyticsRefreshResponseDto(timeProvider.GetUtcNow());
    }

    public static bool IsValidMonth(string? value) =>
        string.IsNullOrWhiteSpace(value) || MonthRegex().IsMatch(value.Trim());

    [GeneratedRegex(@"^\d{4}-(0[1-9]|1[0-2])$")]
    private static partial Regex MonthRegex();
}
