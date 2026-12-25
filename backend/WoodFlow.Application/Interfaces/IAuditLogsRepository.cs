using System.ComponentModel.DataAnnotations;

namespace WoodFlow.Application.Interfaces;

public sealed class AuditLogQuery
{
    [Range(1, 100000)] public int Page { get; set; } = 1;
    [Range(1, 50)] public int PageSize { get; set; } = 20;
    [StringLength(50)] public string? Action { get; set; }
    [StringLength(50)] public string? Entity { get; set; }
    [StringLength(100)] public string? Actor { get; set; }
    public bool Unattributed { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

public sealed record AuditEvent(string LogId, DateTime? CreatedAt, int? ActorId, string? ActorName,
    string Action, string Entity, string? RecordId, Dictionary<string,string>? Before, Dictionary<string,string>? After);
public sealed record AuditPage(List<AuditEvent> Events, bool HasNext);
public interface IAuditLogsRepository
{
    Task<AuditPage> ListAsync(AuditLogQuery query, CancellationToken ct);
}
