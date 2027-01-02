using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Domain;

namespace WoodFlow.Application.Services;

public sealed class TrackingBusinessException(string message, int statusCode = 400) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class OrderTrackingService(
    IOrderTrackingRepository repository,
    TimeProvider timeProvider) : IOrderTrackingService
{
    private static readonly (string Stage, string Label, string Description)[] Member3StageMeta =
    [
        (TrackingStages.AwaitingRawFurniture, "Awaiting Raw Furniture", "Stage 1 · Waiting for raw furniture from Moratuwa supplier"),
        (TrackingStages.Carpentry, "Carpentry", "Stage 2 · Carpenter working on furniture framework")
    ];

    public async Task<TrackingDashboardDto> GetDashboardAsync(CancellationToken ct)
    {
        var counts = await repository.GetCustomStageCountsAsync(ct);

        int GetCount(string stage) => counts.TryGetValue(stage, out var count) ? count : 0;

        var customStages = Member3StageMeta
            .Select(m => new TrackingStageCountDto(m.Stage, m.Label, m.Description, GetCount(m.Stage)))
            .ToArray();

        var handedOverAndHistory =
            GetCount(TrackingStages.SprayFinishing) +
            GetCount(TrackingStages.ReadyForDelivery) +
            GetCount(TrackingStages.Delivered) +
            GetCount(TrackingStages.Cancelled);

        return new TrackingDashboardDto(
            customStages,
            customStages.Sum(x => x.Count),
            handedOverAndHistory);
    }

    public Task<IReadOnlyList<TrackedOrderDto>> GetOrdersAsync(
        string? stage,
        bool historyOnly,
        string? search,
        CancellationToken ct)
    {
        var normalizedStage = string.IsNullOrWhiteSpace(stage) ? null : stage.Trim().ToUpperInvariant();
        if (!historyOnly && normalizedStage is not null && !TrackingStages.IsMember3ActiveStage(normalizedStage))
            throw new TrackingBusinessException("Only Member 3 active stages (AWAITING_RAW_FURNITURE, CARPENTRY) can be filtered here.");

        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        return repository.GetCustomOrdersAsync(normalizedStage, historyOnly, normalizedSearch, ct);
    }

    public async Task<TrackedOrderDetailDto?> GetOrderDetailAsync(int trackingId, CancellationToken ct)
    {
        var order = await repository.GetCustomOrderByIdAsync(trackingId, ct);
        if (order is null)
            return null;

        var history = await repository.GetHistoryAsync(trackingId, ct);
        return BuildDetail(order, history);
    }

    public async Task<TrackedOrderDetailDto> UpdateStageAsync(
        int trackingId,
        UpdateTrackingStageRequest request,
        int actorUserId,
        CancellationToken ct)
    {
        var order = await repository.GetCustomOrderByIdAsync(trackingId, ct)
            ?? throw new TrackingBusinessException($"Custom order #{trackingId} not found.", 404);

        if (!TrackingStages.IsMember3ActiveStage(order.CurrentStage))
            throw new TrackingBusinessException(
                "This order has already been handed over to Member 4 (Finishing & Delivery) or closed and cannot be modified here.", 409);

        var nextStage = request.NextStage?.Trim().ToUpperInvariant() ?? "";
        var allowed = TrackingStages.GetAllowedNextStages(order.CurrentStage);
        if (!allowed.Contains(nextStage, StringComparer.Ordinal))
            throw new TrackingBusinessException(
                $"Member 3 cannot move order from {order.CurrentStage} to {nextStage}.");

        var resolvedLocation = TrackingStages.GetDefaultLocation(nextStage);
        var linkedProductionStage = TrackingStages.MapToProductionJobStage(nextStage);
        var customOrderStatus = TrackingStages.MapToCustomOrderStatus(nextStage);

        var note = string.IsNullOrWhiteSpace(request.Note)
            ? (nextStage == TrackingStages.SprayFinishing ? "Carpentry complete — handed over to Member 4 (Finishing)." : null)
            : request.Note.Trim();
        if (note is { Length: > 500 })
            throw new TrackingBusinessException("Tracking note must be 500 characters or fewer.");

        var updated = await repository.UpdateStageAsync(
            trackingId,
            order.CurrentStage,
            nextStage,
            resolvedLocation,
            linkedProductionStage,
            customOrderStatus,
            note,
            actorUserId,
            ct);

        var history = await repository.GetHistoryAsync(trackingId, ct);
        return BuildDetail(updated, history);
    }

    public async Task<TrackedOrderDetailDto> EditOrderAsync(
        int trackingId,
        EditTrackedOrderRequest request,
        int actorUserId,
        CancellationToken ct)
    {
        var order = await repository.GetCustomOrderByIdAsync(trackingId, ct)
            ?? throw new TrackingBusinessException($"Custom order #{trackingId} not found.", 404);

        if (!TrackingStages.IsMember3ActiveStage(order.CurrentStage))
            throw new TrackingBusinessException(
                "Only active Member 3 custom orders can be edited here.", 409);

        var customerName = request.CustomerName?.Trim() ?? "";
        var deliveryAddress = request.DeliveryAddress?.Trim() ?? "";
        if (customerName.Length is < 2 or > 120)
            throw new TrackingBusinessException("Customer name must be between 2 and 120 characters.");
        if (deliveryAddress.Length > 500)
            throw new TrackingBusinessException("Delivery address must be 500 characters or fewer.");

        decimal? newAgreedPrice = null;
        if (request.AgreedPrice.HasValue)
        {
            if (request.AgreedPrice.Value <= 0m)
                throw new TrackingBusinessException("Agreed price must be greater than zero.");
            if (request.AgreedPrice.Value < order.TotalPaid)
                throw new TrackingBusinessException(
                    $"Agreed price cannot be lower than total already paid (Rs. {order.TotalPaid:N2}).");
            newAgreedPrice = Math.Round(request.AgreedPrice.Value, 2, MidpointRounding.AwayFromZero);
        }

        var updated = await repository.EditOrderAsync(
            trackingId,
            customerName,
            deliveryAddress,
            newAgreedPrice,
            actorUserId,
            ct);

        var history = await repository.GetHistoryAsync(trackingId, ct);
        return BuildDetail(updated, history);
    }

    public async Task<TrackedOrderDetailDto> CancelOrderAsync(
        int trackingId,
        CancelTrackedOrderRequest request,
        int actorUserId,
        CancellationToken ct)
    {
        var order = await repository.GetCustomOrderByIdAsync(trackingId, ct)
            ?? throw new TrackingBusinessException($"Custom order #{trackingId} not found.", 404);

        var calc = TrackingCancellationPolicy.Evaluate(
            order.CurrentStage,
            order.OrderDate,
            order.AdvancePaid,
            timeProvider.GetUtcNow());

        if (!calc.IsEligible)
            throw new TrackingBusinessException(calc.PolicySummary, 409);

        var reason = string.IsNullOrWhiteSpace(request.Reason)
            ? "Cancelled by owner."
            : request.Reason.Trim();
        if (reason.Length > 500)
            throw new TrackingBusinessException("Cancellation reason must be 500 characters or fewer.");

        var updated = await repository.CancelOrderAsync(
            trackingId,
            order.CurrentStage,
            calc.DeductionAmount,
            calc.RefundAmount,
            reason,
            actorUserId,
            ct);

        var history = await repository.GetHistoryAsync(trackingId, ct);
        return BuildDetail(updated, history);
    }

    private TrackedOrderDetailDto BuildDetail(TrackedOrderDto order, IReadOnlyList<TrackingHistoryEntryDto> history)
    {
        var allowedNext = TrackingStages.GetAllowedNextStages(order.CurrentStage);
        var calc = TrackingCancellationPolicy.Evaluate(
            order.CurrentStage,
            order.OrderDate,
            order.AdvancePaid,
            timeProvider.GetUtcNow());

        var preview = new CancellationPreviewDto(
            calc.IsEligible,
            calc.DaysElapsed,
            calc.WithinSevenDays,
            calc.AdvanceAmount,
            calc.DeductionAmount,
            calc.RefundAmount,
            calc.PolicySummary);

        return new TrackedOrderDetailDto(order, allowedNext, preview, history);
    }
}
