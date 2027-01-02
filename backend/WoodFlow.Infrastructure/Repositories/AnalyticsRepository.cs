using Npgsql;
using NpgsqlTypes;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class AnalyticsRepository(Database database) : IAnalyticsRepository
{
    public async Task<IReadOnlyList<DailyCashSummaryDto>> GetDailyCashAsync(
        DateOnly? from, DateOnly? to, int limit, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT summary_date, till_opening_float, till_expected_cash, till_counted_cash, till_variance, till_status,
                   pos_cash_sales, custom_cash_collections, petty_cash_in, total_cash_inflows,
                   pos_cash_refunds, petty_cash_out, pos_safe_deposits, total_cash_outflows,
                   net_cash_movement, non_cash_collections
            FROM public.vw_daily_cash_summary
            WHERE (@from IS NULL OR summary_date >= @from)
              AND (@to IS NULL OR summary_date <= @to)
            ORDER BY summary_date DESC
            LIMIT @limit
            """, conn);
        cmd.Parameters.AddWithValue("from", NpgsqlDbType.Date, (object?)from ?? DBNull.Value);
        cmd.Parameters.AddWithValue("to", NpgsqlDbType.Date, (object?)to ?? DBNull.Value);
        cmd.Parameters.AddWithValue("limit", limit);

        List<DailyCashSummaryDto> rows = [];
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            rows.Add(ReadDailyCash(r));
        return rows;
    }

    public async Task<DailyCashSummaryDto> GetTodayCashAsync(DateOnly today, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT summary_date, till_opening_float, till_expected_cash, till_counted_cash, till_variance, till_status,
                   pos_cash_sales, custom_cash_collections, petty_cash_in, total_cash_inflows,
                   pos_cash_refunds, petty_cash_out, pos_safe_deposits, total_cash_outflows,
                   net_cash_movement, non_cash_collections
            FROM public.vw_daily_cash_summary
            WHERE summary_date = @today
            LIMIT 1
            """, conn);
        cmd.Parameters.AddWithValue("today", NpgsqlDbType.Date, today);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
            return ReadDailyCash(r);

        return new DailyCashSummaryDto(
            today, 0m, 0m, 0m, 0m, "NOT_OPENED",
            0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
    }

    public async Task<CustomerOutstandingResponseDto> GetCustomerOutstandingAsync(
        string? search, int limit, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        var pattern = string.IsNullOrWhiteSpace(search) ? "" : search.Trim();

        await using var sumCmd = new NpgsqlCommand("""
            SELECT COALESCE(SUM(total_balance_due), 0.00), COUNT(*)::int
            FROM public.vw_customer_outstanding_balances
            WHERE (@search = '' OR full_name ILIKE ('%' || @search || '%') OR phone_number ILIKE ('%' || @search || '%'))
            """, conn);
        sumCmd.Parameters.AddWithValue("search", pattern);

        decimal totalBalance = 0m;
        int totalCount = 0;
        await using (var sr = await sumCmd.ExecuteReaderAsync(ct))
        {
            if (await sr.ReadAsync(ct))
            {
                totalBalance = sr.GetDecimal(0);
                totalCount = sr.GetInt32(1);
            }
        }

        await using var listCmd = new NpgsqlCommand("""
            SELECT customer_id, full_name, phone_number, whatsapp_number,
                   total_custom_orders, total_quotation_value, total_deposits_received, total_balance_due
            FROM public.vw_customer_outstanding_balances
            WHERE (@search = '' OR full_name ILIKE ('%' || @search || '%') OR phone_number ILIKE ('%' || @search || '%'))
            ORDER BY total_balance_due DESC, customer_id ASC
            LIMIT @limit
            """, conn);
        listCmd.Parameters.AddWithValue("search", pattern);
        listCmd.Parameters.AddWithValue("limit", limit);

        List<CustomerOutstandingBalanceDto> customers = [];
        await using var r = await listCmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            customers.Add(new CustomerOutstandingBalanceDto(
                r.GetInt32(0),
                r.GetString(1),
                r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.GetInt64(4),
                r.GetDecimal(5),
                r.GetDecimal(6),
                r.GetDecimal(7)
            ));
        }

        return new CustomerOutstandingResponseDto(totalBalance, totalCount, customers);
    }

    public async Task<IReadOnlyList<MonthlyRevenueSummaryDto>> GetMonthlyRevenueAsync(
        string? fromMonth, string? toMonth, int limit, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT report_month, pos_invoice_count, voided_or_refunded_count,
                   pos_gross_revenue, pos_refunds_amount, pos_net_revenue, pos_discounts_granted,
                   custom_payment_count, custom_order_revenue, total_net_revenue
            FROM public.vw_monthly_revenue_summary
            WHERE (@fromMonth = '' OR report_month >= @fromMonth)
              AND (@toMonth = '' OR report_month <= @toMonth)
            ORDER BY report_month DESC
            LIMIT @limit
            """, conn);
        cmd.Parameters.AddWithValue("fromMonth", fromMonth?.Trim() ?? "");
        cmd.Parameters.AddWithValue("toMonth", toMonth?.Trim() ?? "");
        cmd.Parameters.AddWithValue("limit", limit);

        List<MonthlyRevenueSummaryDto> rows = [];
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new MonthlyRevenueSummaryDto(
                r.GetString(0),
                r.GetInt64(1),
                r.GetInt64(2),
                r.GetDecimal(3),
                r.GetDecimal(4),
                r.GetDecimal(5),
                r.GetDecimal(6),
                r.GetInt64(7),
                r.GetDecimal(8),
                r.GetDecimal(9)
            ));
        }
        return rows;
    }

    public async Task<IReadOnlyList<MonthlyExpenseSummaryDto>> GetMonthlyExpensesAsync(
        string? fromMonth, string? toMonth, int limit, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT report_month, material_consumption_cogs, retail_cogs, material_purchases_total,
                   labor_payroll_expense, petty_cash_operating_expense, total_operating_expenses
            FROM public.vw_monthly_expense_summary
            WHERE (@fromMonth = '' OR report_month >= @fromMonth)
              AND (@toMonth = '' OR report_month <= @toMonth)
            ORDER BY report_month DESC
            LIMIT @limit
            """, conn);
        cmd.Parameters.AddWithValue("fromMonth", fromMonth?.Trim() ?? "");
        cmd.Parameters.AddWithValue("toMonth", toMonth?.Trim() ?? "");
        cmd.Parameters.AddWithValue("limit", limit);

        List<MonthlyExpenseSummaryDto> rows = [];
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new MonthlyExpenseSummaryDto(
                r.GetString(0),
                r.GetDecimal(1),
                r.GetDecimal(2),
                r.GetDecimal(3),
                r.GetDecimal(4),
                r.GetDecimal(5),
                r.GetDecimal(6)
            ));
        }
        return rows;
    }

    public async Task<IReadOnlyList<MonthlyProfitSummaryDto>> GetMonthlyProfitAsync(
        string? fromMonth, string? toMonth, int limit, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT report_month, pos_invoice_count, custom_payment_count,
                   pos_net_revenue, custom_order_revenue, total_net_revenue,
                   material_consumption_cogs, retail_cogs, labor_payroll_expense, petty_cash_operating_expense,
                   total_operating_expenses, gross_profit, net_profit
            FROM public.mat_vw_monthly_profit_summary
            WHERE (@fromMonth = '' OR report_month >= @fromMonth)
              AND (@toMonth = '' OR report_month <= @toMonth)
            ORDER BY report_month DESC
            LIMIT @limit
            """, conn);
        cmd.Parameters.AddWithValue("fromMonth", fromMonth?.Trim() ?? "");
        cmd.Parameters.AddWithValue("toMonth", toMonth?.Trim() ?? "");
        cmd.Parameters.AddWithValue("limit", limit);

        List<MonthlyProfitSummaryDto> rows = [];
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new MonthlyProfitSummaryDto(
                r.GetString(0),
                r.GetInt64(1),
                r.GetInt64(2),
                r.GetDecimal(3),
                r.GetDecimal(4),
                r.GetDecimal(5),
                r.GetDecimal(6),
                r.GetDecimal(7),
                r.GetDecimal(8),
                r.GetDecimal(9),
                r.GetDecimal(10),
                r.GetDecimal(11),
                r.GetDecimal(12)
            ));
        }
        return rows;
    }

    public async Task<WorkshopProgressSummaryDto> GetWorkshopProgressAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT total_jobs, completed_jobs, pending_jobs, delayed_jobs,
                   stage_design_approval, stage_timber_cutting, stage_cushioning_upholstery,
                   stage_sanding_polishing, stage_quality_inspection, stage_delivery,
                   urgent_jobs, high_priority_jobs
            FROM public.vw_workshop_progress_summary
            """, conn);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
        {
            return new WorkshopProgressSummaryDto(
                r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3),
                r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7),
                r.GetInt64(8), r.GetInt64(9), r.GetInt64(10), r.GetInt64(11)
            );
        }

        return new WorkshopProgressSummaryDto(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    }

    public async Task RefreshMaterializedViewsAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("CALL public.sp_refresh_analytics_matviews()", conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<SalesPeriodTotals> GetSalesPeriodTotalsAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT COALESCE(SUM(net_retail_sales), 0.00),
                   COALESCE(SUM(cash_collected_total), 0.00),
                   COALESCE(SUM(valid_invoice_count), 0)::bigint,
                   COALESCE(SUM(units_sold), 0)::bigint
            FROM public.vw_sales_daily_trends
            WHERE sale_date >= @from AND sale_date <= @to
            """, conn);
        cmd.Parameters.AddWithValue("from", NpgsqlDbType.Date, from);
        cmd.Parameters.AddWithValue("to", NpgsqlDbType.Date, to);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
            return new SalesPeriodTotals(r.GetDecimal(0), r.GetDecimal(1), r.GetInt64(2), r.GetInt64(3));

        return new SalesPeriodTotals(0m, 0m, 0, 0);
    }

    public async Task<IReadOnlyList<SalesProductPerformanceDto>> GetSalesProductsAsync(
        DateOnly from, DateOnly to, string sortBy, int limit, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        var orderClause = sortBy == "quantity"
            ? "SUM(units_sold) DESC, SUM(net_revenue) DESC, product_id ASC"
            : "SUM(net_revenue) DESC, SUM(units_sold) DESC, product_id ASC";

        await using var cmd = new NpgsqlCommand($"""
            SELECT product_id, sku_code, item_name, category,
                   SUM(units_sold)::bigint,
                   COALESCE(SUM(gross_revenue), 0.00),
                   COALESCE(SUM(discount_allocated), 0.00),
                   COALESCE(SUM(net_revenue), 0.00),
                   SUM(invoice_count)::bigint
            FROM public.vw_sales_product_performance
            WHERE sale_date >= @from AND sale_date <= @to
            GROUP BY product_id, sku_code, item_name, category
            ORDER BY {orderClause}
            LIMIT @limit
            """, conn);
        cmd.Parameters.AddWithValue("from", NpgsqlDbType.Date, from);
        cmd.Parameters.AddWithValue("to", NpgsqlDbType.Date, to);
        cmd.Parameters.AddWithValue("limit", limit);

        List<SalesProductPerformanceDto> rows = [];
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new SalesProductPerformanceDto(
                r.GetInt32(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetInt64(4),
                r.GetDecimal(5),
                r.GetDecimal(6),
                r.GetDecimal(7),
                r.GetInt64(8)
            ));
        }
        return rows;
    }

    public async Task<IReadOnlyList<SalesCategoryPerformanceDto>> GetSalesCategoriesAsync(
        DateOnly from, DateOnly to, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT category,
                   SUM(units_sold)::bigint,
                   COALESCE(SUM(gross_revenue), 0.00),
                   COALESCE(SUM(discount_allocated), 0.00),
                   COALESCE(SUM(net_revenue), 0.00),
                   SUM(invoice_count)::bigint
            FROM public.vw_sales_category_performance
            WHERE sale_date >= @from AND sale_date <= @to
            GROUP BY category
            ORDER BY SUM(net_revenue) DESC, SUM(units_sold) DESC, category ASC
            """, conn);
        cmd.Parameters.AddWithValue("from", NpgsqlDbType.Date, from);
        cmd.Parameters.AddWithValue("to", NpgsqlDbType.Date, to);

        List<SalesCategoryPerformanceDto> rows = [];
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new SalesCategoryPerformanceDto(
                r.GetString(0),
                r.GetInt64(1),
                r.GetDecimal(2),
                r.GetDecimal(3),
                r.GetDecimal(4),
                0m,
                r.GetInt64(5)
            ));
        }
        return rows;
    }

    public async Task<IReadOnlyList<SalesTrendPointDto>> GetSalesTrendsAsync(
        DateOnly from, DateOnly to, string granularity, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        var sql = granularity == "monthly"
            ? """
              SELECT TO_CHAR(sale_date, 'YYYY-MM') AS period_label,
                     SUM(valid_invoice_count)::bigint,
                     SUM(refunded_invoice_count)::bigint,
                     SUM(voided_invoice_count)::bigint,
                     SUM(units_sold)::bigint,
                     COALESCE(SUM(gross_sales), 0.00),
                     COALESCE(SUM(discounts_granted), 0.00),
                     COALESCE(SUM(net_retail_sales), 0.00),
                     COALESCE(SUM(cash_collected_total), 0.00)
              FROM public.vw_sales_daily_trends
              WHERE sale_date >= @from AND sale_date <= @to
              GROUP BY TO_CHAR(sale_date, 'YYYY-MM')
              ORDER BY period_label ASC
              """
            : """
              SELECT TO_CHAR(sale_date, 'YYYY-MM-DD') AS period_label,
                     valid_invoice_count,
                     refunded_invoice_count,
                     voided_invoice_count,
                     units_sold,
                     gross_sales,
                     discounts_granted,
                     net_retail_sales,
                     cash_collected_total
              FROM public.vw_sales_daily_trends
              WHERE sale_date >= @from AND sale_date <= @to
              ORDER BY sale_date ASC
              """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("from", NpgsqlDbType.Date, from);
        cmd.Parameters.AddWithValue("to", NpgsqlDbType.Date, to);

        List<SalesTrendPointDto> rows = [];
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new SalesTrendPointDto(
                r.GetString(0),
                r.GetInt64(1),
                r.GetInt64(2),
                r.GetInt64(3),
                r.GetInt64(4),
                r.GetDecimal(5),
                r.GetDecimal(6),
                r.GetDecimal(7),
                r.GetDecimal(8)
            ));
        }
        return rows;
    }

    public async Task<IReadOnlyList<SalesPaymentMethodDto>> GetSalesPaymentMethodsAsync(
        DateOnly from, DateOnly to, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT payment_method,
                   COALESCE(SUM(gross_collected), 0.00),
                   COALESCE(SUM(refunds_amount), 0.00),
                   COALESCE(SUM(net_collected), 0.00),
                   SUM(transaction_count)::bigint
            FROM public.vw_sales_payment_method_summary
            WHERE payment_date >= @from AND payment_date <= @to
            GROUP BY payment_method
            ORDER BY SUM(net_collected) DESC, payment_method ASC
            """, conn);
        cmd.Parameters.AddWithValue("from", NpgsqlDbType.Date, from);
        cmd.Parameters.AddWithValue("to", NpgsqlDbType.Date, to);

        List<SalesPaymentMethodDto> rows = [];
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new SalesPaymentMethodDto(
                r.GetString(0),
                r.GetDecimal(1),
                r.GetDecimal(2),
                r.GetDecimal(3),
                0m,
                r.GetInt64(4)
            ));
        }
        return rows;
    }

    private static DailyCashSummaryDto ReadDailyCash(NpgsqlDataReader r) => new(
        DateOnly.FromDateTime(r.GetDateTime(0)),
        r.GetDecimal(1),
        r.GetDecimal(2),
        r.GetDecimal(3),
        r.GetDecimal(4),
        r.GetString(5),
        r.GetDecimal(6),
        r.GetDecimal(7),
        r.GetDecimal(8),
        r.GetDecimal(9),
        r.GetDecimal(10),
        r.GetDecimal(11),
        r.GetDecimal(12),
        r.GetDecimal(13),
        r.GetDecimal(14),
        r.GetDecimal(15)
    );
}
