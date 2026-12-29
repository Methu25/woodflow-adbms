using System;

namespace WoodFlow.Application.Carpentry;

public record ProductionJobSummaryDto(
    int JobId,
    string JobTicketNo,
    int? OrderId,
    string FurnitureType,
    string TimberType,
    string CurrentStage,
    string CustomerName,
    string Priority,
    string DimensionsSpec,
    string? DesignNotes,
    DateTime CreatedAt,
    bool DesignApproved,
    DateTime? DesignApprovedDate,
    DateTime? FrameworkCompletedDate,
    int? LeadCarpenterId,
    string? LeadCarpenterName,
    decimal EstimatedBoardFeet,
    bool CuttingChecklistCompleted,
    bool JointingChecklistCompleted,
    bool AssemblyChecklistCompleted
);

public record CreateJobTicketRequest(
    string FurnitureType,
    string TimberType,
    string CustomerName,
    string Priority,
    string DimensionsSpec,
    string? DesignNotes,
    decimal EstimatedBoardFeet,
    string? TimberRequirementsNotes
);

public record ApproveDesignRequest(
    string? DesignNotes,
    string? DimensionsSpec
);

public record AssignCarpenterRequest(
    int CarpenterId
);

public record FrameworkChecklistRequest(
    bool CuttingCompleted,
    bool JointingCompleted,
    bool AssemblyCompleted,
    string? Notes
);

public record CompleteFrameworkRequest(
    string? HandoverNotes
);

public record JobStageHistoryDto(
    long AuditId,
    string Action,
    string EntityName,
    long? EntityId,
    string? OldValues,
    string? NewValues,
    DateTime Timestamp
);

public record CraftsmanOptionDto(
    int EmployeeId,
    string FullName,
    string EmploymentType
);
