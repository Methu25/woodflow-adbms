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
    IReadOnlyList<CustomOrderPaymentReceiptDto> Payments);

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
