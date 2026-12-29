namespace WoodFlow.Application.DTOs;

public sealed record InstallmentPolicyDto(
    string DefaultChargeType,
    decimal DefaultChargeValue,
    decimal DefaultCompletionDiscountPercent,
    decimal MinInitialPaymentPercent,
    DateTimeOffset UpdatedAt);

public sealed record UpdateInstallmentPolicyCommand(
    string DefaultChargeType,
    decimal DefaultChargeValue,
    decimal DefaultCompletionDiscountPercent,
    decimal MinInitialPaymentPercent);

public sealed record InstallmentPlanBreakdown(
    decimal OriginalAgreedPrice,
    string ChargeType,
    decimal ChargeValue,
    decimal AdditionalChargeAmount,
    decimal FinalInstallmentTotal,
    decimal MinInitialPaymentPercent,
    decimal MinInitialPaymentAmount,
    decimal InitialPaymentAmount,
    decimal RemainingAfterInitial,
    int InstallmentCount,
    string CollectionOption,
    decimal CompletionDiscountPercent,
    decimal EligibleCompletionDiscountAmount,
    IReadOnlyList<decimal> ScheduledInstallmentAmounts);

public sealed record InstallmentScheduleItemDto(
    int ScheduleItemId,
    int InstallmentNumber,
    DateOnly DueDate,
    decimal ScheduledAmount,
    decimal PaidAmount,
    decimal DiscountAppliedAmount,
    decimal RemainingAmount,
    string ItemStatus,
    DateTimeOffset? PaidAt,
    int? LastDepositId);

public sealed record InstallmentAgreementDetailsDto(
    int AgreementId,
    string AgreementNumber,
    string SourceType,
    int OrderId,
    string OrderNumber,
    int QuotationId,
    string QuotationNumber,
    int CustomerId,
    string CustomerName,
    string? CustomerPhone,
    string? CustomerWhatsapp,
    bool IsTrustedCustomer,
    string GuarantorName,
    string GuarantorPhone,
    string GuarantorNic,
    string GuarantorAddress,
    string? GuaranteeNotes,
    bool HasGuaranteeDocument,
    string? GuaranteeFileName,
    string? GuaranteeDocumentUrl,
    int ApprovedByUserId,
    string ApprovedByName,
    DateTimeOffset ApprovedAt,
    string CollectionOption,
    int InstallmentCount,
    bool DeliveryEligible,
    decimal OriginalAgreedPrice,
    string ChargeType,
    decimal ChargeValue,
    decimal AdditionalChargeAmount,
    decimal FinalInstallmentTotal,
    decimal MinInitialPaymentAmount,
    decimal InitialPaymentAmount,
    decimal CompletionDiscountPercent,
    decimal CompletionDiscountAmount,
    bool CompletionDiscountApplied,
    decimal NextCompletionDiscountAvailable,
    decimal FinalAmountDueAfterDiscount,
    string AgreementStatus,
    decimal TotalPaid,
    decimal RemainingBalance,
    string OrderStatus,
    string PaymentStatus,
    int? LinkedJobId,
    string? LinkedJobTicketNo,
    string? LinkedJobStage,
    DateTimeOffset CreatedAt,
    IReadOnlyList<InstallmentScheduleItemDto> Schedule,
    IReadOnlyList<CustomOrderPaymentReceiptDto> Payments,
    int? RetailInvoiceId = null,
    string? OrderReference = null,
    string DisplayStatus = "ONGOING",
    decimal OverdueAmount = 0m,
    bool DeliveryConfirmed = false,
    DateTimeOffset? DeliveryConfirmedAt = null,
    string? CancellationReason = null,
    string? CancelledByName = null,
    DateTimeOffset? CancelledAt = null,
    bool RequiresRefundReview = false,
    bool RequiresProductionReview = false,
    string? LastAdjustmentReason = null);

