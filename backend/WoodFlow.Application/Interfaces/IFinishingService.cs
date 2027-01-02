using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Interfaces;

public interface IFinishingService
{
    Task<IReadOnlyList<KanbanJobDto>> GetKanbanBoardAsync(CancellationToken ct);
    Task<IReadOnlyList<FinishingHistoryEntryDto>> GetJobHistoryAsync(int jobId, CancellationToken ct);
    Task<FinishingActionResult> AdvanceStageAsync(int actorId, AdvanceStageRequest request, CancellationToken ct);
    Task<IReadOnlyList<DeliveryScheduleDto>> GetDeliverySchedulesAsync(CancellationToken ct);
    Task<ScheduleDeliveryResult> ScheduleDeliveryAsync(int actorId, ScheduleDeliveryRequest request, CancellationToken ct);
    Task<FinishingActionResult> CompleteDeliveryAsync(int actorId, int jobId, CompleteDeliveryRequest request, CancellationToken ct);
}
