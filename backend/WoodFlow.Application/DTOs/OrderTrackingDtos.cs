using System;
using System.Collections.Generic;

namespace WoodFlow.Application.DTOs;

public sealed record TrackingStageCountDto(
    string Stage,
    string Label,
    string Description,
    int Count
);

public sealed record TrackingDashboardDto(
    IReadOnlyList<TrackingStageCountDto> CustomStages,
    int ActiveCustomTotal,
    int HandedOverAndHistoryTotal
);

public sealed record TrackedOrderDto(
    int TrackingId,
    string OrderCode,
    string OrderType,
    int? CustomOrderId,
    int? ProductionJobId,
    string CustomerName,
    string DeliveryAddress,
    string ItemSummary,
    int Quantity,
    DateTimeOffset OrderDate,
    string CurrentStage,
    string CurrentLocation,
    string? LinkedProductionStage,
    decimal AgreedPrice,
    decimal AdvancePaid,
    decimal TotalPaid,
    decimal RemainingBalance,
    string PaymentStatus,
    bool IsMember3Editable,
    bool CanCancel,
    DateTimeOffset? CancelledAt,
    string? CancellationReason,
    decimal? RefundAmount,
    decimal? DeductionAmount
);

public sealed record TrackingHistoryEntryDto(
    long HistoryId,
    string EventType,
    string? FromStage,
    string ToStage,
    string Location,
    string? Note,
    int? ChangedByUserId,
    string? ChangedByName,
    DateTimeOffset ChangedAt
);

public sealed record CancellationPreviewDto(
    bool IsEligible,
    int DaysElapsed,
    bool WithinSevenDays,
    decimal AdvanceAmount,
    decimal DeductionAmount,
    decimal RefundAmount,
    string PolicySummary
);

public sealed record TrackedOrderDetailDto(
    TrackedOrderDto Order,
    IReadOnlyList<string> AllowedNextStages,
    CancellationPreviewDto CancellationPreview,
    IReadOnlyList<TrackingHistoryEntryDto> History
);

public sealed record UpdateTrackingStageRequest(
    string NextStage,
    string? Note
);

public sealed record EditTrackedOrderRequest(
    string CustomerName,
    string DeliveryAddress,
    decimal? AgreedPrice
);

public sealed record CancelTrackedOrderRequest(
    string? Reason
);
