namespace WoodFlow.Application.DTOs;

public sealed record KanbanJobDto(
    int JobId,
    string JobTicketNo,
    int? OrderId,
    string FurnitureType,
    string TimberType,
    string CustomerName,
    string Priority,
    string CurrentStage,
    DateTime? TargetDeliveryDate,
    bool IsCompleted,
    string? LatestStatus,
    int? AssignedWorkerId,
    bool? QcPassed,
    string? LatestNotes,
    DateTimeOffset? LastStageUpdate,
    int? DeliveryId,
    DateTime? ScheduledDate,
    string? DriverName,
    string? LorryNumber,
    string? DeliveryStatus,
    decimal? BalanceDue,
    bool? FinalBalanceCollected
);

public sealed record FinishingHistoryEntryDto(
    int HistoryId,
    int JobId,
    string Stage,
    int? AssignedWorkerId,
    string Status,
    bool? QcPassed,
    string? Notes,
    int? LoggedBy,
    DateTimeOffset LoggedAt
);

public sealed record DeliveryScheduleDto(
    int DeliveryId,
    int JobId,
    string JobTicketNo,
    string CustomerAddress,
    string CustomerPhone,
    DateTime ScheduledDate,
    string DriverName,
    string? LorryNumber,
    string DeliveryStatus,
    decimal BalanceDue,
    bool FinalBalanceCollected,
    DateTimeOffset? DeliveredAt,
    string FurnitureType,
    DateTime? TargetDeliveryDate
);

public sealed record AdvanceStageRequest(
    int JobId,
    string TargetStage,
    int? WorkerId,
    string Status,
    string? Notes,
    bool? QcPassed
);

public sealed record ScheduleDeliveryRequest(
    int JobId,
    string CustomerAddress,
    string CustomerPhone,
    DateTime ScheduledDate,
    string DriverName,
    string? LorryNumber,
    decimal BalanceDue
);

public sealed record CompleteDeliveryRequest(
    bool FinalBalanceCollected
);

public sealed record FinishingActionResult(string Message);

public sealed record ScheduleDeliveryResult(int DeliveryId, string Message);
