using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Interfaces;

public enum CustomOrderPaymentError
{
    None,
    Validation,
    NotFound,
    Conflict
}

public sealed record CustomOrderPaymentResult<T>(
    T? Data = default,
    CustomOrderPaymentError Error = CustomOrderPaymentError.None,
    string? ErrorCode = null,
    string? Message = null);

public interface ICustomOrderPaymentRepository
{
    Task<CustomOrderPaymentResult<CustomOrderPaymentReceiptDto>> ConfirmFullPaymentAsync(
        int actorId,
        string actorName,
        RecordFullPaymentCommand command,
        CancellationToken ct);

    Task<CustomOrderPaymentReceiptDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct);
    Task<CustomOrderPaymentReceiptDto?> GetByDepositIdAsync(int depositId, CancellationToken ct);
    Task<ProofFileRecord?> GetProofMetadataAsync(int depositId, CancellationToken ct);
    Task UpdateWhatsAppBridgeAsync(int depositId, string status, string? shareUrl, CancellationToken ct);
}
