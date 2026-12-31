using System.Data;
using Npgsql;
using NpgsqlTypes;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class CustomOrderPaymentRepository(Database database) : ICustomOrderPaymentRepository
{
    private const string ReceiptSelectSql = """
        SELECT
            d.deposit_id,
            COALESCE(d.receipt_number, 'RCP-' || d.deposit_id::text) AS receipt_number,
            COALESCE(co.order_id, 0) AS order_id,
            COALESCE(co.order_number, si.invoice_number, ia.retail_order_number, ia.agreement_number, 'ORD-' || d.deposit_id::text) AS order_number,
            COALESCE(co.quotation_id, ia.quotation_id, 0) AS quotation_id,
            COALESCE(q.quotation_number, co.order_number, si.invoice_number, ia.agreement_number) AS quotation_number,
            c.full_name AS customer_name,
            c.phone_number AS customer_phone,
            c.whatsapp_number AS customer_whatsapp,
            COALESCE(co.agreed_price, ia.final_installment_total, d.deposit_amount) AS final_order_total,
            d.deposit_amount,
            COALESCE(ia.remaining_balance, co.remaining_balance, 0.00) AS remaining_balance,
            d.payment_method,
            d.payment_type,
            d.payment_status,
            COALESCE(co.order_status, si.invoice_status, ia.agreement_status, 'CONFIRMED') AS order_status,
            d.reference_number,
            d.payment_date,
            d.received_by,
            COALESCE(NULLIF(BTRIM(d.recorded_by_name), ''), u.full_name, 'Staff') AS recorded_by_name,
            d.proof_file_name,
            d.proof_storage_key,
            pj.job_id,
            pj.job_ticket_no,
            pj.current_stage,
            d.whatsapp_status,
            d.whatsapp_share_url,
            COALESCE(co.payment_plan, CASE WHEN d.agreement_id IS NOT NULL THEN 'INSTALLMENTS' ELSE 'FULL' END) AS payment_plan
        FROM public.order_deposits d
        LEFT JOIN public.custom_orders co ON co.order_id = d.order_id
        LEFT JOIN public.installment_agreements ia ON ia.agreement_id = d.agreement_id
        LEFT JOIN public.showroom_invoices si ON si.invoice_id = ia.retail_invoice_id
        JOIN public.customers c ON c.customer_id = COALESCE(co.customer_id, ia.customer_id)
        LEFT JOIN public.custom_quotations q ON q.quotation_id = COALESCE(co.quotation_id, ia.quotation_id)
        LEFT JOIN public.users u ON u.user_id = d.received_by
        LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
        """;

    public async Task<CustomOrderPaymentResult<CustomOrderPaymentReceiptDto>> ConfirmFullPaymentAsync(
        int actorId,
        string actorName,
        RecordFullPaymentCommand command,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            await using var cmd = new NpgsqlCommand("public.sp_confirm_quotation_full_payment", conn, tx)
            {
                CommandType = CommandType.StoredProcedure
            };

            cmd.Parameters.Add("p_quotation_id", NpgsqlDbType.Integer).Value = command.QuotationId;
            cmd.Parameters.Add("p_amount_paid", NpgsqlDbType.Numeric).Value = command.AmountPaid;
            cmd.Parameters.Add("p_payment_method", NpgsqlDbType.Varchar).Value = command.PaymentMethod;
            cmd.Parameters.Add("p_reference_number", NpgsqlDbType.Varchar).Value = (object?)command.ReferenceNumber ?? DBNull.Value;
            cmd.Parameters.Add("p_idempotency_key", NpgsqlDbType.Varchar).Value = (object?)command.IdempotencyKey ?? DBNull.Value;
            cmd.Parameters.Add("p_actor_id", NpgsqlDbType.Integer).Value = actorId;
            cmd.Parameters.Add("p_actor_name", NpgsqlDbType.Varchar).Value = actorName;
            cmd.Parameters.Add("p_proof_file_name", NpgsqlDbType.Varchar).Value = (object?)command.ProofFileName ?? DBNull.Value;
            cmd.Parameters.Add("p_proof_content_type", NpgsqlDbType.Varchar).Value = (object?)command.ProofContentType ?? DBNull.Value;
            cmd.Parameters.Add("p_proof_storage_key", NpgsqlDbType.Varchar).Value = (object?)command.ProofStorageKey ?? DBNull.Value;

            var outOrderId = cmd.Parameters.Add(new NpgsqlParameter("p_order_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_order_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            var outDepositId = cmd.Parameters.Add(new NpgsqlParameter("p_deposit_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_receipt_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_job_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_job_ticket_no", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            var outWasDuplicate = cmd.Parameters.Add(new NpgsqlParameter("p_was_duplicate", NpgsqlDbType.Boolean) { Direction = ParameterDirection.Output });

            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);

            var depositId = Convert.ToInt32(outDepositId.Value);
            var wasDuplicate = outWasDuplicate.Value is bool b && b;

            var loaded = await GetByDepositIdAsync(depositId, ct);
            if (loaded is null)
            {
                return new(
                    Error: CustomOrderPaymentError.NotFound,
                    ErrorCode: "RECEIPT_NOT_FOUND",
                    Message: "Payment was recorded but receipt could not be reloaded.");
            }

            return new(loaded with { WasDuplicate = wasDuplicate });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            var msg = ex.MessageText ?? "Payment validation failed.";
            var code = msg.Contains(':') ? msg[..msg.IndexOf(':')].Trim() : "PAYMENT_ERROR";
            var cleanMsg = msg.Contains(':') ? msg[(msg.IndexOf(':') + 1)..].Trim() : msg;
            var errType = code switch
            {
                "QUOTATION_NOT_FOUND" => CustomOrderPaymentError.NotFound,
                "QUOTATION_NOT_AGREED" => CustomOrderPaymentError.Conflict,
                _ => CustomOrderPaymentError.Validation
            };
            return new(Error: errType, ErrorCode: code, Message: cleanMsg);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            var existing = await GetByQuotationIdAsync(command.QuotationId, ct);
            if (existing is not null)
                return new(existing with { WasDuplicate = true });
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "DUPLICATE_PAYMENT", Message: "This payment has already been recorded.");
        }
    }

    public async Task<CustomOrderPaymentReceiptDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = ReceiptSelectSql + """

            WHERE co.quotation_id = @quotationId
            ORDER BY d.deposit_id DESC
            LIMIT 1;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("quotationId", NpgsqlDbType.Integer).Value = quotationId;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapReceipt(reader) : null;
    }

    public async Task<CustomOrderPaymentReceiptDto?> GetByDepositIdAsync(int depositId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = ReceiptSelectSql + "\nWHERE d.deposit_id = @depositId;";
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("depositId", NpgsqlDbType.Integer).Value = depositId;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapReceipt(reader) : null;
    }

    public async Task<ProofFileRecord?> GetProofMetadataAsync(int depositId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = """
            SELECT deposit_id, proof_file_name, proof_content_type, proof_storage_key
            FROM public.order_deposits
            WHERE deposit_id = @depositId;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("depositId", NpgsqlDbType.Integer).Value = depositId;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new ProofFileRecord(
            reader.GetInt32(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3));
    }

    public async Task UpdateWhatsAppBridgeAsync(int depositId, string status, string? shareUrl, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = """
            UPDATE public.order_deposits
            SET whatsapp_status = @status,
                whatsapp_share_url = @url
            WHERE deposit_id = @depositId;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("status", NpgsqlDbType.Varchar).Value = status;
        cmd.Parameters.Add("url", NpgsqlDbType.Text).Value = (object?)shareUrl ?? DBNull.Value;
        cmd.Parameters.Add("depositId", NpgsqlDbType.Integer).Value = depositId;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static CustomOrderPaymentReceiptDto MapReceipt(NpgsqlDataReader r)
    {
        var depositId = r.GetInt32(0);
        var proofKey = r.IsDBNull(21) ? null : r.GetString(21);
        var hasProof = !string.IsNullOrWhiteSpace(proofKey);
        return new CustomOrderPaymentReceiptDto(
            DepositId: depositId,
            ReceiptNumber: r.GetString(1),
            OrderId: r.GetInt32(2),
            OrderNumber: r.GetString(3),
            QuotationId: r.GetInt32(4),
            QuotationNumber: r.GetString(5),
            CustomerName: r.GetString(6),
            CustomerPhone: r.IsDBNull(7) ? null : r.GetString(7),
            CustomerWhatsapp: r.IsDBNull(8) ? null : r.GetString(8),
            FinalOrderTotal: r.GetDecimal(9),
            AmountPaid: r.GetDecimal(10),
            RemainingBalance: r.GetDecimal(11),
            PaymentMethod: r.GetString(12),
            PaymentType: r.GetString(13),
            PaymentStatus: r.GetString(14),
            OrderStatus: r.GetString(15),
            ReferenceNumber: r.IsDBNull(16) ? null : r.GetString(16),
            PaymentDate: r.GetFieldValue<DateTimeOffset>(17),
            RecordedByUserId: r.IsDBNull(18) ? null : r.GetInt32(18),
            RecordedByName: r.GetString(19),
            HasProofImage: hasProof,
            ProofFileName: r.IsDBNull(20) ? null : r.GetString(20),
            ProofUrl: hasProof ? $"/api/custom-orders/receipts/{depositId}/proof" : null,
            LinkedJobId: r.IsDBNull(22) ? null : r.GetInt32(22),
            LinkedJobTicketNo: r.IsDBNull(23) ? null : r.GetString(23),
            LinkedJobStage: r.IsDBNull(24) ? null : r.GetString(24),
            WhatsappStatus: r.GetString(25),
            WhatsappShareUrl: r.IsDBNull(26) ? null : r.GetString(26),
            WhatsappNotice: null,
            WasDuplicate: false,
            PaymentPlan: r.IsDBNull(27) ? null : r.GetString(27));
    }
}
