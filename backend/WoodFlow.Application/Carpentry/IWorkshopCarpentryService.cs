using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace WoodFlow.Application.Carpentry;

public interface IWorkshopCarpentryService
{
    Task<IReadOnlyList<ProductionJobSummaryDto>> GetJobsAsync(string? stage, string? timberType, string? search);
    Task<ProductionJobSummaryDto?> GetJobByIdAsync(int id);
    Task<ProductionJobSummaryDto> CreateJobTicketAsync(CreateJobTicketRequest request);
    Task<ProductionJobSummaryDto> ApproveDesignAsync(int jobId, ApproveDesignRequest request);
    Task<ProductionJobSummaryDto> AssignCarpenterAsync(int jobId, AssignCarpenterRequest request);
    Task<ProductionJobSummaryDto> UpdateChecklistAsync(int jobId, FrameworkChecklistRequest request);
    Task<ProductionJobSummaryDto> CompleteFrameworkAsync(int jobId, CompleteFrameworkRequest request);
    Task<IReadOnlyList<JobStageHistoryDto>> GetJobHistoryAsync(int jobId);
    Task<IReadOnlyList<CraftsmanOptionDto>> GetCraftsmenAsync();
}
