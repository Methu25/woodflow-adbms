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
}
