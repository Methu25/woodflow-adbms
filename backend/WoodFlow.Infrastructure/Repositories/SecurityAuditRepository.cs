using Npgsql;
using NpgsqlTypes;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class SecurityAuditRepository(Database database) : ISessionAudit
{
    public async Task RecordAsync(SessionAuditEvent action, int? verifiedUserId, CancellationToken ct)
    {
        var name = action switch
        {
            SessionAuditEvent.LoginFailed when verifiedUserId is null => "LOGIN_FAILED",
            SessionAuditEvent.LoginSuccess when verifiedUserId.HasValue => "LOGIN_SUCCESS",
            SessionAuditEvent.Logout when verifiedUserId.HasValue => "LOGOUT",
            _ => throw new ArgumentException("Invalid session audit event.")
        };
        await using var connection = await database.OpenAsync(ct);
        await WriteAsync(connection, null, name, "authentication", verifiedUserId, verifiedUserId, ct);
    }

    internal static async Task WriteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string action, string entity, int? actor, int? target, CancellationToken ct,
        string? beforeJson = null, string? afterJson = null)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO public.audit_logs (action, entity_name, user_id, entity_id, old_values, new_values)
            VALUES (@action, @entity, @actor, @target, @before, @after)
            """, connection, transaction);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.Add("before", NpgsqlDbType.Jsonb).Value = (object?)beforeJson ?? DBNull.Value;
        command.Parameters.Add("after", NpgsqlDbType.Jsonb).Value = (object?)afterJson ?? DBNull.Value;
        command.Parameters.AddWithValue("entity", entity);
        command.Parameters.Add("actor", NpgsqlDbType.Integer).Value = (object?)actor ?? DBNull.Value;
        command.Parameters.Add("target", NpgsqlDbType.Integer).Value = (object?)target ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(ct);
    }
}
