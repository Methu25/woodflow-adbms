using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Interfaces;

public interface IInstallmentRepository
{
    Task<InstallmentPolicyDto> GetPolicyAsync(CancellationToken ct);
    Task<InstallmentPolicyDto> UpdatePolicyAsync(int actorId, UpdateInstallmentPolicyCommand command, CancellationToken ct);
    Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> CreateCustomOrderAgreementAsync(
        int actorId,
        string actorName,
        CreateCustomOrderInstallmentCommand command,
        CancellationToken ct);
    Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> RecordInstallmentPaymentAsync(
        int actorId,
        string actorName,
        RecordInstallmentPaymentCommand command,
        CancellationToken ct);
    Task<InstallmentAgreementDetailsDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct);
    Task<InstallmentAgreementDetailsDto?> GetByAgreementIdAsync(int agreementId, CancellationToken ct);
    Task<GuaranteeDocumentRecord?> GetGuaranteeDocumentAsync(int agreementId, CancellationToken ct);
}
