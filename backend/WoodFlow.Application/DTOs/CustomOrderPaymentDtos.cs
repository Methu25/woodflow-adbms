namespace WoodFlow.Application.DTOs;

public sealed record CustomOrderPaymentReceiptDto(
    int DepositId,
    string ReceiptNumber,
    int OrderId,
    string OrderNumber,
    int QuotationId,
    string QuotationNumber,
    string CustomerName,
    string? CustomerPhone,
    string? CustomerWhatsapp,
    decimal FinalOrderTotal,
    decimal AmountPaid,
    decimal RemainingBalance,
    string PaymentMethod,
    string PaymentType,
    string PaymentStatus,
    string OrderStatus,
    string? ReferenceNumber,
    DateTimeOffset PaymentDate,
    int? RecordedByUserId,
    string RecordedByName,
    bool HasProofImage,
    string? ProofFileName,
    string? ProofUrl,
    int? LinkedJobId,
    string? LinkedJobTicketNo,
    string? LinkedJobStage,
    string WhatsappStatus,
    string? WhatsappShareUrl,
    string? WhatsappNotice,
    bool WasDuplicate,
    string? PaymentPlan = null);

public sealed record RecordFullPaymentCommand(
    int QuotationId,
    decimal AmountPaid,
    string PaymentMethod,
    string? ReferenceNumber,
    bool PaymentReceivedConfirmed,
    string? IdempotencyKey,
    string? ProofFileName,
    string? ProofContentType,
    string? ProofStorageKey);

public sealed record ProofFileRecord(
    int DepositId,
    string? ProofFileName,
    string? ProofContentType,
    string? ProofStorageKey);
