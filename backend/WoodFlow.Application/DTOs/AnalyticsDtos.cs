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
