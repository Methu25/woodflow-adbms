using System.Text.Json;
using Npgsql;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class AuditLogsRepository(Database database) : IAuditLogsRepository
{
    public async Task<AuditPage> ListAsync(AuditLogQuery query, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT a.log_id::text, a.created_at, a.user_id, u.full_name, a.action, a.entity_name, a.entity_id::text,
                   a.old_values::text, a.new_values::text
            FROM public.audit_logs a LEFT JOIN public.users u ON u.user_id = a.user_id
            WHERE (@action = '' OR lower(a.action) = lower(@action))
              AND (@entity = '' OR lower(a.entity_name) = lower(@entity))
              AND (@actor = '' OR strpos(lower(u.full_name), lower(@actor)) > 0)
              AND (NOT @unattributed OR a.user_id IS NULL)
              AND (@from IS NULL OR a.created_at >= (@from::timestamp AT TIME ZONE 'UTC'))
              AND (@to IS NULL OR a.created_at < ((@to + 1)::timestamp AT TIME ZONE 'UTC'))
            ORDER BY a.created_at DESC NULLS LAST, a.log_id DESC
            LIMIT @limit OFFSET @offset
            """, connection);
        command.Parameters.AddWithValue("action", query.Action?.Trim() ?? "");
        command.Parameters.AddWithValue("entity", query.Entity?.Trim() ?? "");
        command.Parameters.AddWithValue("actor", query.Actor?.Trim() ?? "");
        command.Parameters.AddWithValue("unattributed", query.Unattributed);
        command.Parameters.AddWithValue("from", NpgsqlTypes.NpgsqlDbType.Date, (object?)query.From ?? DBNull.Value);
        command.Parameters.AddWithValue("to", NpgsqlTypes.NpgsqlDbType.Date, (object?)query.To ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", query.PageSize + 1);
        command.Parameters.AddWithValue("offset", (query.Page - 1) * query.PageSize);
        List<AuditEvent> events = [];
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (events.Count == query.PageSize) return new(events, true);
            var entity = reader.GetString(5);
            var action = reader.GetString(4);
            events.Add(new(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetDateTime(1),
                reader.IsDBNull(2) ? null : reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                action, entity, reader.IsDBNull(6) ? null : reader.GetString(6),
                ApprovedValues(entity, reader.IsDBNull(7) ? null : reader.GetString(7), action),
                ApprovedValues(entity, reader.IsDBNull(8) ? null : reader.GetString(8), action)));
        }
        return new(events, false);
    }

    public static Dictionary<string,string>? ApprovedValues(string entity, string? json, string? action = null)
    {
        if (json is null) return null;
        string[] fields = entity switch {
            "showroom_stock_movements" => ["product_id", "movement_type", "quantity_changed", "stock_before", "stock_after"],
            "finished_furniture" => ["retail_price"],
            "users" => ["username", "role", "account_status", "is_active"],
            "production_jobs" => ["stage"],
            "showroom_invoices" when action is "POS_INVOICE_VOIDED" or "POS_INVOICE_REFUNDED" =>
                ["status", "totalAmount", "refundAmount", "restoredUnits", "subtotal_amount", "discount_percent", "discount_amount", "total_amount", "payment_mode", "invoice_status"],
            "showroom_invoices" => ["subtotal_amount", "discount_percent", "discount_amount", "total_amount", "payment_mode", "invoice_status"],
            "pos_till_sessions" => ["opening_float", "expected_cash_amount", "counted_cash_amount", "variance_amount", "safe_deposit_cash", "session_status"],
            "raw_material_receipts" => ["material_id", "supplier_id", "quantity_received", "unit_cost"],
            "raw_material_consumptions" => ["material_id", "quantity_issued", "unit_cost_at_time"],
            "worker_advances" => ["employee_id", "amount", "is_settled"],
            "monthly_payroll_settlements" => ["employee_id", "settlement_period", "base_salary_paid", "total_piecework_earned", "advances_deducted", "net_payout"],
            _ => []
        };
        Dictionary<string,string> values = [];
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return values;
        if (entity == "users" && document.RootElement.TryGetProperty("request_id", out var requestId)
            && requestId.ValueKind == JsonValueKind.String && requestId.TryGetGuid(out var id))
        {
            values["Recovery request"] = id.ToString();
            if (document.RootElement.TryGetProperty("approved_by_owner_id", out var owner)
                && owner.ValueKind == JsonValueKind.Number && owner.TryGetInt32(out var ownerId))
                values["Approved by"] = $"Owner #{ownerId}";
        }
        if (entity == "assistant_user_permissions")
        {
            if (document.RootElement.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String)
                values["Mode"] = mode.GetString()!;
            if (document.RootElement.TryGetProperty("permissions", out var grants) && grants.ValueKind == JsonValueKind.Array)
            {
                var keys = grants.EnumerateArray().Where(key => key.ValueKind == JsonValueKind.String)
                    .Select(key => key.GetString()).ToArray();
                values["Effective permissions"] = keys.Length == 0 ? "None" : string.Join(", ", keys);
            }
            return values;
        }
        foreach (var field in fields)
            if (document.RootElement.TryGetProperty(field, out var value) &&
                value.ValueKind is JsonValueKind.String or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number)
                values[field] = value.ToString();
        return values;
    }
}
