namespace WoodFlow.Application.Interfaces;

public enum SessionAuditEvent { LoginSuccess, LoginFailed, Logout }

public interface ISessionAudit
{
    Task RecordAsync(SessionAuditEvent action, int? verifiedUserId, CancellationToken ct);
}
