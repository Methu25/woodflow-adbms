using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Interfaces;

public interface IFullPaymentsRepository
{
    Task<UniversalFullPaymentsWorkspaceDto> GetWorkspaceAsync(FullPaymentFilterQuery query, CancellationToken ct);
    Task<UniversalFullPaymentOrderDetailDto?> GetOrderDetailAsync(string sourceType, int sourceId, CancellationToken ct);
    Task<CustomOrderPaymentResult<FullPaymentConfirmationDto>> RecordCustomOrderRemainingPaymentAsync(
        int actorId,
        string actorName,
        RecordCustomOrderRemainingPaymentCommand command,
        CancellationToken ct);
    Task<CustomOrderPaymentResult<FullPaymentConfirmationDto>> RecordRetailOrderRemainingPaymentAsync(
        int actorId,
        string actorName,
        RecordRetailOrderRemainingPaymentCommand command,
        CancellationToken ct);
    Task<CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>> ConfirmDeliveryAsync(
        string sourceType,
        int sourceId,
        int actorId,
        string actorName,
        CancellationToken ct);
    Task<CustomOrderPaymentReceiptDto?> GetReceiptByDepositIdAsync(int depositId, CancellationToken ct);
}
