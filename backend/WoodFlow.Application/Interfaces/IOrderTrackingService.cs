using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Interfaces;

public interface IOrderTrackingService
{
    Task<TrackingDashboardDto> GetDashboardAsync(CancellationToken ct);
    Task<IReadOnlyList<TrackedOrderDto>> GetOrdersAsync(
        string? stage,
        bool historyOnly,
        string? search,
        CancellationToken ct);
    Task<TrackedOrderDetailDto?> GetOrderDetailAsync(int trackingId, CancellationToken ct);
    Task<TrackedOrderDetailDto> UpdateStageAsync(int trackingId, UpdateTrackingStageRequest request, int actorUserId, CancellationToken ct);
    Task<TrackedOrderDetailDto> EditOrderAsync(int trackingId, EditTrackedOrderRequest request, int actorUserId, CancellationToken ct);
    Task<TrackedOrderDetailDto> CancelOrderAsync(int trackingId, CancelTrackedOrderRequest request, int actorUserId, CancellationToken ct);
}
