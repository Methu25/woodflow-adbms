namespace WoodFlow.Application.DTOs;

public sealed record DailyCashSummaryDto(
    DateOnly SummaryDate,
    decimal TillOpeningFloat,
    decimal TillExpectedCash,
    decimal TillCountedCash,
    decimal TillVariance,
    string TillStatus,
    decimal PosCashSales,
    decimal CustomCashCollections,
    decimal PettyCashIn,
    decimal TotalCashInflows,
    decimal PosCashRefunds,
    decimal PettyCashOut,
    decimal PosSafeDeposits,
    decimal TotalCashOutflows,
    decimal NetCashMovement,
    decimal NonCashCollections
);

public sealed record CustomerOutstandingBalanceDto(
    int CustomerId,
    string FullName,
    string PhoneNumber,
    string? WhatsappNumber,
    long TotalCustomOrders,
    decimal TotalQuotationValue,
    decimal TotalDepositsReceived,
    decimal TotalBalanceDue
);

public sealed record CustomerOutstandingResponseDto(
    decimal TotalOutstandingBalance,
    int CustomerCount,
    IReadOnlyList<CustomerOutstandingBalanceDto> Customers
);

public sealed record MonthlyRevenueSummaryDto(
    string ReportMonth,
    long PosInvoiceCount,
    long VoidedOrRefundedCount,
    decimal PosGrossRevenue,
    decimal PosRefundsAmount,
    decimal PosNetRevenue,
    decimal PosDiscountsGranted,
    long CustomPaymentCount,
    decimal CustomOrderRevenue,
    decimal TotalNetRevenue
);

public sealed record MonthlyExpenseSummaryDto(
    string ReportMonth,
    decimal MaterialConsumptionCogs,
    decimal RetailCogs,
    decimal MaterialPurchasesTotal,
    decimal LaborPayrollExpense,
    decimal PettyCashOperatingExpense,
    decimal TotalOperatingExpenses
);

public sealed record MonthlyProfitSummaryDto(
    string ReportMonth,
    long PosInvoiceCount,
    long CustomPaymentCount,
    decimal PosNetRevenue,
    decimal CustomOrderRevenue,
    decimal TotalNetRevenue,
    decimal MaterialConsumptionCogs,
    decimal RetailCogs,
    decimal LaborPayrollExpense,
    decimal PettyCashOperatingExpense,
    decimal TotalOperatingExpenses,
    decimal GrossProfit,
    decimal NetProfit
);

public sealed record AnalyticsRefreshResponseDto(
    DateTimeOffset RefreshedAtUtc
);

public sealed record SalesPeriodTotals(
    decimal NetRetailSales,
    decimal CashCollected,
    long ValidInvoiceCount,
    long TotalUnitsSold
);

public sealed record SalesOverviewDto(
    DateOnly FromDate,
    DateOnly ToDate,
    DateOnly PreviousFromDate,
    DateOnly PreviousToDate,
    decimal TotalNetRetailSales,
    decimal PreviousNetRetailSales,
    decimal NetRetailSalesChangePct,
    decimal TotalCashCollected,
    decimal PreviousCashCollected,
    decimal CashCollectedChangePct,
    long ValidInvoiceCount,
    long PreviousValidInvoiceCount,
    long TotalUnitsSold,
    long PreviousUnitsSold,
    decimal AverageTransactionValue,
    decimal PreviousAverageTransactionValue
);

public sealed record SalesProductPerformanceDto(
    int ProductId,
    string SkuCode,
    string ItemName,
    string Category,
    long UnitsSold,
    decimal GrossRevenue,
    decimal DiscountAllocated,
    decimal NetRevenue,
    long InvoiceCount
);

public sealed record SalesCategoryPerformanceDto(
    string Category,
    long UnitsSold,
    decimal GrossRevenue,
    decimal DiscountAllocated,
    decimal NetRevenue,
    decimal RevenueSharePct,
    long InvoiceCount
);

public sealed record SalesTrendPointDto(
    string PeriodLabel,
    long ValidInvoiceCount,
    long RefundedInvoiceCount,
    long VoidedInvoiceCount,
    long UnitsSold,
    decimal GrossSales,
    decimal DiscountsGranted,
    decimal NetRetailSales,
    decimal CashCollectedTotal
);

public sealed record SalesPaymentMethodDto(
    string PaymentMethod,
    decimal GrossCollected,
    decimal RefundsAmount,
    decimal NetCollected,
    decimal SharePct,
    long TransactionCount
);

public sealed record WorkshopProgressSummaryDto(
    long TotalJobs,
    long CompletedJobs,
    long PendingJobs,
    long DelayedJobs,
    long StageDesignApproval,
    long StageTimberCutting,
    long StageCushioningUpholstery,
    long StageSandingPolishing,
    long StageQualityInspection,
    long StageDelivery,
    long UrgentJobs,
    long HighPriorityJobs
);

public sealed record ExecutiveDashboardDto(
    DateOnly TodayDate,
    string CurrentMonth,
    DailyCashSummaryDto TodayCashSummary,
    decimal TotalOutstandingBalance,
    int OutstandingCustomerCount,
    MonthlyProfitSummaryDto CurrentMonthProfit,
    WorkshopProgressSummaryDto WorkshopProgress,
    IReadOnlyList<MonthlyProfitSummaryDto> MonthlyTrends,
    IReadOnlyList<CustomerOutstandingBalanceDto> TopOutstandingCustomers
);
