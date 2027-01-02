using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;
using NpgsqlTypes;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Domain;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class OrderTrackingRepository(Database database) : IOrderTrackingRepository
{
    private const string BaseSelect = @"
        SELECT
            ot.tracking_id,
            ot.order_code,
            ot.order_type,
            ot.custom_order_id,
            ot.production_job_id,
            ot.customer_name,
            ot.delivery_address,
            ot.item_summary,
            ot.quantity,
            ot.order_date,
            ot.current_stage,
            ot.current_location,
            pj.current_stage AS linked_production_stage,
            ot.agreed_price,
            ot.advance_paid,
            ot.total_paid,
            ot.cancelled_at,
            ot.cancellation_reason,
            ot.refund_amount,
            ot.deduction_amount
        FROM public.order_tracking ot
        LEFT JOIN public.production_jobs pj ON pj.job_id = ot.production_job_id";

    public async Task<IReadOnlyDictionary<string, int>> GetCustomStageCountsAsync(CancellationToken ct)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(@"
            SELECT current_stage, COUNT(*)::int
            FROM public.order_tracking
            WHERE order_type = 'CUSTOM'
            GROUP BY current_stage;", conn);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            counts[reader.GetString(0)] = reader.GetInt32(1);
        }

        return counts;
    }

    public async Task<IReadOnlyList<TrackedOrderDto>> GetCustomOrdersAsync(
        string? stage,
        bool handedOverOrHistoryOnly,
        string? search,
        CancellationToken ct)
    {
        var list = new List<TrackedOrderDto>();
        await using var conn = await database.OpenAsync(ct);

        var sql = BaseSelect + @"
        WHERE ot.order_type = 'CUSTOM'
          AND (
              (@HistoryOnly = TRUE AND ot.current_stage IN ('SPRAY_FINISHING', 'READY_FOR_DELIVERY', 'DELIVERED', 'CANCELLED'))
              OR (@HistoryOnly = FALSE AND @Stage IS NOT NULL AND ot.current_stage = @Stage)
              OR (@HistoryOnly = FALSE AND @Stage IS NULL AND ot.current_stage IN ('AWAITING_RAW_FURNITURE', 'CARPENTRY'))
          )
          AND (
              @Search IS NULL
              OR ot.order_code ILIKE @Search
              OR ot.customer_name ILIKE @Search
              OR ot.item_summary ILIKE @Search
              OR ot.delivery_address ILIKE @Search
          )
        ORDER BY ot.order_date DESC, ot.tracking_id DESC;";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add(new NpgsqlParameter("Stage", NpgsqlDbType.Text) { Value = (object?)stage ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("HistoryOnly", NpgsqlDbType.Boolean) { Value = handedOverOrHistoryOnly });
        cmd.Parameters.Add(new NpgsqlParameter("Search", NpgsqlDbType.Text) { Value = string.IsNullOrWhiteSpace(search) ? DBNull.Value : $"%{search}%" });

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(MapOrder(reader));
        }

        return list;
    }

    public async Task<TrackedOrderDto?> GetCustomOrderByIdAsync(int trackingId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            BaseSelect + " WHERE ot.tracking_id = @Id AND ot.order_type = 'CUSTOM';", conn);
        cmd.Parameters.AddWithValue("Id", trackingId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapOrder(reader) : null;
    }

    public async Task<IReadOnlyList<TrackingHistoryEntryDto>> GetHistoryAsync(int trackingId, CancellationToken ct)
    {
        var list = new List<TrackingHistoryEntryDto>();
        await using var conn = await database.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(@"
            SELECT
                h.history_id,
                h.event_type,
                h.from_stage,
                h.to_stage,
                h.location,
                h.note,
                h.changed_by,
                u.full_name,
                h.changed_at
            FROM public.order_tracking_history h
            LEFT JOIN public.users u ON u.user_id = h.changed_by
            WHERE h.tracking_id = @Id
            ORDER BY h.changed_at DESC, h.history_id DESC;", conn);
        cmd.Parameters.AddWithValue("Id", trackingId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new TrackingHistoryEntryDto(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetFieldValue<DateTimeOffset>(8)
            ));
        }

        return list;
    }

    public async Task<TrackedOrderDto> UpdateStageAsync(
        int trackingId,
        string fromStage,
        string nextStage,
        string location,
        string? linkedProductionStage,
        string? customOrderStatus,
        string? note,
        int actorUserId,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorUserId, ct);

            int? productionJobId = null;
            int? customOrderId = null;

            await using (var updateCmd = new NpgsqlCommand(@"
                UPDATE public.order_tracking
                SET current_stage = @NextStage,
                    current_location = @Location,
                    updated_at = CURRENT_TIMESTAMP
                WHERE tracking_id = @Id AND order_type = 'CUSTOM'
                RETURNING production_job_id, custom_order_id;", conn, tx))
            {
                updateCmd.Parameters.AddWithValue("Id", trackingId);
                updateCmd.Parameters.AddWithValue("NextStage", nextStage);
                updateCmd.Parameters.AddWithValue("Location", location);

                await using var r = await updateCmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    productionJobId = r.IsDBNull(0) ? null : r.GetInt32(0);
                    customOrderId = r.IsDBNull(1) ? null : r.GetInt32(1);
                }
            }

            if (productionJobId.HasValue && !string.IsNullOrEmpty(linkedProductionStage))
            {
                await using var jobCmd = new NpgsqlCommand(@"
                    UPDATE public.production_jobs
                    SET current_stage = @JobStage
                    WHERE job_id = @JobId;", conn, tx);
                jobCmd.Parameters.AddWithValue("JobId", productionJobId.Value);
                jobCmd.Parameters.AddWithValue("JobStage", linkedProductionStage);
                await jobCmd.ExecuteNonQueryAsync(ct);
            }

            if (customOrderId.HasValue && !string.IsNullOrEmpty(customOrderStatus))
            {
                await using var coCmd = new NpgsqlCommand(@"
                    UPDATE public.custom_orders
                    SET order_status = @Status
                    WHERE order_id = @OrderId;", conn, tx);
                coCmd.Parameters.AddWithValue("OrderId", customOrderId.Value);
                coCmd.Parameters.AddWithValue("Status", customOrderStatus);
                await coCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var histCmd = new NpgsqlCommand(@"
                INSERT INTO public.order_tracking_history (
                    tracking_id, event_type, from_stage, to_stage, location, note, changed_by
                ) VALUES (
                    @Id, 'STAGE_UPDATE', @FromStage, @NextStage, @Location, @Note, @Actor
                );", conn, tx))
            {
                histCmd.Parameters.AddWithValue("Id", trackingId);
                histCmd.Parameters.AddWithValue("FromStage", fromStage);
                histCmd.Parameters.AddWithValue("NextStage", nextStage);
                histCmd.Parameters.AddWithValue("Location", location);
                histCmd.Parameters.Add(new NpgsqlParameter("Note", NpgsqlDbType.Text) { Value = (object?)note ?? DBNull.Value });
                histCmd.Parameters.AddWithValue("Actor", actorUserId);
                await histCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return (await GetCustomOrderByIdAsync(trackingId, ct))!;
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<TrackedOrderDto> EditOrderAsync(
        int trackingId,
        string customerName,
        string deliveryAddress,
        decimal? agreedPrice,
        int actorUserId,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorUserId, ct);

            string currentStage = "";
            string currentLocation = "";
            int? customOrderId = null;

            await using (var updateCmd = new NpgsqlCommand(@"
                UPDATE public.order_tracking
                SET customer_name = @CustomerName,
                    delivery_address = @DeliveryAddress,
                    agreed_price = COALESCE(@AgreedPrice, agreed_price),
                    updated_at = CURRENT_TIMESTAMP
                WHERE tracking_id = @Id AND order_type = 'CUSTOM'
                RETURNING current_stage, current_location, custom_order_id;", conn, tx))
            {
                updateCmd.Parameters.AddWithValue("Id", trackingId);
                updateCmd.Parameters.AddWithValue("CustomerName", customerName);
                updateCmd.Parameters.AddWithValue("DeliveryAddress", deliveryAddress);
                updateCmd.Parameters.Add(new NpgsqlParameter("AgreedPrice", NpgsqlDbType.Numeric) { Value = (object?)agreedPrice ?? DBNull.Value });

                await using var r = await updateCmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    currentStage = r.GetString(0);
                    currentLocation = r.GetString(1);
                    customOrderId = r.IsDBNull(2) ? null : r.GetInt32(2);
                }
            }

            if (customOrderId.HasValue && agreedPrice.HasValue)
            {
                await using var coCmd = new NpgsqlCommand(@"
                    UPDATE public.custom_orders
                    SET agreed_price = @AgreedPrice
                    WHERE order_id = @OrderId;", conn, tx);
                coCmd.Parameters.AddWithValue("OrderId", customOrderId.Value);
                coCmd.Parameters.AddWithValue("AgreedPrice", agreedPrice.Value);
                await coCmd.ExecuteNonQueryAsync(ct);
            }

            var editNote = agreedPrice.HasValue
                ? $"Owner updated custom order details (customer, delivery address, agreed price: Rs. {agreedPrice.Value:N2})."
                : "Owner updated customer name and delivery address.";

            await using (var histCmd = new NpgsqlCommand(@"
                INSERT INTO public.order_tracking_history (
                    tracking_id, event_type, from_stage, to_stage, location, note, changed_by
                ) VALUES (
                    @Id, 'ORDER_EDITED', @Stage, @Stage, @Location, @Note, @Actor
                );", conn, tx))
            {
                histCmd.Parameters.AddWithValue("Id", trackingId);
                histCmd.Parameters.AddWithValue("Stage", currentStage);
                histCmd.Parameters.AddWithValue("Location", currentLocation);
                histCmd.Parameters.AddWithValue("Note", editNote);
                histCmd.Parameters.AddWithValue("Actor", actorUserId);
                await histCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return (await GetCustomOrderByIdAsync(trackingId, ct))!;
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<TrackedOrderDto> CancelOrderAsync(
        int trackingId,
        string fromStage,
        decimal deductionAmount,
        decimal refundAmount,
        string reason,
        int actorUserId,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorUserId, ct);

            int? customOrderId = null;
            string currentLocation = TrackingLocations.Workshop;

            await using (var updateCmd = new NpgsqlCommand(@"
                UPDATE public.order_tracking
                SET current_stage = 'CANCELLED',
                    cancelled_at = CURRENT_TIMESTAMP,
                    cancelled_by = @Actor,
                    cancellation_reason = @Reason,
                    deduction_amount = @Deduction,
                    refund_amount = @Refund,
                    updated_at = CURRENT_TIMESTAMP
                WHERE tracking_id = @Id AND order_type = 'CUSTOM'
                RETURNING custom_order_id, current_location;", conn, tx))
            {
                updateCmd.Parameters.AddWithValue("Id", trackingId);
                updateCmd.Parameters.AddWithValue("Actor", actorUserId);
                updateCmd.Parameters.AddWithValue("Reason", reason);
                updateCmd.Parameters.AddWithValue("Deduction", deductionAmount);
                updateCmd.Parameters.AddWithValue("Refund", refundAmount);

                await using var r = await updateCmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    customOrderId = r.IsDBNull(0) ? null : r.GetInt32(0);
                    currentLocation = r.GetString(1);
                }
            }

            if (customOrderId.HasValue)
            {
                await using var coCmd = new NpgsqlCommand(@"
                    UPDATE public.custom_orders
                    SET order_status = 'CANCELLED'
                    WHERE order_id = @OrderId;", conn, tx);
                coCmd.Parameters.AddWithValue("OrderId", customOrderId.Value);
                await coCmd.ExecuteNonQueryAsync(ct);
            }

            var histNote = $"{reason} (Deduction: Rs. {deductionAmount:N2}, Refund: Rs. {refundAmount:N2})";
            await using (var histCmd = new NpgsqlCommand(@"
                INSERT INTO public.order_tracking_history (
                    tracking_id, event_type, from_stage, to_stage, location, note, changed_by
                ) VALUES (
                    @Id, 'CANCELLED', @FromStage, 'CANCELLED', @Location, @Note, @Actor
                );", conn, tx))
            {
                histCmd.Parameters.AddWithValue("Id", trackingId);
                histCmd.Parameters.AddWithValue("FromStage", fromStage);
                histCmd.Parameters.AddWithValue("Location", currentLocation);
                histCmd.Parameters.AddWithValue("Note", histNote);
                histCmd.Parameters.AddWithValue("Actor", actorUserId);
                await histCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return (await GetCustomOrderByIdAsync(trackingId, ct))!;
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    private static TrackedOrderDto MapOrder(NpgsqlDataReader r)
    {
        var currentStage = r.GetString(10);
        var agreedPrice = r.GetDecimal(13);
        var advancePaid = r.GetDecimal(14);
        var totalPaid = r.GetDecimal(15);
        var remaining = Math.Max(0m, agreedPrice - totalPaid);
        var paymentStatus = remaining <= 0m ? "PAID" : (totalPaid > 0m ? "PARTIAL" : "UNPAID");
        var isEditable = TrackingStages.IsMember3ActiveStage(currentStage);

        return new TrackedOrderDto(
            TrackingId: r.GetInt32(0),
            OrderCode: r.GetString(1),
            OrderType: r.GetString(2),
            CustomOrderId: r.IsDBNull(3) ? null : r.GetInt32(3),
            ProductionJobId: r.IsDBNull(4) ? null : r.GetInt32(4),
            CustomerName: r.GetString(5),
            DeliveryAddress: r.GetString(6),
            ItemSummary: r.GetString(7),
            Quantity: r.GetInt32(8),
            OrderDate: r.GetFieldValue<DateTimeOffset>(9),
            CurrentStage: currentStage,
            CurrentLocation: r.GetString(11),
            LinkedProductionStage: r.IsDBNull(12) ? null : r.GetString(12),
            AgreedPrice: agreedPrice,
            AdvancePaid: advancePaid,
            TotalPaid: totalPaid,
            RemainingBalance: remaining,
            PaymentStatus: paymentStatus,
            IsMember3Editable: isEditable,
            CanCancel: TrackingCancellationPolicy.IsOrderEligible(currentStage),
            CancelledAt: r.IsDBNull(16) ? null : r.GetFieldValue<DateTimeOffset>(16),
            CancellationReason: r.IsDBNull(17) ? null : r.GetString(17),
            RefundAmount: r.IsDBNull(18) ? null : r.GetDecimal(18),
            DeductionAmount: r.IsDBNull(19) ? null : r.GetDecimal(19)
        );
    }
}
