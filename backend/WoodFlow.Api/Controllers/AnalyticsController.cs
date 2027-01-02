using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Security;
using WoodFlow.Application.Services;

namespace WoodFlow.Api.Controllers;

[ApiController, Route("api/analytics")]
[Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AnalyticsController(AnalyticsService service) : ControllerBase
{
    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard(
        [FromQuery] int months = 6,
        CancellationToken ct = default) =>
        Ok(await service.GetDashboardAsync(months, ct));

    [HttpGet("daily-cash")]
    public async Task<IActionResult> GetDailyCash(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] int limit = 31,
        CancellationToken ct = default)
    {
        if (from.HasValue && to.HasValue && from > to)
            return BadRequest(new { message = "Invalid date range: 'from' must be on or before 'to'." });

        return Ok(await service.GetDailyCashAsync(from, to, limit, ct));
    }

    [HttpGet("customer-outstanding")]
    public async Task<IActionResult> GetCustomerOutstanding(
        [FromQuery] string? search = null,
        [FromQuery] int limit = 50,
        CancellationToken ct = default) =>
        Ok(await service.GetCustomerOutstandingAsync(search, limit, ct));

    [HttpGet("monthly-revenue")]
    public async Task<IActionResult> GetMonthlyRevenue(
        [FromQuery] string? fromMonth = null,
        [FromQuery] string? toMonth = null,
        [FromQuery] int limit = 12,
        CancellationToken ct = default)
    {
        if (!ValidateMonthRange(fromMonth, toMonth, out var error))
            return BadRequest(new { message = error });

        return Ok(await service.GetMonthlyRevenueAsync(fromMonth, toMonth, limit, ct));
    }

    [HttpGet("monthly-expenses")]
    public async Task<IActionResult> GetMonthlyExpenses(
        [FromQuery] string? fromMonth = null,
        [FromQuery] string? toMonth = null,
        [FromQuery] int limit = 12,
        CancellationToken ct = default)
    {
        if (!ValidateMonthRange(fromMonth, toMonth, out var error))
            return BadRequest(new { message = error });

        return Ok(await service.GetMonthlyExpensesAsync(fromMonth, toMonth, limit, ct));
    }

    [HttpGet("monthly-profit")]
    public async Task<IActionResult> GetMonthlyProfit(
        [FromQuery] string? fromMonth = null,
        [FromQuery] string? toMonth = null,
        [FromQuery] int limit = 12,
        CancellationToken ct = default)
    {
        if (!ValidateMonthRange(fromMonth, toMonth, out var error))
            return BadRequest(new { message = error });

        return Ok(await service.GetMonthlyProfitAsync(fromMonth, toMonth, limit, ct));
    }

    [HttpGet("workshop-progress")]
    public async Task<IActionResult> GetWorkshopProgress(CancellationToken ct = default) =>
        Ok(await service.GetWorkshopProgressAsync(ct));

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh(CancellationToken ct = default) =>
        Ok(await service.RefreshMaterializedViewsAsync(ct));

    [HttpGet("sales/overview")]
    public async Task<IActionResult> GetSalesOverview(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        CancellationToken ct = default)
    {
        if (from.HasValue && to.HasValue && from > to)
            return BadRequest(new { message = "Invalid date range: 'from' must be on or before 'to'." });

        return Ok(await service.GetSalesOverviewAsync(from, to, ct));
    }

    [HttpGet("sales/products")]
    public async Task<IActionResult> GetSalesProducts(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] string sortBy = "revenue",
        [FromQuery] int limit = 10,
        CancellationToken ct = default)
    {
        if (from.HasValue && to.HasValue && from > to)
            return BadRequest(new { message = "Invalid date range: 'from' must be on or before 'to'." });
        if (!string.Equals(sortBy, "revenue", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(sortBy, "quantity", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Invalid sortBy: expected 'revenue' or 'quantity'." });

        return Ok(await service.GetSalesProductsAsync(from, to, sortBy, limit, ct));
    }

    [HttpGet("sales/categories")]
    public async Task<IActionResult> GetSalesCategories(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        CancellationToken ct = default)
    {
        if (from.HasValue && to.HasValue && from > to)
            return BadRequest(new { message = "Invalid date range: 'from' must be on or before 'to'." });

        return Ok(await service.GetSalesCategoriesAsync(from, to, ct));
    }

    [HttpGet("sales/trends")]
    public async Task<IActionResult> GetSalesTrends(
        [FromQuery] string granularity = "daily",
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        CancellationToken ct = default)
    {
        if (from.HasValue && to.HasValue && from > to)
            return BadRequest(new { message = "Invalid date range: 'from' must be on or before 'to'." });
        if (!string.Equals(granularity, "daily", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(granularity, "monthly", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Invalid granularity: expected 'daily' or 'monthly'." });

        return Ok(await service.GetSalesTrendsAsync(from, to, granularity, ct));
    }

    [HttpGet("sales/payment-methods")]
    public async Task<IActionResult> GetSalesPaymentMethods(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        CancellationToken ct = default)
    {
        if (from.HasValue && to.HasValue && from > to)
            return BadRequest(new { message = "Invalid date range: 'from' must be on or before 'to'." });

        return Ok(await service.GetSalesPaymentMethodsAsync(from, to, ct));
    }

    private static bool ValidateMonthRange(string? fromMonth, string? toMonth, out string? error)
    {
        if (!AnalyticsService.IsValidMonth(fromMonth) || !AnalyticsService.IsValidMonth(toMonth))
        {
            error = "Month filters must use YYYY-MM format.";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(fromMonth) && !string.IsNullOrWhiteSpace(toMonth)
            && string.CompareOrdinal(fromMonth.Trim(), toMonth.Trim()) > 0)
        {
            error = "Invalid month range: 'fromMonth' must be on or before 'toMonth'.";
            return false;
        }
        error = null;
        return true;
    }
}
