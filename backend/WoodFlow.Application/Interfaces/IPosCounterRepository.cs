using WoodFlow.Application.DTOs;
using WoodFlow.Domain;

namespace WoodFlow.Application.Interfaces;

public sealed record PosComputedLine(
    int ProductId,
    string SkuCode,
    string ItemName,
    int Quantity,
    decimal UnitPrice,
    decimal Subtotal
);

public sealed record PosComputedCheckout(
    int? CustomerId,
    IReadOnlyList<PosComputedLine> Lines,
    decimal SubtotalAmount,
    string? DiscountCode,
    decimal DiscountPercent,
    decimal DiscountAmount,
    decimal TotalAmount,
    string PaymentMode,
    string? PaymentReference,
    decimal CashReceived,
    decimal ChangeDue,
    string InvoiceStatus,
    bool IsCustomOrderDeposit,
    string TillNumber,
    string PaymentPlan = "FULL",
    string? IdempotencyKey = null,
    bool DeliveryConfirmed = true,
    string? ProofFileName = null,
    string? ProofContentType = null,
    string? ProofStorageKey = null,
    string? GuaranteeFileName = null,
    string? GuaranteeContentType = null,
    string? GuaranteeStorageKey = null,
    int? DraftId = null
);

public sealed record PosInstallmentWriteRecord(
    ShowroomInvoiceRecord Invoice,
    InstallmentAgreementDetailsDto Agreement,
    CustomOrderPaymentReceiptDto InitialReceipt,
    bool WasDuplicate
);

public interface IPosCounterRepository
{
    Task<IReadOnlyList<ShowroomPosProduct>> ListProductsAsync(string? category, string? search, CancellationToken ct);
    Task<ShowroomPosProduct?> GetProductByIdAsync(int productId, CancellationToken ct);
    Task<IReadOnlyList<PosCustomerSummary>> ListCustomersAsync(string? search, CancellationToken ct);
    Task<PosCustomerSummary?> GetCustomerByIdAsync(int customerId, CancellationToken ct);
    Task<PosWriteResult<PosCustomerSummary>> CreateCustomerAsync(CreatePosCustomerRequest request, CancellationToken ct);
    Task<IReadOnlyList<PosActiveOrderSummary>> ListActiveOrdersAsync(CancellationToken ct);
    Task<IReadOnlyList<ShowroomInvoiceRecord>> ListInvoicesAsync(string? search, string? paymentMode, DateOnly? date, CancellationToken ct);
    Task<ShowroomInvoiceRecord?> GetInvoiceByIdAsync(int invoiceId, CancellationToken ct);
    Task<PosWriteResult<ShowroomInvoiceRecord>> CreateInvoiceAsync(int actorId, string actorName, PosComputedCheckout checkout, CancellationToken ct);
    Task<PosWriteResult<PosInstallmentWriteRecord>> CreateInstallmentInvoiceAsync(int actorId, string actorName, PosComputedCheckout checkout, RegisterRetailInstallmentCommand installmentCommand, CancellationToken ct);
    Task<PosWriteResult<ShowroomInvoiceRecord>> VoidOrRefundInvoiceAsync(int actorId, string actorName, int invoiceId, string reason, IReadOnlyCollection<int>? itemIds, CancellationToken ct);
    Task<PosTillSessionRecord> GetTillSessionAsync(DateOnly date, CancellationToken ct);
    Task<PosTillSessionRecord> SaveTillCountAsync(int actorId, DateOnly date, TillDenominationRequest request, CancellationToken ct);
    Task<PosWriteResult<PosTillSessionRecord>> CloseTillDayAsync(int actorId, string actorName, DateOnly date, CloseTillDayRequest request, CancellationToken ct);
    Task<PosWriteResult<PosTillSessionRecord>> ReopenTillDayAsync(int actorId, DateOnly date, CancellationToken ct);
    Task<(decimal DefaultDiscountPercent, decimal AssistantMaxDeltaPercent, decimal SafeMaxDiscountPercent)> GetDiscountPolicyAsync(CancellationToken ct);
    Task<ProofFileRecord?> GetInvoiceProofAsync(int invoiceId, CancellationToken ct);
    Task<IReadOnlyList<PosDraftBillRecord>> ListDraftsAsync(CancellationToken ct);
    Task<PosDraftBillRecord?> GetDraftByIdAsync(int draftId, CancellationToken ct);
    Task<PosWriteResult<PosDraftBillRecord>> SaveDraftAsync(int actorId, string actorName, PosDraftBillRecord draft, CancellationToken ct);
    Task<PosWriteResult<PosDraftBillRecord>> UpdateDraftAsync(int actorId, string actorName, PosDraftBillRecord draft, CancellationToken ct);
    Task<PosWriteResult<PosDraftBillRecord>> ApproveDraftDiscountAsync(int draftId, int actorId, string actorName, string discountType, decimal discountValue, string? approvalNotes, CancellationToken ct);
    Task<PosWriteResult<PosDraftBillRecord>> ReturnDraftAsync(int draftId, int actorId, string actorName, string? notes, CancellationToken ct);
    Task<PosWriteResult<bool>> CancelDraftAsync(int draftId, int actorId, string actorName, CancellationToken ct);
}
