namespace WoodFlow.Api.Models;

public record KanbanJobDto(
    int JobId,
    int OrderId,
    string FurnitureItem,
    string WoodType,
    int CurrentStage,
    DateTime TargetDeliveryDate,
    string? LatestStatus,
    int? AssignedWorkerId,
    bool? QcPassed,
    string? LatestNotes,
    DateTime? LastStageUpdate,
    int? DeliveryId,
    DateTime? ScheduledDate,
    string? DriverName,
    string? DeliveryStatus,
    decimal? BalanceDue,
    bool? FinalBalanceCollected
);

public record AdvanceStageRequest(
    int JobId,
    int TargetStage,
    int? WorkerId,
    string Status,      // IN_PROGRESS | PASSED | FAILED | REWORK
    string? Notes,
    bool? QcPassed
);

public record ScheduleDeliveryRequest(
    int JobId,
    string CustomerAddress,
    string CustomerPhone,
    DateTime ScheduledDate,
    string DriverName,
    string? LorryNumber,
    decimal BalanceDue
);

public record CompleteDeliveryRequest(
    bool FinalBalanceCollected
);