using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;
using WoodFlow.Domain;
using Xunit;

namespace WoodFlow.Tests;

public sealed class OrderTrackingTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class InMemoryOrderTrackingRepository : IOrderTrackingRepository
    {
        public readonly Dictionary<int, TrackedOrderDto> Orders = new();
        public readonly List<TrackingHistoryEntryDto> History = new();

        public Task<IReadOnlyDictionary<string, int>> GetCustomStageCountsAsync(CancellationToken ct)
        {
            IReadOnlyDictionary<string, int> counts = Orders.Values
                .GroupBy(o => o.CurrentStage)
                .ToDictionary(g => g.Key, g => g.Count());
            return Task.FromResult(counts);
        }

        public Task<IReadOnlyList<TrackedOrderDto>> GetCustomOrdersAsync(
            string? stage, bool handedOverOrHistoryOnly, string? search, CancellationToken ct)
        {
            var q = Orders.Values.AsEnumerable();
            if (handedOverOrHistoryOnly)
                q = q.Where(o => TrackingStages.IsHandedOverOrHistoryStage(o.CurrentStage));
            else if (stage is not null)
                q = q.Where(o => o.CurrentStage == stage);
            else
                q = q.Where(o => TrackingStages.IsMember3ActiveStage(o.CurrentStage));
            return Task.FromResult<IReadOnlyList<TrackedOrderDto>>(q.ToList());
        }

        public Task<TrackedOrderDto?> GetCustomOrderByIdAsync(int trackingId, CancellationToken ct) =>
            Task.FromResult(Orders.TryGetValue(trackingId, out var o) ? o : null);

        public Task<IReadOnlyList<TrackingHistoryEntryDto>> GetHistoryAsync(int trackingId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TrackingHistoryEntryDto>>(History);

        public Task<TrackedOrderDto> UpdateStageAsync(
            int trackingId, string fromStage, string nextStage, string location,
            string? linkedProductionStage, string? customOrderStatus,
            string? note, int actorUserId, CancellationToken ct)
        {
            var current = Orders[trackingId];
            var updated = current with
            {
                CurrentStage = nextStage,
                CurrentLocation = location,
                LinkedProductionStage = linkedProductionStage ?? current.LinkedProductionStage,
                IsMember3Editable = TrackingStages.IsMember3ActiveStage(nextStage),
                CanCancel = TrackingCancellationPolicy.IsOrderEligible(nextStage)
            };
            Orders[trackingId] = updated;
            History.Add(new TrackingHistoryEntryDto(History.Count + 1, "STAGE_UPDATE", fromStage, nextStage, location, note, actorUserId, "Owner", FixedNow));
            return Task.FromResult(updated);
        }

        public Task<TrackedOrderDto> EditOrderAsync(
            int trackingId, string customerName, string deliveryAddress, decimal? agreedPrice,
            int actorUserId, CancellationToken ct)
        {
            var current = Orders[trackingId];
            var newPrice = agreedPrice ?? current.AgreedPrice;
            var remaining = Math.Max(0m, newPrice - current.TotalPaid);
            var updated = current with
            {
                CustomerName = customerName,
                DeliveryAddress = deliveryAddress,
                AgreedPrice = newPrice,
                RemainingBalance = remaining,
                PaymentStatus = remaining <= 0m ? "PAID" : "PARTIAL"
            };
            Orders[trackingId] = updated;
            return Task.FromResult(updated);
        }

        public Task<TrackedOrderDto> CancelOrderAsync(
            int trackingId, string fromStage, decimal deductionAmount, decimal refundAmount,
            string reason, int actorUserId, CancellationToken ct)
        {
            var current = Orders[trackingId];
            var updated = current with
            {
                CurrentStage = TrackingStages.Cancelled,
                IsMember3Editable = false,
                CanCancel = false,
                CancelledAt = FixedNow,
                CancellationReason = reason,
                DeductionAmount = deductionAmount,
                RefundAmount = refundAmount
            };
            Orders[trackingId] = updated;
            return Task.FromResult(updated);
        }
    }

    private static TrackedOrderDto MakeCustomOrder(
        int id, string stage, DateTimeOffset orderDate,
        decimal agreed = 150000m, decimal advance = 60000m, decimal totalPaid = 60000m) =>
        new(
            id, $"ORD-2026-{id}", TrackingOrderTypes.Custom, id, id,
            "Sunil Jayakody", "Kottawa", "King Teak Bed", 1, orderDate,
            stage, TrackingLocations.Workshop, "DESIGN_APPROVAL",
            agreed, advance, totalPaid, Math.Max(0m, agreed - totalPaid),
            agreed - totalPaid <= 0m ? "PAID" : "PARTIAL",
            TrackingStages.IsMember3ActiveStage(stage),
            TrackingCancellationPolicy.IsOrderEligible(stage),
            null, null, null, null);

    [Fact]
    public async Task Member3_HandsOverCarpentryOrder_ToMember4Finishing()
    {
        var repo = new InMemoryOrderTrackingRepository();
        repo.Orders[1] = MakeCustomOrder(1, TrackingStages.Carpentry, FixedNow.AddDays(-3));
        var svc = new OrderTrackingService(repo, new FakeTimeProvider(FixedNow));

        var detail = await svc.UpdateStageAsync(
            1, new UpdateTrackingStageRequest(TrackingStages.SprayFinishing, "Framework verified"), 1, default);

        Assert.Equal(TrackingStages.SprayFinishing, detail.Order.CurrentStage);
        Assert.Equal("CUSHIONING_UPHOLSTERY", detail.Order.LinkedProductionStage);
        Assert.False(detail.Order.IsMember3Editable);
        Assert.Empty(detail.AllowedNextStages);
    }

    [Fact]
    public async Task Member3_CannotUpdate_Member4FinishingOrDeliveryStages()
    {
        var repo = new InMemoryOrderTrackingRepository();
        repo.Orders[2] = MakeCustomOrder(2, TrackingStages.SprayFinishing, FixedNow.AddDays(-5));
        var svc = new OrderTrackingService(repo, new FakeTimeProvider(FixedNow));

        var ex = await Assert.ThrowsAsync<TrackingBusinessException>(() =>
            svc.UpdateStageAsync(2, new UpdateTrackingStageRequest(TrackingStages.ReadyForDelivery, null), 1, default));

        Assert.Equal(409, ex.StatusCode);
        Assert.Contains("Member 4", ex.Message);
    }

    [Fact]
    public async Task Member3_Dashboard_OnlyShowsMember3ActiveStages()
    {
        var repo = new InMemoryOrderTrackingRepository();
        repo.Orders[1] = MakeCustomOrder(1, TrackingStages.AwaitingRawFurniture, FixedNow.AddDays(-1));
        repo.Orders[2] = MakeCustomOrder(2, TrackingStages.Carpentry, FixedNow.AddDays(-2));
        repo.Orders[3] = MakeCustomOrder(3, TrackingStages.SprayFinishing, FixedNow.AddDays(-4));
        var svc = new OrderTrackingService(repo, new FakeTimeProvider(FixedNow));

        var dashboard = await svc.GetDashboardAsync(default);

        Assert.Equal(2, dashboard.CustomStages.Count);
        Assert.Equal(2, dashboard.ActiveCustomTotal);
        Assert.Equal(1, dashboard.HandedOverAndHistoryTotal);
    }

    [Fact]
    public async Task CancelOrder_WithinSevenDays_DeductsFivePercentOfAdvance()
    {
        var repo = new InMemoryOrderTrackingRepository();
        repo.Orders[3] = MakeCustomOrder(3, TrackingStages.Carpentry, FixedNow.AddDays(-4), agreed: 180000m, advance: 60000m, totalPaid: 60000m);
        var svc = new OrderTrackingService(repo, new FakeTimeProvider(FixedNow));

        var result = await svc.CancelOrderAsync(3, new CancelTrackedOrderRequest("Customer requested cancellation"), 1, default);

        Assert.Equal(TrackingStages.Cancelled, result.Order.CurrentStage);
        Assert.Equal(3000m, result.Order.DeductionAmount);
        Assert.Equal(57000m, result.Order.RefundAmount);
    }

    [Fact]
    public async Task CancelOrder_AfterSevenDays_IsNonRefundable()
    {
        var repo = new InMemoryOrderTrackingRepository();
        repo.Orders[4] = MakeCustomOrder(4, TrackingStages.Carpentry, FixedNow.AddDays(-9), agreed: 180000m, advance: 60000m, totalPaid: 60000m);
        var svc = new OrderTrackingService(repo, new FakeTimeProvider(FixedNow));

        var result = await svc.CancelOrderAsync(4, new CancelTrackedOrderRequest("Late cancellation"), 1, default);

        Assert.Equal(TrackingStages.Cancelled, result.Order.CurrentStage);
        Assert.Equal(60000m, result.Order.DeductionAmount);
        Assert.Equal(0m, result.Order.RefundAmount);
    }
}
