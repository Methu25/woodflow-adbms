using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Interfaces;

public interface IOrderTrackingRepository
{
    Task<IReadOnlyDictionary<string, int>> GetCustomStageCountsAsync(CancellationToken ct);
    Task<IReadOnlyList<TrackedOrderDto>> GetCustomOrdersAsync(
        string? stage,
        bool handedOverOrHistoryOnly,
        string? search,
        CancellationToken ct);
    Task<TrackedOrderDto?> GetCustomOrderByIdAsync(int trackingId, CancellationToken ct);
    Task<IReadOnlyList<TrackingHistoryEntryDto>> GetHistoryAsync(int trackingId, CancellationToken ct);
    Task<TrackedOrderDto> UpdateStageAsync(
        int trackingId,
        string fromStage,
        string nextStage,
        string location,
        string? linkedProductionStage,
        string? customOrderStatus,
        string? note,
        int actorUserId,
        CancellationToken ct);
    Task<TrackedOrderDto> EditOrderAsync(
        int trackingId,
        string customerName,
        string deliveryAddress,
        decimal? agreedPrice,
        int actorUserId,
        CancellationToken ct);
    Task<TrackedOrderDto> CancelOrderAsync(
        int trackingId,
        string fromStage,
        decimal deductionAmount,
        decimal refundAmount,
        string reason,
        int actorUserId,
        CancellationToken ct);
}
