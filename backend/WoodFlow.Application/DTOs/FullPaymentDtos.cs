namespace WoodFlow.Application.DTOs;

public sealed record UniversalFullPaymentsSummaryDto(
    int TotalOrders,
    int OutstandingCustomOrders,
    int OutstandingRetailOrders,
    int PartiallyPaidOrders,
    int CompletedOrders,
    decimal TotalOutstandingBalance,
    decimal TotalPaymentsReceived,
    int CompletedCustomOrders = 0,
    int CompletedRetailOrders = 0,
    int CancelledCustomOrders = 0,
    int VoidedOrRefundedRetailOrders = 0);

public sealed record UniversalFullPaymentOrderCardDto(
    string SourceType,
    int SourceId,
    string OrderNumber,
    string? SecondaryReference,
    int? CustomerId,
    string CustomerName,
    string? CustomerPhone,
    DateTimeOffset OrderDate,
    decimal OriginalOrderTotal,
    decimal TotalPaid,
    decimal RemainingBalance,
    string PaymentStatus,
    string OrderStatus,
    string? ProductionStage,
    string? LinkedJobTicketNo,
    DateTimeOffset? LatestPaymentDate,
    string? LatestPaymentMethod,
    int PaymentCount,
    string ItemSummary,
    int ProgressPercent = 0,
    bool DeliveryEligible = false,
    bool DeliveryConfirmed = false,
    DateTimeOffset? DeliveryConfirmedAt = null);

public sealed record UniversalFullPaymentsWorkspaceDto(
    UniversalFullPaymentsSummaryDto Summary,
    IReadOnlyList<UniversalFullPaymentOrderCardDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    int TotalPages);

public sealed record FullPaymentLineItemDto(
    string ItemName,
    string? SkuOrSpec,
    int Quantity,
    decimal UnitPrice,
    decimal Subtotal);

public sealed record FullPaymentHistoryItemDto(
    int DepositId,
    string ReceiptNumber,
    DateTimeOffset PaymentDate,
    decimal AmountPaid,
    string PaymentMethod,
    string PaymentMethodLabel,
    string PaymentType,
    string PaymentStatus,
    string? ReferenceNumber,
    string RecordedByName,
    bool HasProofImage,
    string? ProofFileName,
    string? ProofUrl,
    string WhatsappStatus,
    string? WhatsappShareUrl);

public sealed record UniversalFullPaymentOrderDetailDto(
    string SourceType,
    int SourceId,
    string OrderNumber,
    string? SecondaryReference,
    int? CustomerId,
    string CustomerName,
    string? CustomerPhone,
    string? CustomerWhatsapp,
    string? CustomerAddress,
    DateTimeOffset OrderDate,
    decimal SubtotalAmount,
    decimal DiscountAmount,
    decimal OriginalOrderTotal,
    decimal InitialAdvanceAmount,
    decimal TotalPaid,
    decimal RemainingBalance,
    string PaymentStatus,
    string OrderStatus,
    string? ProductionStage,
    string? LinkedJobTicketNo,
    bool CanRecordPayment,
    string? PaymentRestrictionReason,
    string? OriginalOrderRoute,
    IReadOnlyList<FullPaymentLineItemDto> Items,
    IReadOnlyList<FullPaymentHistoryItemDto> Payments,
    int ProgressPercent = 0,
    bool DeliveryEligible = false,
    bool DeliveryConfirmed = false,
    DateTimeOffset? DeliveryConfirmedAt = null);

public sealed record RecordCustomOrderRemainingPaymentCommand(
    int OrderId,
    decimal AmountPaid,
    string PaymentMethod,
    string? ReferenceNumber,
    decimal CashReceived,
    bool PaymentReceivedConfirmed,
    string? IdempotencyKey,
    string? ProofFileName,
    string? ProofContentType,
    string? ProofStorageKey);

public sealed record RecordRetailOrderRemainingPaymentCommand(
    int InvoiceId,
    decimal AmountPaid,
    string PaymentMethod,
    string? ReferenceNumber,
    decimal CashReceived,
    bool PaymentReceivedConfirmed,
    string? IdempotencyKey,
    string? ProofFileName,
    string? ProofContentType,
    string? ProofStorageKey);

public sealed record FullPaymentConfirmationDto(
    CustomOrderPaymentReceiptDto Receipt,
    UniversalFullPaymentOrderDetailDto OrderDetail,
    decimal CashReceived,
    decimal ChangeDue,
    bool WasDuplicate);

public sealed record FullPaymentFilterQuery(
    string? SourceType = null,
    string? PaymentStatus = null,
    string? PaymentMethod = null,
    string? Search = null,
    DateOnly? DateFrom = null,
    DateOnly? DateTo = null,
    int Page = 1,
    int PageSize = 15);
