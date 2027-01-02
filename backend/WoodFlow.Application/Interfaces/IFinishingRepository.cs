using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Interfaces;

public interface IFinishingRepository
{
    Task<IReadOnlyList<KanbanJobDto>> GetKanbanBoardAsync(CancellationToken ct);
    Task<IReadOnlyList<FinishingHistoryEntryDto>> GetJobHistoryAsync(int jobId, CancellationToken ct);
    Task<string?> GetJobStageAsync(int jobId, CancellationToken ct);
    Task AdvanceStageAsync(int actorId, AdvanceStageRequest request, CancellationToken ct);
    Task<IReadOnlyList<DeliveryScheduleDto>> GetDeliverySchedulesAsync(CancellationToken ct);
    Task<decimal?> GetAuthoritativeRemainingBalanceAsync(int jobId, CancellationToken ct);
    Task<int> ScheduleDeliveryAsync(int actorId, ScheduleDeliveryRequest request, decimal effectiveBalanceDue, CancellationToken ct);
    Task<bool> CompleteDeliveryAsync(int actorId, int jobId, bool finalBalanceCollected, CancellationToken ct);
}
