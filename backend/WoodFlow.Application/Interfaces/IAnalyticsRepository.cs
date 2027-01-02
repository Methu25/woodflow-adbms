using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Interfaces;

public interface IAnalyticsRepository
{
    Task<IReadOnlyList<DailyCashSummaryDto>> GetDailyCashAsync(DateOnly? from, DateOnly? to, int limit, CancellationToken ct);
    Task<DailyCashSummaryDto> GetTodayCashAsync(DateOnly today, CancellationToken ct);
    Task<CustomerOutstandingResponseDto> GetCustomerOutstandingAsync(string? search, int limit, CancellationToken ct);
    Task<IReadOnlyList<MonthlyRevenueSummaryDto>> GetMonthlyRevenueAsync(string? fromMonth, string? toMonth, int limit, CancellationToken ct);
    Task<IReadOnlyList<MonthlyExpenseSummaryDto>> GetMonthlyExpensesAsync(string? fromMonth, string? toMonth, int limit, CancellationToken ct);
    Task<IReadOnlyList<MonthlyProfitSummaryDto>> GetMonthlyProfitAsync(string? fromMonth, string? toMonth, int limit, CancellationToken ct);
    Task<WorkshopProgressSummaryDto> GetWorkshopProgressAsync(CancellationToken ct);
    Task RefreshMaterializedViewsAsync(CancellationToken ct);

    Task<SalesPeriodTotals> GetSalesPeriodTotalsAsync(DateOnly from, DateOnly to, CancellationToken ct);
    Task<IReadOnlyList<SalesProductPerformanceDto>> GetSalesProductsAsync(DateOnly from, DateOnly to, string sortBy, int limit, CancellationToken ct);
    Task<IReadOnlyList<SalesCategoryPerformanceDto>> GetSalesCategoriesAsync(DateOnly from, DateOnly to, CancellationToken ct);
    Task<IReadOnlyList<SalesTrendPointDto>> GetSalesTrendsAsync(DateOnly from, DateOnly to, string granularity, CancellationToken ct);
    Task<IReadOnlyList<SalesPaymentMethodDto>> GetSalesPaymentMethodsAsync(DateOnly from, DateOnly to, CancellationToken ct);
}