public sealed record CreateCustomOrderInstallmentCommand(
    int QuotationId,
    bool IsTrustedCustomer,
    string GuarantorName,
    string GuarantorPhone,
    string GuarantorNic,
    string GuarantorAddress,
    string? GuaranteeNotes,
    string? GuaranteeFileName,
    string? GuaranteeContentType,
    string? GuaranteeStorageKey,
    string CollectionOption,
    int InstallmentCount,
    string ChargeType,
    decimal ChargeValue,
    decimal? CompletionDiscountPercent,
    IReadOnlyList<DateOnly> DueDates,
    decimal InitialPaymentAmount,
    string PaymentMethod,
    string? ReferenceNumber,
    bool PaymentReceivedConfirmed,
    string? IdempotencyKey,
    string? ProofFileName,
    string? ProofContentType,
    string? ProofStorageKey);

public sealed record RecordInstallmentPaymentCommand(
    int AgreementId,
    decimal AmountPaid,
    string PaymentMethod,
    string? ReferenceNumber,
    bool PaymentReceivedConfirmed,
    string? IdempotencyKey,
    string? ProofFileName,
    string? ProofContentType,
    string? ProofStorageKey);

public sealed record InstallmentPaymentConfirmationDto(
    CustomOrderPaymentReceiptDto Receipt,
    InstallmentAgreementDetailsDto Agreement,
    decimal CompletionDiscountApplied,
    bool WasDuplicate);

public sealed record GuaranteeDocumentRecord(
    int AgreementId,
    string? FileName,
    string? ContentType,
    string? StorageKey);

public sealed record UniversalInstallmentSummaryDto(
    int TotalAgreements,
    int OngoingAgreements,
    decimal TotalOutstandingBalance,
    int DueTodayCount,
    decimal DueTodayAmount,
    int OverdueAgreements,
    decimal OverdueAmount,
    int CompletedAgreements,
    int CancelledAgreements,
    int OngoingCustomAgreements = 0,
    int OngoingRetailAgreements = 0,
    int OverdueCustomAgreements = 0,
    int OverdueRetailAgreements = 0,
    int CancelledCustomAgreements = 0,
    int CancelledRetailAgreements = 0);

public sealed record UniversalInstallmentCardDto(
    int AgreementId,
    string AgreementNumber,
    string SourceType,
    int? CustomOrderId,
    int? QuotationId,
    int? RetailInvoiceId,
    string OrderReference,
    int CustomerId,
    string CustomerName,
    string? CustomerPhone,
    string CollectionOption,
    int InstallmentCount,
    decimal FinalInstallmentTotal,
    decimal TotalPaid,
    decimal RemainingBalance,
    int? CurrentInstallmentNumber,
    DateOnly? NextDueDate,
    decimal NextDueAmount,
    decimal OverdueAmount,
    int OverdueCount,
    int DueTodayCount,
    string AgreementStatus,
    string DisplayStatus,
    bool DeliveryEligible,
    bool DeliveryConfirmed,
    decimal ProgressPercent,
    DateTimeOffset CreatedAt);

public sealed record UniversalInstallmentWorkspaceDto(
    UniversalInstallmentSummaryDto Summary,
    IReadOnlyList<UniversalInstallmentCardDto> Agreements);

public sealed record PaymentAllocationStepDto(
    int InstallmentNumber,
    DateOnly DueDate,
    decimal ScheduledAmount,
    decimal PreviouslyPaid,
    decimal AppliedAmount,
    decimal DiscountApplied,
    decimal RemainingAfter,
    string ResultingStatus);

public sealed record PaymentAllocationPreviewDto(
    decimal AmountPaid,
    decimal CompletionDiscountApplied,
    decimal CurrentRemainingBalance,
    decimal NewRemainingBalance,
    bool WillCompleteAgreement,
    IReadOnlyList<PaymentAllocationStepDto> Allocations);

public sealed record EditInstallmentAgreementCommand(
    string? GuarantorName,
    string? GuarantorPhone,
    string? GuarantorNic,
    string? GuarantorAddress,
    string? GuaranteeNotes,
    string? CollectionOption,
    string? ChargeType,
    decimal? ChargeValue,
    decimal? CompletionDiscountPercent,
    IReadOnlyList<DateOnly>? FutureDueDates,
    string? AdjustmentReason);

public sealed record CancelInstallmentAgreementCommand(
    string CancellationReason);

public sealed record RegisterRetailInstallmentCommand(
    int? RetailInvoiceId,
    string? RetailOrderNumber,
    int CustomerId,
    decimal OriginalBillTotal,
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
    string? InitialReceiptReference,
    string? IdempotencyKey);
