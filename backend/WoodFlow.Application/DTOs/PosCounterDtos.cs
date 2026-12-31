namespace WoodFlow.Application.DTOs;

public sealed record PosProductDto(
    int ProductId,
    string SkuCode,
    string Barcode,
    string ItemName,
    string Category,
    decimal RetailPrice,
    int CurrentStock,
    int MinReorderLevel,
    string StockStatus,
    string StockBadgeLabel,
    string ImageKey,
    string ImageUrl,
    decimal? CostPrice = null
);

public sealed record PosDiscountPolicyDto(
    decimal SafeAssistantMaxDiscountPercent,
    decimal DefaultDiscountPercent,
    decimal AssistantMaxDeltaPercent,
    bool CanViewCost,
    bool CanApproveDiscounts,
    bool CanApproveInstallments
);

public sealed record PosCustomerDto(
    int CustomerId,
    string FullName,
    string PhoneNumber,
    string? WhatsappNumber,
    string? DeliveryAddress,
    string Initial,
    string Subtitle
);

public sealed record PosActiveOrderDto(
    string OrderNumber,
    string CustomerName,
    string ItemSummary,
    decimal AgreedPrice,
    decimal DepositPaid,
    string Status
);

public sealed record PosCounterContextResponseDto(
    IReadOnlyList<PosProductDto> Products,
    IReadOnlyList<PosCustomerDto> Customers,
    IReadOnlyList<PosActiveOrderDto> ActiveOrders,
    string TillNumber,
    string TillStatus,
    decimal OpeningFloat,
    int LowStockCount,
    PosDiscountPolicyDto? DiscountPolicy = null,
    int PendingDraftsCount = 0
);

public sealed record CreatePosCustomerRequest(
    string FullName,
    string PhoneNumber,
    string? WhatsappNumber,
    string? DeliveryAddress
);

public sealed record CreatePosInvoiceItemRequest(
    int ProductId,
    int Quantity
);

public sealed record CreatePosInvoiceRequest(
    int? CustomerId,
    IReadOnlyList<CreatePosInvoiceItemRequest> Items,
    string PaymentMode,
    string? PaymentReference,
    decimal CashReceived,
    string? DiscountCode,
    decimal DiscountPercent,
    decimal DiscountAmount,
    bool IsCustomOrderDeposit = false,
    string? IdempotencyKey = null,
    decimal? AdvanceAmount = null,
    string? ProofFileName = null,
    string? ProofContentType = null,
    string? ProofStorageKey = null,
    int? DraftId = null
);

public sealed record CreatePosInstallmentCheckoutRequest(
    int CustomerId,
    IReadOnlyList<CreatePosInvoiceItemRequest> Items,
    string? DiscountCode,
    decimal DiscountPercent,
    decimal DiscountAmount,
    bool IsTrustedCustomer,
    string GuarantorName,
    string GuarantorPhone,
    string GuarantorNic,
    string GuarantorAddress,
    string? GuaranteeNotes,
    string CollectionOption,
    int InstallmentCount,
    string ChargeType,
    decimal ChargeValue,
    decimal? CompletionDiscountPercent,
    IReadOnlyList<DateOnly> DueDates,
    decimal InitialPaymentAmount,
    string InitialPaymentMethod,
    string? PaymentReference,
    decimal CashReceived,
    string? IdempotencyKey = null,
    string? ProofFileName = null,
    string? ProofContentType = null,
    string? ProofStorageKey = null,
    string? GuaranteeFileName = null,
    string? GuaranteeContentType = null,
    string? GuaranteeStorageKey = null,
    int? DraftId = null
);

public sealed record PosInstallmentCheckoutResponseDto(
    PosInvoiceDto Invoice,
    InstallmentAgreementDetailsDto Agreement,
    CustomOrderPaymentReceiptDto InitialReceipt,
    decimal ChangeDue,
    bool WasDuplicate
);

public sealed record PosInvoiceItemDto(
    int ItemId,
    int ProductId,
    string SkuCode,
    string ItemName,
    int Quantity,
    decimal UnitPrice,
    decimal Subtotal,
    bool IsRefunded
);

public sealed record PosInvoiceDto(
    int InvoiceId,
    string InvoiceNumber,
    int? CustomerId,
    string CustomerName,
    string CustomerPhone,
    string? CustomerAddress,
    string CustomerInitial,
    decimal SubtotalAmount,
    string? DiscountCode,
    decimal DiscountPercent,
    decimal DiscountAmount,
    decimal TotalAmount,
    string PaymentMode,
    string PaymentModeLabel,
    string? PaymentReference,
    decimal CashReceived,
    decimal ChangeDue,
    string InvoiceStatus,
    bool IsCustomOrderDeposit,
    string TillNumber,
    int? BilledBy,
    string BilledByName,
    DateTimeOffset InvoiceDate,
    string? VoidReason,
    DateTimeOffset? VoidedAt,
    IReadOnlyList<PosInvoiceItemDto> Items,
    string WhatsappShareUrl,
    decimal NetBillAmount = 0m,
    decimal RemainingBalance = 0m,
    bool DeliveryConfirmed = true,
    bool HasProofImage = false,
    string? ProofFileName = null,
    string? ProofUrl = null,
    string PaymentPlan = "FULL",
    int ExtraDepositCount = 0,
    decimal ExtraDepositsPaid = 0m,
    string? LinkedInstallmentAgreementNumber = null
);

