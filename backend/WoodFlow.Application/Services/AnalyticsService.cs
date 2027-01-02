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

    public async Task<SalesOverviewDto> GetSalesOverviewAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var (start, end) = ResolveDateRange(from, to, defaultDays: 30);
        var spanDays = end.DayNumber - start.DayNumber + 1;
        var prevEnd = start.AddDays(-1);
        var prevStart = prevEnd.AddDays(-(spanDays - 1));

        var current = await repository.GetSalesPeriodTotalsAsync(start, end, ct);
        var previous = await repository.GetSalesPeriodTotalsAsync(prevStart, prevEnd, ct);

        var avgCurrent = current.ValidInvoiceCount > 0
            ? Math.Round(current.NetRetailSales / current.ValidInvoiceCount, 2, MidpointRounding.AwayFromZero)
            : 0m;
        var avgPrev = previous.ValidInvoiceCount > 0
            ? Math.Round(previous.NetRetailSales / previous.ValidInvoiceCount, 2, MidpointRounding.AwayFromZero)
            : 0m;

        return new SalesOverviewDto(
            start,
            end,
            prevStart,
            prevEnd,
            current.NetRetailSales,
            previous.NetRetailSales,
            ComputeChangePct(current.NetRetailSales, previous.NetRetailSales),
            current.CashCollected,
            previous.CashCollected,
            ComputeChangePct(current.CashCollected, previous.CashCollected),
            current.ValidInvoiceCount,
            previous.ValidInvoiceCount,
            current.TotalUnitsSold,
            previous.TotalUnitsSold,
            avgCurrent,
            avgPrev
        );
    }

    public Task<IReadOnlyList<SalesProductPerformanceDto>> GetSalesProductsAsync(
        DateOnly? from, DateOnly? to, string? sortBy, int limit, CancellationToken ct)
    {
        var (start, end) = ResolveDateRange(from, to, defaultDays: 30);
        var normalizedSort = string.Equals(sortBy?.Trim(), "quantity", StringComparison.OrdinalIgnoreCase)
            ? "quantity"
            : "revenue";
        return repository.GetSalesProductsAsync(start, end, normalizedSort, Math.Clamp(limit, 1, 100), ct);
    }

    public async Task<IReadOnlyList<SalesCategoryPerformanceDto>> GetSalesCategoriesAsync(
        DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var (start, end) = ResolveDateRange(from, to, defaultDays: 30);
        var rows = await repository.GetSalesCategoriesAsync(start, end, ct);
        var total = rows.Sum(r => r.NetRevenue);
        if (total <= 0m) return rows;

        return rows.Select(r => r with
        {
            RevenueSharePct = Math.Round((r.NetRevenue / total) * 100m, 2, MidpointRounding.AwayFromZero)
        }).ToList();
    }

    public Task<IReadOnlyList<SalesTrendPointDto>> GetSalesTrendsAsync(
        DateOnly? from, DateOnly? to, string? granularity, CancellationToken ct)
    {
        var normalizedGranularity = string.Equals(granularity?.Trim(), "monthly", StringComparison.OrdinalIgnoreCase)
            ? "monthly"
            : "daily";
        var defaultDays = normalizedGranularity == "monthly" ? 180 : 30;
        var (start, end) = ResolveDateRange(from, to, defaultDays);
        return repository.GetSalesTrendsAsync(start, end, normalizedGranularity, ct);
    }

    public async Task<IReadOnlyList<SalesPaymentMethodDto>> GetSalesPaymentMethodsAsync(
        DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var (start, end) = ResolveDateRange(from, to, defaultDays: 30);
        var rows = await repository.GetSalesPaymentMethodsAsync(start, end, ct);
        var total = rows.Sum(r => r.NetCollected);
        if (total <= 0m) return rows;

        return rows.Select(r => r with
        {
            SharePct = Math.Round((r.NetCollected / total) * 100m, 2, MidpointRounding.AwayFromZero)
        }).ToList();
    }

    private (DateOnly Start, DateOnly End) ResolveDateRange(DateOnly? from, DateOnly? to, int defaultDays)
    {
        var colomboToday = DateOnly.FromDateTime(timeProvider.GetUtcNow().ToOffset(ColomboOffset).DateTime);
        var end = to ?? colomboToday;
        var start = from ?? end.AddDays(-(defaultDays - 1));
        return (start, end);
    }

    private static decimal ComputeChangePct(decimal current, decimal previous) =>
        previous == 0m
            ? 0m
            : Math.Round(((current - previous) / Math.Abs(previous)) * 100m, 2, MidpointRounding.AwayFromZero);

    public static bool IsValidMonth(string? value) =>
        string.IsNullOrWhiteSpace(value) || MonthRegex().IsMatch(value.Trim());

    [GeneratedRegex(@"^\d{4}-(0[1-9]|1[0-2])$")]
    private static partial Regex MonthRegex();
}
