using System.Text.RegularExpressions;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Domain;

namespace WoodFlow.Application.Services;

public sealed class FinishingBusinessException(string message, int statusCode = 400) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed partial class FinishingService(IFinishingRepository repository) : IFinishingService
{
    [GeneratedRegex(@"^[0-9+\-\s()]{7,20}$")]
    private static partial Regex PhoneRegex();

    public Task<IReadOnlyList<KanbanJobDto>> GetKanbanBoardAsync(CancellationToken ct) =>
        repository.GetKanbanBoardAsync(ct);

    public async Task<IReadOnlyList<FinishingHistoryEntryDto>> GetJobHistoryAsync(int jobId, CancellationToken ct)
    {
        if (jobId <= 0)
            throw new FinishingBusinessException("Valid job ID is required.");

        return await repository.GetJobHistoryAsync(jobId, ct);
    }

    public async Task<FinishingActionResult> AdvanceStageAsync(int actorId, AdvanceStageRequest request, CancellationToken ct)
    {
        if (actorId <= 0)
            throw new FinishingBusinessException("Authenticated actor is required.", 403);
        if (request.JobId <= 0)
            throw new FinishingBusinessException("Valid job ID is required.");
        if (request.WorkerId is <= 0)
            throw new FinishingBusinessException("Worker ID must be positive when specified.");

        var targetStage = (request.TargetStage ?? string.Empty).Trim().ToUpperInvariant();
        var status = (request.Status ?? string.Empty).Trim().ToUpperInvariant();

        if (!FinishingStages.IsValidTargetStage(targetStage))
            throw new FinishingBusinessException($"Invalid target stage '{request.TargetStage}'.");
        if (!FinishingStages.IsValidStatus(status))
            throw new FinishingBusinessException($"Invalid status '{request.Status}'.");

        var currentStage = await repository.GetJobStageAsync(request.JobId, ct);
        if (currentStage is null)
            throw new FinishingBusinessException($"Production job {request.JobId} not found.", 404);

        if (currentStage == FinishingStages.DesignApproval)
            throw new FinishingBusinessException($"Job {request.JobId} is still in DESIGN_APPROVAL. Complete Stages 1-2 first.");

        if (status == "FAILED")
        {
            if (currentStage != FinishingStages.QualityInspection)
                throw new FinishingBusinessException("QC failure rework can only be triggered from QUALITY_INSPECTION.");

            if (!FinishingStages.IsValidReworkStage(targetStage))
                throw new FinishingBusinessException("QC failure rework must route back to CUSHIONING_UPHOLSTERY or SANDING_SPRAY_POLISHING.");
        }
        else if (!FinishingStages.IsValidForwardTransition(currentStage, targetStage))
        {
            throw new FinishingBusinessException($"Cannot transition job {request.JobId} from {currentStage} to {targetStage}.");
        }

        var normalized = request with
        {
            TargetStage = targetStage,
            Status = status,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            QcPassed = status == "FAILED" ? false : request.QcPassed
        };

        await repository.AdvanceStageAsync(actorId, normalized, ct);
        return new FinishingActionResult($"Job {request.JobId} moved to {targetStage}.");
    }

    public Task<IReadOnlyList<DeliveryScheduleDto>> GetDeliverySchedulesAsync(CancellationToken ct) =>
        repository.GetDeliverySchedulesAsync(ct);

    public async Task<ScheduleDeliveryResult> ScheduleDeliveryAsync(int actorId, ScheduleDeliveryRequest request, CancellationToken ct)
    {
        if (actorId <= 0)
            throw new FinishingBusinessException("Authenticated actor is required.", 403);
        if (request.JobId <= 0)
            throw new FinishingBusinessException("Valid job ID is required.");

        var address = (request.CustomerAddress ?? string.Empty).Trim();
        var phone = (request.CustomerPhone ?? string.Empty).Trim();
        var driver = (request.DriverName ?? string.Empty).Trim();
        var lorry = string.IsNullOrWhiteSpace(request.LorryNumber) ? null : request.LorryNumber.Trim();

        if (address.Length < 5 || address.Length > 500)
            throw new FinishingBusinessException("Customer address must be between 5 and 500 characters.");
        if (!PhoneRegex().IsMatch(phone))
            throw new FinishingBusinessException("Customer phone must be 7-20 characters containing digits, spaces, +, -, or parentheses.");
        if (driver.Length < 2 || driver.Length > 100)
            throw new FinishingBusinessException("Driver name must be between 2 and 100 characters.");
        if (lorry is { Length: > 30 })
            throw new FinishingBusinessException("Lorry number cannot exceed 30 characters.");
        if (request.BalanceDue < 0m)
            throw new FinishingBusinessException("Balance due cannot be negative.");

        var currentStage = await repository.GetJobStageAsync(request.JobId, ct);
        if (currentStage is null)
            throw new FinishingBusinessException($"Production job {request.JobId} not found.", 404);
        if (currentStage is not FinishingStages.QualityInspection and not FinishingStages.Delivery)
            throw new FinishingBusinessException("Delivery can only be scheduled once a job reaches QUALITY_INSPECTION.");

        var authoritativeBalance = await repository.GetAuthoritativeRemainingBalanceAsync(request.JobId, ct);
        var effectiveBalanceDue = authoritativeBalance ?? request.BalanceDue;
        if (authoritativeBalance.HasValue && request.BalanceDue < authoritativeBalance.Value)
        {
            throw new FinishingBusinessException(
                $"Remaining custom order balance is LKR {authoritativeBalance.Value:N2}; cannot schedule delivery with a lower balance.");
        }

        var normalized = request with
        {
            CustomerAddress = address,
            CustomerPhone = phone,
            DriverName = driver,
            LorryNumber = lorry,
            BalanceDue = effectiveBalanceDue
        };

        var deliveryId = await repository.ScheduleDeliveryAsync(actorId, normalized, effectiveBalanceDue, ct);
        return new ScheduleDeliveryResult(deliveryId, "Delivery scheduled successfully.");
    }

    public async Task<FinishingActionResult> CompleteDeliveryAsync(int actorId, int jobId, CompleteDeliveryRequest request, CancellationToken ct)
    {
        if (actorId <= 0)
            throw new FinishingBusinessException("Authenticated actor is required.", 403);
        if (jobId <= 0)
            throw new FinishingBusinessException("Valid job ID is required.");

        var updated = await repository.CompleteDeliveryAsync(actorId, jobId, request.FinalBalanceCollected, ct);
        if (!updated)
            throw new FinishingBusinessException($"No delivery schedule found for Job {jobId}.", 404);

        return new FinishingActionResult($"Job {jobId} marked DELIVERED and moved to DELIVERY.");
    }
}