public sealed record PosProofUploadResponseDto(
    string FileName,
    string ContentType,
    string StorageKey
);

public sealed record PosDraftItemDto(
    int ProductId,
    string SkuCode,
    string ItemName,
    int Quantity,
    decimal UnitPrice,
    decimal? CostPrice = null
);

public sealed record PosDraftInstallmentPayloadDto(
    bool IsTrustedCustomer,
    string GuarantorName,
    string GuarantorPhone,
    string GuarantorNic,
    string GuarantorAddress,
    string? GuaranteeNotes,
    string CollectionOption,
    int InstallmentCount,
    string ChargeType,
    decimal ChargeValue,
    decimal? CompletionDiscountPercent,
    IReadOnlyList<DateOnly> DueDates,
    decimal InitialPaymentAmount,
    string? GuaranteeFileName = null,
    string? GuaranteeContentType = null,
    string? GuaranteeStorageKey = null
);

public sealed record SavePosDraftBillRequest(
    int? CustomerId,
    IReadOnlyList<CreatePosInvoiceItemRequest> Items,
    string PlanType = "FULL",
    string FullPaymentMode = "FULL",
    decimal? CustomAdvanceAmount = null,
    string DiscountType = "PERCENT",
    decimal DiscountValue = 0m,
    string PaymentMode = "CASH",
    string? Notes = null,
    bool SubmitForApproval = false,
    string ApprovalType = "NONE",
    PosDraftInstallmentPayloadDto? InstallmentPayload = null
);

public sealed record ApprovePosDraftDiscountRequest(
    string DiscountType,
    decimal DiscountValue,
    string? ApprovalNotes = null
);

public sealed record ReturnPosDraftRequest(string? Notes = null);

public sealed record PosDraftBillDto(
    int DraftId,
    string DraftNumber,
    string DraftStatus,
    string ApprovalType,
    int? CustomerId,
    string CustomerName,
    string? CustomerPhone,
    string PlanType,
    string FullPaymentMode,
    decimal? CustomAdvanceAmount,
    string DiscountType,
    decimal DiscountValue,
    string PaymentMode,
    IReadOnlyList<PosDraftItemDto> Items,
    PosDraftInstallmentPayloadDto? InstallmentPayload,
    decimal SubtotalAmount,
    decimal DiscountAmount,
    decimal NetAmount,
    decimal? TotalCostAmount,
    decimal? EstimatedProfitAmount,
    decimal? ProfitMarginPercent,
    string? Notes,
    int? CreatedBy,
    string CreatedByName,
    int? ApprovedBy,
    string? ApprovedByName,
    DateTimeOffset? ApprovedAt,
    string? ApprovalNotes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt
);

public sealed record PosInvoiceHistoryResponseDto(
    IReadOnlyList<PosInvoiceDto> Invoices,
    int TotalCount,
    int PaidCount,
    int PendingCount,
    int VoidedOrRefundedCount
);

public sealed record VoidRefundInvoiceRequest(
    string Reason,
    string OwnerPin,
    IReadOnlyList<int>? ItemIds = null
);

public sealed record TillDenominationRequest(
    int Notes5000Count,
    int Notes1000Count,
    int Notes500Count,
    int Notes100Count,
    int Coins50Count,
    decimal CoinsAmount = 0m
);

public sealed record CloseTillDayRequest(
    int Notes5000Count,
    int Notes1000Count,
    int Notes500Count,
    int Notes100Count,
    int Coins50Count,
    string? VerifiedByName = null,
    decimal CoinsAmount = 0m
);

public sealed record PosTillSummaryDto(
    int SessionId,
    string SessionDate,
    string DisplayDate,
    string TillNumber,
    decimal OpeningFloat,
    string OpenedAt,
    int CashInvoiceCount,
    decimal CashSalesAmount,
    int CardSlipCount,
    decimal CardSalesAmount,
    int BankSlipCount,
    decimal BankSlipAmount,
    int Notes5000Count,
    int Notes1000Count,
    int Notes500Count,
    int Notes100Count,
    int Coins50Count,
    decimal CountedCashAmount,
    decimal ExpectedCashAmount,
    decimal VarianceAmount,
    string VarianceStatus,
    decimal GrossDayRevenue,
    decimal SafeDepositCash,
    string SessionStatus,
    string ZReportNumber,
    string ClosedByName,
    string VerifiedByName,
    DateTimeOffset? ClosedAt,
    decimal CoinsAmount = 0m
);

public enum PosWriteError
{
    None,
    Validation,
    NotFound,
    InsufficientStock,
    DuplicatePhone,
    TillClosed,
    OwnerAuthorizationRequired,
    InvalidOwnerPin,
    AlreadyVoided
}

public sealed record PosWriteResult<T>(
    T? Data = default,
    PosWriteError Error = PosWriteError.None,
    string? Message = null
);
