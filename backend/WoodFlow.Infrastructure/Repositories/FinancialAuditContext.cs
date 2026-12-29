using Npgsql;

namespace WoodFlow.Infrastructure.Repositories;

internal static class FinancialAuditContext
{
    internal static async Task SetAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, int actorId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorId);
        await using var command = new NpgsqlCommand("SELECT set_config('app.current_user_id', @actor::text, true)", connection, transaction);
        command.Parameters.AddWithValue("actor", actorId);
        await command.ExecuteNonQueryAsync(ct);
    }
}
