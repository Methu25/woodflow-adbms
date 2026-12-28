using Npgsql;
using NpgsqlTypes;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class OwnerNotificationRepository(Database database) : IOwnerNotificationRepository
{
    public async Task<OwnerNotificationFeedDto> GetRecentAsync(int limit, CancellationToken ct)
    {
        var safeLimit = Math.Clamp(limit, 1, 100);
        await using var conn = await database.OpenAsync(ct);

        await using (var purgeCmd = new NpgsqlCommand("CALL public.sp_purge_expired_owner_notifications();", conn))
            await purgeCmd.ExecuteNonQueryAsync(ct);

        int unreadCount;
        await using (var countCmd = new NpgsqlCommand(
            "SELECT COUNT(*)::INT FROM public.owner_notifications WHERE is_read = FALSE;", conn))
        {
            unreadCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));
        }

        const string sql = """
            SELECT notification_id::text, actor_user_id, actor_name, action_type,
                   entity_name, entity_id::text, message, is_read, created_at
            FROM public.owner_notifications
            ORDER BY created_at DESC, notification_id DESC
            LIMIT @limit;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("limit", NpgsqlDbType.Integer).Value = safeLimit;

        var items = new List<OwnerNotificationDto>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(new OwnerNotificationDto(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6),
                reader.GetBoolean(7),
                reader.GetFieldValue<DateTimeOffset>(8)));
        }

        return new OwnerNotificationFeedDto(unreadCount, items);
    }

    public async Task<bool> MarkReadAsync(long notificationId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.owner_notifications SET is_read = TRUE, read_at = COALESCE(read_at, CURRENT_TIMESTAMP) WHERE notification_id = @id;", conn);
        cmd.Parameters.Add("id", NpgsqlDbType.Bigint).Value = notificationId;
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<int> MarkAllReadAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.owner_notifications SET is_read = TRUE, read_at = COALESCE(read_at, CURRENT_TIMESTAMP) WHERE is_read = FALSE;", conn);
        return await cmd.ExecuteNonQueryAsync(ct);
    }
}
