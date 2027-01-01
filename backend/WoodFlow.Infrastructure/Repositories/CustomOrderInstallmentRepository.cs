using System.Data;
using Npgsql;
using NpgsqlTypes;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class CustomOrderInstallmentRepository(
    Database database,
    ICustomOrderPaymentRepository paymentRepository) : IInstallmentRepository
{
    public async Task<InstallmentPolicyDto> GetPolicyAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = """
            SELECT default_charge_type, default_charge_value,
                   default_completion_discount_percent, min_initial_payment_percent, updated_at
            FROM public.installment_policy_settings
            WHERE settings_id = 1;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return new InstallmentPolicyDto("PERCENT", 5.00m, 3.00m, 50.00m, DateTimeOffset.UtcNow);

        return new InstallmentPolicyDto(
            reader.GetString(0),
            reader.GetDecimal(1),
            reader.GetDecimal(2),
            reader.GetDecimal(3),
            reader.GetFieldValue<DateTimeOffset>(4));
    }

    public async Task<InstallmentPolicyDto> UpdatePolicyAsync(
        int actorId,
        UpdateInstallmentPolicyCommand command,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

        const string sql = """
            UPDATE public.installment_policy_settings
            SET default_charge_type = @chargeType,
                default_charge_value = @chargeValue,
                default_completion_discount_percent = @discountPct,
                min_initial_payment_percent = @minInitPct,
                updated_by = @actorId,
                updated_at = CURRENT_TIMESTAMP
            WHERE settings_id = 1
            RETURNING default_charge_type, default_charge_value,
                      default_completion_discount_percent, min_initial_payment_percent, updated_at;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.Add("chargeType", NpgsqlDbType.Varchar).Value = command.DefaultChargeType;
        cmd.Parameters.Add("chargeValue", NpgsqlDbType.Numeric).Value = command.DefaultChargeValue;
        cmd.Parameters.Add("discountPct", NpgsqlDbType.Numeric).Value = command.DefaultCompletionDiscountPercent;
        cmd.Parameters.Add("minInitPct", NpgsqlDbType.Numeric).Value = command.MinInitialPaymentPercent;
        cmd.Parameters.Add("actorId", NpgsqlDbType.Integer).Value = actorId;

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var dto = new InstallmentPolicyDto(
            reader.GetString(0),
            reader.GetDecimal(1),
            reader.GetDecimal(2),
            reader.GetDecimal(3),
            reader.GetFieldValue<DateTimeOffset>(4));
        await reader.CloseAsync();
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> CreateCustomOrderAgreementAsync(
        int actorId,
        string actorName,
        CreateCustomOrderInstallmentCommand command,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            await using var cmd = new NpgsqlCommand("public.sp_create_custom_order_installment_agreement", conn, tx)
            {
                CommandType = CommandType.StoredProcedure
            };

            cmd.Parameters.Add("p_quotation_id", NpgsqlDbType.Integer).Value = command.QuotationId;
            cmd.Parameters.Add("p_is_trusted_customer", NpgsqlDbType.Boolean).Value = command.IsTrustedCustomer;
            cmd.Parameters.Add("p_guarantor_name", NpgsqlDbType.Varchar).Value = command.GuarantorName;
            cmd.Parameters.Add("p_guarantor_phone", NpgsqlDbType.Varchar).Value = command.GuarantorPhone;
            cmd.Parameters.Add("p_guarantor_nic", NpgsqlDbType.Varchar).Value = command.GuarantorNic;
            cmd.Parameters.Add("p_guarantor_address", NpgsqlDbType.Text).Value = command.GuarantorAddress;
            cmd.Parameters.Add("p_guarantee_notes", NpgsqlDbType.Text).Value = (object?)command.GuaranteeNotes ?? DBNull.Value;
            cmd.Parameters.Add("p_guarantee_file_name", NpgsqlDbType.Varchar).Value = (object?)command.GuaranteeFileName ?? DBNull.Value;
            cmd.Parameters.Add("p_guarantee_content_type", NpgsqlDbType.Varchar).Value = (object?)command.GuaranteeContentType ?? DBNull.Value;
            cmd.Parameters.Add("p_guarantee_storage_key", NpgsqlDbType.Varchar).Value = (object?)command.GuaranteeStorageKey ?? DBNull.Value;
            cmd.Parameters.Add("p_collection_option", NpgsqlDbType.Varchar).Value = command.CollectionOption;
            cmd.Parameters.Add("p_installment_count", NpgsqlDbType.Integer).Value = command.InstallmentCount;
            cmd.Parameters.Add("p_charge_type", NpgsqlDbType.Varchar).Value = command.ChargeType;
            cmd.Parameters.Add("p_charge_value", NpgsqlDbType.Numeric).Value = command.ChargeValue;
            cmd.Parameters.Add("p_completion_discount_percent", NpgsqlDbType.Numeric).Value = (object?)command.CompletionDiscountPercent ?? DBNull.Value;
            cmd.Parameters.Add("p_due_dates", NpgsqlDbType.Array | NpgsqlDbType.Date).Value = command.DueDates.ToArray();
            cmd.Parameters.Add("p_initial_payment_amount", NpgsqlDbType.Numeric).Value = command.InitialPaymentAmount;
            cmd.Parameters.Add("p_payment_method", NpgsqlDbType.Varchar).Value = command.PaymentMethod;
            cmd.Parameters.Add("p_reference_number", NpgsqlDbType.Varchar).Value = (object?)command.ReferenceNumber ?? DBNull.Value;
            cmd.Parameters.Add("p_idempotency_key", NpgsqlDbType.Varchar).Value = (object?)command.IdempotencyKey ?? DBNull.Value;
            cmd.Parameters.Add("p_actor_id", NpgsqlDbType.Integer).Value = actorId;
            cmd.Parameters.Add("p_actor_name", NpgsqlDbType.Varchar).Value = actorName;
            cmd.Parameters.Add("p_proof_file_name", NpgsqlDbType.Varchar).Value = (object?)command.ProofFileName ?? DBNull.Value;
            cmd.Parameters.Add("p_proof_content_type", NpgsqlDbType.Varchar).Value = (object?)command.ProofContentType ?? DBNull.Value;
            cmd.Parameters.Add("p_proof_storage_key", NpgsqlDbType.Varchar).Value = (object?)command.ProofStorageKey ?? DBNull.Value;

            var outAgreementId = cmd.Parameters.Add(new NpgsqlParameter("p_agreement_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_agreement_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_order_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_order_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            var outDepositId = cmd.Parameters.Add(new NpgsqlParameter("p_deposit_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_receipt_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_job_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_job_ticket_no", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            var outWasDuplicate = cmd.Parameters.Add(new NpgsqlParameter("p_was_duplicate", NpgsqlDbType.Boolean) { Direction = ParameterDirection.Output });

            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);

            var agreementId = Convert.ToInt32(outAgreementId.Value);
            var depositId = Convert.ToInt32(outDepositId.Value);
            var wasDuplicate = outWasDuplicate.Value is bool b && b;

            var agreement = await GetByAgreementIdAsync(agreementId, ct);
            var receipt = await paymentRepository.GetByDepositIdAsync(depositId, ct);
            if (agreement is null || receipt is null)
                return new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "AGREEMENT_LOAD_FAILED", Message: "Installment agreement was saved but could not be reloaded.");

            return new(new InstallmentPaymentConfirmationDto(
                receipt with { WasDuplicate = wasDuplicate },
                agreement,
                0m,
                wasDuplicate));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            return MapPostgresRaise(ex);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            var existing = await GetByQuotationIdAsync(command.QuotationId, ct);
            if (existing is not null && existing.Payments.Count > 0)
            {
                return new(new InstallmentPaymentConfirmationDto(
                    existing.Payments[0] with { WasDuplicate = true },
                    existing,
                    0m,
                    WasDuplicate: true));
            }
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "DUPLICATE_AGREEMENT", Message: "This installment agreement has already been recorded.");
        }
    }

    public async Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> RecordInstallmentPaymentAsync(
        int actorId,
        string actorName,
        RecordInstallmentPaymentCommand command,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            await using var cmd = new NpgsqlCommand("public.sp_record_universal_installment_payment", conn, tx)
            {
                CommandType = CommandType.StoredProcedure
            };

            cmd.Parameters.Add("p_agreement_id", NpgsqlDbType.Integer).Value = command.AgreementId;
            cmd.Parameters.Add("p_amount_paid", NpgsqlDbType.Numeric).Value = command.AmountPaid;
            cmd.Parameters.Add("p_payment_method", NpgsqlDbType.Varchar).Value = command.PaymentMethod;
            cmd.Parameters.Add("p_reference_number", NpgsqlDbType.Varchar).Value = (object?)command.ReferenceNumber ?? DBNull.Value;
            cmd.Parameters.Add("p_idempotency_key", NpgsqlDbType.Varchar).Value = (object?)command.IdempotencyKey ?? DBNull.Value;
            cmd.Parameters.Add("p_actor_id", NpgsqlDbType.Integer).Value = actorId;
            cmd.Parameters.Add("p_actor_name", NpgsqlDbType.Varchar).Value = actorName;
            cmd.Parameters.Add("p_proof_file_name", NpgsqlDbType.Varchar).Value = (object?)command.ProofFileName ?? DBNull.Value;
            cmd.Parameters.Add("p_proof_content_type", NpgsqlDbType.Varchar).Value = (object?)command.ProofContentType ?? DBNull.Value;
            cmd.Parameters.Add("p_proof_storage_key", NpgsqlDbType.Varchar).Value = (object?)command.ProofStorageKey ?? DBNull.Value;

            var outDepositId = cmd.Parameters.Add(new NpgsqlParameter("p_deposit_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_receipt_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_remaining_balance", NpgsqlDbType.Numeric) { Direction = ParameterDirection.Output });
            var outDiscount = cmd.Parameters.Add(new NpgsqlParameter("p_discount_applied", NpgsqlDbType.Numeric) { Direction = ParameterDirection.Output });
            var outWasDuplicate = cmd.Parameters.Add(new NpgsqlParameter("p_was_duplicate", NpgsqlDbType.Boolean) { Direction = ParameterDirection.Output });

            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);

            var depositId = Convert.ToInt32(outDepositId.Value);
            var discountApplied = outDiscount.Value is decimal d ? d : Convert.ToDecimal(outDiscount.Value ?? 0m);
            var wasDuplicate = outWasDuplicate.Value is bool b && b;

            var agreement = await GetByAgreementIdAsync(command.AgreementId, ct);
            var receipt = await paymentRepository.GetByDepositIdAsync(depositId, ct);
            if (agreement is null || receipt is null)
                return new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "RECEIPT_LOAD_FAILED", Message: "Installment payment was saved but could not be reloaded.");

            return new(new InstallmentPaymentConfirmationDto(
                receipt with { WasDuplicate = wasDuplicate },
                agreement,
                discountApplied,
                wasDuplicate));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            return MapPostgresRaise(ex);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "DUPLICATE_PAYMENT", Message: "This installment payment has already been recorded.");
        }
    }

    public Task<InstallmentAgreementDetailsDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct) =>
        LoadAgreementAsync("WHERE ia.quotation_id = @id", quotationId, ct);

    public Task<InstallmentAgreementDetailsDto?> GetByAgreementIdAsync(int agreementId, CancellationToken ct) =>
        LoadAgreementAsync("WHERE ia.agreement_id = @id", agreementId, ct);

    public async Task<GuaranteeDocumentRecord?> GetGuaranteeDocumentAsync(int agreementId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = """
            SELECT agreement_id, guarantee_file_name, guarantee_content_type, guarantee_storage_key
            FROM public.installment_agreements
            WHERE agreement_id = @id;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("id", NpgsqlDbType.Integer).Value = agreementId;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new GuaranteeDocumentRecord(
            reader.GetInt32(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3));
    }

    public async Task<UniversalInstallmentWorkspaceDto> GetUniversalWorkspaceAsync(
        bool includeCustom,
        bool includeRetail,
        string? sourceType,
        string? status,
        int? planCount,
        string? search,
        CancellationToken ct)
    {
        if (!includeCustom && !includeRetail)
        {
            return new UniversalInstallmentWorkspaceDto(
                new UniversalInstallmentSummaryDto(0, 0, 0m, 0, 0m, 0, 0m, 0, 0),
                Array.Empty<UniversalInstallmentCardDto>());
        }

        await using var conn = await database.OpenAsync(ct);

        // Enforce 6-month retention policy for completed & cancelled installment agreements
        await using (var purgeCmd = new NpgsqlCommand("CALL public.sp_purge_expired_installment_agreements();", conn))
            await purgeCmd.ExecuteNonQueryAsync(ct);

        var allowedSources = new List<string>();
        if (includeCustom) allowedSources.Add("CUSTOM_ORDER");
        if (includeRetail) allowedSources.Add("RETAIL_ORDER");

        // 1. Live summary counts across all authorized agreements (independent of active UI filter)
        const string summarySql = """
            SELECT
                COUNT(*) FILTER (WHERE agreement_status <> 'CANCELLED')::INT AS total_agreements,
                COUNT(*) FILTER (WHERE display_status = 'ONGOING')::INT AS ongoing_agreements,
                COALESCE(SUM(CASE WHEN agreement_status = 'ACTIVE' THEN remaining_balance ELSE 0 END), 0.00) AS total_outstanding,
                COALESCE(SUM(CASE WHEN agreement_status = 'ACTIVE' THEN due_today_count ELSE 0 END), 0)::INT AS due_today_count,
                COALESCE(SUM(CASE WHEN agreement_status = 'ACTIVE' THEN due_today_amount ELSE 0 END), 0.00) AS due_today_amount,
                COUNT(*) FILTER (WHERE display_status = 'OVERDUE')::INT AS overdue_agreements,
                COALESCE(SUM(CASE WHEN agreement_status = 'ACTIVE' THEN overdue_amount ELSE 0 END), 0.00) AS overdue_amount,
                COUNT(*) FILTER (WHERE display_status = 'COMPLETED')::INT AS completed_agreements,
                COUNT(*) FILTER (WHERE display_status = 'CANCELLED')::INT AS cancelled_agreements,
                COUNT(*) FILTER (WHERE source_type = 'CUSTOM_ORDER' AND display_status = 'ONGOING')::INT AS ongoing_custom,
                COUNT(*) FILTER (WHERE source_type = 'RETAIL_ORDER' AND display_status = 'ONGOING')::INT AS ongoing_retail,
                COUNT(*) FILTER (WHERE source_type = 'CUSTOM_ORDER' AND display_status = 'OVERDUE')::INT AS overdue_custom,
                COUNT(*) FILTER (WHERE source_type = 'RETAIL_ORDER' AND display_status = 'OVERDUE')::INT AS overdue_retail,
                COUNT(*) FILTER (WHERE source_type = 'CUSTOM_ORDER' AND display_status = 'CANCELLED')::INT AS cancelled_custom,
                COUNT(*) FILTER (WHERE source_type = 'RETAIL_ORDER' AND display_status = 'CANCELLED')::INT AS cancelled_retail
            FROM public.vw_universal_installment_agreements
            WHERE source_type = ANY(@allowedSources);
            """;

        UniversalInstallmentSummaryDto summary;
        await using (var cmd = new NpgsqlCommand(summarySql, conn))
        {
            cmd.Parameters.Add("allowedSources", NpgsqlDbType.Array | NpgsqlDbType.Varchar).Value = allowedSources.ToArray();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            summary = new UniversalInstallmentSummaryDto(
                TotalAgreements: r.GetInt32(0),
                OngoingAgreements: r.GetInt32(1),
                TotalOutstandingBalance: r.GetDecimal(2),
                DueTodayCount: r.GetInt32(3),
                DueTodayAmount: r.GetDecimal(4),
                OverdueAgreements: r.GetInt32(5),
                OverdueAmount: r.GetDecimal(6),
                CompletedAgreements: r.GetInt32(7),
                CancelledAgreements: r.GetInt32(8),
                OngoingCustomAgreements: r.GetInt32(9),
                OngoingRetailAgreements: r.GetInt32(10),
                OverdueCustomAgreements: r.GetInt32(11),
                OverdueRetailAgreements: r.GetInt32(12),
                CancelledCustomAgreements: r.GetInt32(13),
                CancelledRetailAgreements: r.GetInt32(14));
        }

        // 2. Filtered agreement cards
        var where = new List<string> { "v.source_type = ANY(@allowedSources)" };
        if (!string.IsNullOrWhiteSpace(sourceType) && !string.Equals(sourceType, "ALL", StringComparison.OrdinalIgnoreCase))
            where.Add("v.source_type = @sourceType");
        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(status, "DUE_TODAY", StringComparison.OrdinalIgnoreCase))
                where.Add("v.agreement_status = 'ACTIVE' AND v.due_today_count > 0");
            else if (string.Equals(status, "NON_CANCELLED", StringComparison.OrdinalIgnoreCase))
                where.Add("v.agreement_status <> 'CANCELLED'");
            else
                where.Add("v.display_status = @displayStatus");
        }
        if (planCount is 3 or 6)
            where.Add("v.installment_count = @planCount");
        if (!string.IsNullOrWhiteSpace(search))
        {
            where.Add("""
                (v.customer_name ILIKE @q
                 OR v.order_reference ILIKE @q
                 OR v.agreement_number ILIKE @q
                 OR EXISTS (
                     SELECT 1 FROM public.order_deposits d
                     WHERE d.agreement_id = v.agreement_id AND d.receipt_number ILIKE @q
                 ))
                """);
        }

        var listSql = $"""
            SELECT
                v.agreement_id, v.agreement_number, v.source_type,
                v.custom_order_id, v.quotation_id, v.retail_invoice_id,
                v.order_reference, v.customer_id, v.customer_name, v.customer_phone,
                v.collection_option, v.installment_count,
                v.final_installment_total, v.total_paid, v.remaining_balance,
                v.current_installment_number, v.next_due_date, v.next_due_amount,
                v.overdue_amount, v.overdue_count, v.due_today_count,
                v.agreement_status, v.display_status,
                v.delivery_eligible, v.delivery_confirmed, v.created_at
            FROM public.vw_universal_installment_agreements v
            WHERE {string.Join(" AND ", where)}
            ORDER BY
                CASE v.display_status
                    WHEN 'OVERDUE' THEN 1
                    WHEN 'ONGOING' THEN 2
                    WHEN 'COMPLETED' THEN 3
                    ELSE 4
                END,
                v.next_due_date ASC NULLS LAST,
                v.created_at DESC;
            """;

        var cards = new List<UniversalInstallmentCardDto>();
        await using (var cmd = new NpgsqlCommand(listSql, conn))
        {
            cmd.Parameters.Add("allowedSources", NpgsqlDbType.Array | NpgsqlDbType.Varchar).Value = allowedSources.ToArray();
            if (!string.IsNullOrWhiteSpace(sourceType) && !string.Equals(sourceType, "ALL", StringComparison.OrdinalIgnoreCase))
                cmd.Parameters.Add("sourceType", NpgsqlDbType.Varchar).Value = sourceType.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(status)
                && !string.Equals(status, "ALL", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(status, "DUE_TODAY", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(status, "NON_CANCELLED", StringComparison.OrdinalIgnoreCase))
                cmd.Parameters.Add("displayStatus", NpgsqlDbType.Varchar).Value = status.Trim().ToUpperInvariant();
            if (planCount is 3 or 6)
                cmd.Parameters.Add("planCount", NpgsqlDbType.Integer).Value = planCount.Value;
            if (!string.IsNullOrWhiteSpace(search))
                cmd.Parameters.Add("q", NpgsqlDbType.Text).Value = $"%{search.Trim()}%";

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var total = r.GetDecimal(12);
                var paid = r.GetDecimal(13);
                var rem = r.GetDecimal(14);
                var agStatus = r.GetString(21);
                var pct = agStatus == "COMPLETED" || rem <= 0m
                    ? 100m
                    : total > 0m ? Math.Min(100m, Math.Round((paid / total) * 100m, 1, MidpointRounding.AwayFromZero)) : 0m;

                cards.Add(new UniversalInstallmentCardDto(
                    AgreementId: r.GetInt32(0),
                    AgreementNumber: r.GetString(1),
                    SourceType: r.GetString(2),
                    CustomOrderId: r.IsDBNull(3) ? null : r.GetInt32(3),
                    QuotationId: r.IsDBNull(4) ? null : r.GetInt32(4),
                    RetailInvoiceId: r.IsDBNull(5) ? null : r.GetInt32(5),
                    OrderReference: r.GetString(6),
                    CustomerId: r.GetInt32(7),
                    CustomerName: r.GetString(8),
                    CustomerPhone: r.IsDBNull(9) ? null : r.GetString(9),
                    CollectionOption: r.GetString(10),
                    InstallmentCount: r.GetInt32(11),
                    FinalInstallmentTotal: total,
                    TotalPaid: paid,
                    RemainingBalance: rem,
                    CurrentInstallmentNumber: r.IsDBNull(15) ? null : r.GetInt32(15),
                    NextDueDate: r.IsDBNull(16) ? null : r.GetFieldValue<DateOnly>(16),
                    NextDueAmount: r.GetDecimal(17),
                    OverdueAmount: r.GetDecimal(18),
                    OverdueCount: r.GetInt32(19),
                    DueTodayCount: r.GetInt32(20),
                    AgreementStatus: agStatus,
                    DisplayStatus: r.GetString(22),
                    DeliveryEligible: r.GetBoolean(23),
                    DeliveryConfirmed: r.GetBoolean(24),
                    ProgressPercent: pct,
                    CreatedAt: r.GetFieldValue<DateTimeOffset>(25)));
            }
        }

        return new UniversalInstallmentWorkspaceDto(summary, cards);
    }

    public async Task<CustomOrderPaymentResult<InstallmentAgreementDetailsDto>> EditAgreementAsync(
        int agreementId,
        int actorId,
        bool isOwner,
        EditInstallmentAgreementCommand command,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            await using var cmd = new NpgsqlCommand("public.sp_edit_installment_agreement", conn, tx)
            {
                CommandType = CommandType.StoredProcedure
            };
            cmd.Parameters.Add("p_agreement_id", NpgsqlDbType.Integer).Value = agreementId;
            cmd.Parameters.Add("p_guarantor_name", NpgsqlDbType.Varchar).Value = (object?)command.GuarantorName ?? DBNull.Value;
            cmd.Parameters.Add("p_guarantor_phone", NpgsqlDbType.Varchar).Value = (object?)command.GuarantorPhone ?? DBNull.Value;
            cmd.Parameters.Add("p_guarantor_nic", NpgsqlDbType.Varchar).Value = (object?)command.GuarantorNic ?? DBNull.Value;
            cmd.Parameters.Add("p_guarantor_address", NpgsqlDbType.Text).Value = (object?)command.GuarantorAddress ?? DBNull.Value;
            cmd.Parameters.Add("p_guarantee_notes", NpgsqlDbType.Text).Value = (object?)command.GuaranteeNotes ?? DBNull.Value;
            cmd.Parameters.Add("p_collection_option", NpgsqlDbType.Varchar).Value = (object?)command.CollectionOption ?? DBNull.Value;
            cmd.Parameters.Add("p_charge_type", NpgsqlDbType.Varchar).Value = (object?)command.ChargeType ?? DBNull.Value;
            cmd.Parameters.Add("p_charge_value", NpgsqlDbType.Numeric).Value = (object?)command.ChargeValue ?? DBNull.Value;
            cmd.Parameters.Add("p_completion_discount_percent", NpgsqlDbType.Numeric).Value = (object?)command.CompletionDiscountPercent ?? DBNull.Value;
            cmd.Parameters.Add("p_future_due_dates", NpgsqlDbType.Array | NpgsqlDbType.Date).Value =
                command.FutureDueDates is { Count: > 0 } ? command.FutureDueDates.ToArray() : DBNull.Value;
            cmd.Parameters.Add("p_adjustment_reason", NpgsqlDbType.Text).Value = (object?)command.AdjustmentReason ?? DBNull.Value;
            cmd.Parameters.Add("p_is_owner", NpgsqlDbType.Boolean).Value = isOwner;
            cmd.Parameters.Add("p_actor_id", NpgsqlDbType.Integer).Value = actorId;

            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);

            var updated = await GetByAgreementIdAsync(agreementId, ct);
            return updated is not null
                ? new(updated)
                : new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "AGREEMENT_NOT_FOUND", Message: "Agreement not found after update.");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            return MapAgreementPostgresRaise(ex);
        }
    }

    public async Task<CustomOrderPaymentResult<InstallmentAgreementDetailsDto>> CancelAgreementAsync(
        int agreementId,
        int actorId,
        string actorName,
        string cancellationReason,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);
            await using var cmd = new NpgsqlCommand("public.sp_cancel_installment_agreement", conn, tx)
            {
                CommandType = CommandType.StoredProcedure
            };
            cmd.Parameters.Add("p_agreement_id", NpgsqlDbType.Integer).Value = agreementId;
            cmd.Parameters.Add("p_cancellation_reason", NpgsqlDbType.Text).Value = cancellationReason;
            cmd.Parameters.Add("p_actor_id", NpgsqlDbType.Integer).Value = actorId;
            cmd.Parameters.Add("p_actor_name", NpgsqlDbType.Varchar).Value = actorName;

            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);

            var updated = await GetByAgreementIdAsync(agreementId, ct);
            return updated is not null
                ? new(updated)
                : new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "AGREEMENT_NOT_FOUND", Message: "Agreement not found.");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            return MapAgreementPostgresRaise(ex);
        }
    }

    public async Task<CustomOrderPaymentResult<InstallmentAgreementDetailsDto>> ConfirmDeliveryAsync(
        int agreementId,
        int actorId,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);
            await using var cmd = new NpgsqlCommand("public.sp_confirm_installment_delivery", conn, tx)
            {
                CommandType = CommandType.StoredProcedure
            };
            cmd.Parameters.Add("p_agreement_id", NpgsqlDbType.Integer).Value = agreementId;
            cmd.Parameters.Add("p_actor_id", NpgsqlDbType.Integer).Value = actorId;

            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);

            var updated = await GetByAgreementIdAsync(agreementId, ct);
            return updated is not null
                ? new(updated)
                : new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "AGREEMENT_NOT_FOUND", Message: "Agreement not found.");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            return MapAgreementPostgresRaise(ex);
        }
    }

    public async Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> RegisterRetailAgreementAsync(
        int actorId,
        string actorName,
        RegisterRetailInstallmentCommand command,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);
            await using var cmd = new NpgsqlCommand("public.sp_register_retail_installment_agreement", conn, tx)
            {
                CommandType = CommandType.StoredProcedure
            };

            cmd.Parameters.Add("p_retail_invoice_id", NpgsqlDbType.Integer).Value = (object?)command.RetailInvoiceId ?? DBNull.Value;
            cmd.Parameters.Add("p_retail_order_number", NpgsqlDbType.Varchar).Value = (object?)command.RetailOrderNumber ?? DBNull.Value;
            cmd.Parameters.Add("p_customer_id", NpgsqlDbType.Integer).Value = command.CustomerId;
            cmd.Parameters.Add("p_original_bill_total", NpgsqlDbType.Numeric).Value = command.OriginalBillTotal;
            cmd.Parameters.Add("p_is_trusted_customer", NpgsqlDbType.Boolean).Value = command.IsTrustedCustomer;
            cmd.Parameters.Add("p_guarantor_name", NpgsqlDbType.Varchar).Value = command.GuarantorName;
            cmd.Parameters.Add("p_guarantor_phone", NpgsqlDbType.Varchar).Value = command.GuarantorPhone;
            cmd.Parameters.Add("p_guarantor_nic", NpgsqlDbType.Varchar).Value = command.GuarantorNic;
            cmd.Parameters.Add("p_guarantor_address", NpgsqlDbType.Text).Value = command.GuarantorAddress;
            cmd.Parameters.Add("p_guarantee_notes", NpgsqlDbType.Text).Value = (object?)command.GuaranteeNotes ?? DBNull.Value;
            cmd.Parameters.Add("p_collection_option", NpgsqlDbType.Varchar).Value = command.CollectionOption;
            cmd.Parameters.Add("p_installment_count", NpgsqlDbType.Integer).Value = command.InstallmentCount;
            cmd.Parameters.Add("p_charge_type", NpgsqlDbType.Varchar).Value = command.ChargeType;
            cmd.Parameters.Add("p_charge_value", NpgsqlDbType.Numeric).Value = command.ChargeValue;
            cmd.Parameters.Add("p_completion_discount_percent", NpgsqlDbType.Numeric).Value = (object?)command.CompletionDiscountPercent ?? DBNull.Value;
            cmd.Parameters.Add("p_due_dates", NpgsqlDbType.Array | NpgsqlDbType.Date).Value = command.DueDates.ToArray();
            cmd.Parameters.Add("p_initial_payment_amount", NpgsqlDbType.Numeric).Value = command.InitialPaymentAmount;
            cmd.Parameters.Add("p_initial_payment_method", NpgsqlDbType.Varchar).Value = command.InitialPaymentMethod;
            cmd.Parameters.Add("p_initial_receipt_reference", NpgsqlDbType.Varchar).Value = (object?)command.InitialReceiptReference ?? DBNull.Value;
            cmd.Parameters.Add("p_idempotency_key", NpgsqlDbType.Varchar).Value = (object?)command.IdempotencyKey ?? DBNull.Value;
            cmd.Parameters.Add("p_actor_id", NpgsqlDbType.Integer).Value = actorId;
            cmd.Parameters.Add("p_actor_name", NpgsqlDbType.Varchar).Value = actorName;

            var outAgreementId = cmd.Parameters.Add(new NpgsqlParameter("p_agreement_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_agreement_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            var outDepositId = cmd.Parameters.Add(new NpgsqlParameter("p_deposit_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_receipt_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            var outWasDuplicate = cmd.Parameters.Add(new NpgsqlParameter("p_was_duplicate", NpgsqlDbType.Boolean) { Direction = ParameterDirection.Output });

            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);

            var agreementId = Convert.ToInt32(outAgreementId.Value);
            var depositId = Convert.ToInt32(outDepositId.Value);
            var wasDuplicate = outWasDuplicate.Value is bool b && b;

            var agreement = await GetByAgreementIdAsync(agreementId, ct);
            var receipt = await paymentRepository.GetByDepositIdAsync(depositId, ct);
            if (agreement is null || receipt is null)
                return new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "AGREEMENT_LOAD_FAILED", Message: "Retail installment agreement saved but could not be reloaded.");

            return new(new InstallmentPaymentConfirmationDto(receipt with { WasDuplicate = wasDuplicate }, agreement, 0m, wasDuplicate));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            return MapPostgresRaise(ex);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "DUPLICATE_AGREEMENT", Message: "A retail installment agreement for this invoice already exists.");
        }
    }

    private async Task<InstallmentAgreementDetailsDto?> LoadAgreementAsync(string whereClause, int id, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        var sql = $"""
            SELECT
                ia.agreement_id, ia.agreement_number, ia.source_type,
                COALESCE(co.order_id, 0),
                COALESCE(co.order_number, si.invoice_number, ia.retail_order_number, ia.agreement_number),
                COALESCE(ia.quotation_id, 0),
                COALESCE(q.quotation_number, co.order_number, si.invoice_number, ia.retail_order_number, ia.agreement_number),
                ia.customer_id, c.full_name, c.phone_number, c.whatsapp_number,
                ia.is_trusted_customer,
                ia.guarantor_name, ia.guarantor_phone, ia.guarantor_nic, ia.guarantor_address,
                ia.guarantee_notes, ia.guarantee_file_name, ia.guarantee_storage_key,
                ia.approved_by_user_id, ia.approved_by_name, ia.approved_at,
                ia.collection_option, ia.installment_count, ia.delivery_eligible,
                ia.original_agreed_price, ia.charge_type, ia.charge_value,
                ia.additional_charge_amount, ia.final_installment_total,
                ia.min_initial_payment_amount, ia.initial_payment_amount,
                ia.completion_discount_percent, ia.completion_discount_amount, ia.completion_discount_applied,
                ia.agreement_status, ia.total_paid, ia.remaining_balance,
                COALESCE(co.order_status, si.invoice_status, ia.agreement_status),
                COALESCE(co.payment_status, CASE WHEN ia.agreement_status = 'COMPLETED' OR ia.remaining_balance <= 0 THEN 'PAID' WHEN ia.total_paid > 0 THEN 'PARTIALLY_PAID' ELSE 'UNPAID' END),
                pj.job_id, pj.job_ticket_no, pj.current_stage,
                ia.created_at,
                ia.retail_invoice_id,
                ia.delivery_confirmed, ia.delivery_confirmed_at,
                ia.cancellation_reason, ia.cancelled_by_name, ia.cancelled_at,
                ia.requires_refund_review, ia.requires_production_review, ia.last_adjustment_reason
            FROM public.installment_agreements ia
            JOIN public.customers c ON c.customer_id = ia.customer_id
            LEFT JOIN public.custom_orders co ON co.order_id = ia.custom_order_id
            LEFT JOIN public.custom_quotations q ON q.quotation_id = ia.quotation_id
            LEFT JOIN public.showroom_invoices si ON si.invoice_id = ia.retail_invoice_id
            LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
            {whereClause}
            LIMIT 1;
            """;

        InstallmentAgreementDetailsDto? header = null;
        await using (var cmd = new NpgsqlCommand(sql, conn))
        {
            cmd.Parameters.Add("id", NpgsqlDbType.Integer).Value = id;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;

            var agreementId = r.GetInt32(0);
            var guaranteeKey = r.IsDBNull(18) ? null : r.GetString(18);
            var hasDoc = !string.IsNullOrWhiteSpace(guaranteeKey);
            var collectionOption = r.GetString(22);
            var compDiscAmt = r.GetDecimal(33);
            var compDiscApplied = r.GetBoolean(34);
            var remaining = r.GetDecimal(37);
            var (nextDisc, finalDue) = InstallmentPlanCalculator.CalculateFinalSettlement(
                remaining, collectionOption, compDiscAmt, compDiscApplied);

            var orderRef = r.GetString(4);
            header = new InstallmentAgreementDetailsDto(
                AgreementId: agreementId,
                AgreementNumber: r.GetString(1),
                SourceType: r.GetString(2),
                OrderId: r.GetInt32(3),
                OrderNumber: orderRef,
                QuotationId: r.GetInt32(5),
                QuotationNumber: r.GetString(6),
                CustomerId: r.GetInt32(7),
                CustomerName: r.GetString(8),
                CustomerPhone: r.IsDBNull(9) ? null : r.GetString(9),
                CustomerWhatsapp: r.IsDBNull(10) ? null : r.GetString(10),
                IsTrustedCustomer: r.GetBoolean(11),
                GuarantorName: r.GetString(12),
                GuarantorPhone: r.GetString(13),
                GuarantorNic: r.GetString(14),
                GuarantorAddress: r.GetString(15),
                GuaranteeNotes: r.IsDBNull(16) ? null : r.GetString(16),
                HasGuaranteeDocument: hasDoc,
                GuaranteeFileName: r.IsDBNull(17) ? null : r.GetString(17),
                GuaranteeDocumentUrl: hasDoc ? $"/api/custom-orders/installments/{agreementId}/guarantee-doc" : null,
                ApprovedByUserId: r.GetInt32(19),
                ApprovedByName: r.GetString(20),
                ApprovedAt: r.GetFieldValue<DateTimeOffset>(21),
                CollectionOption: collectionOption,
                InstallmentCount: r.GetInt32(23),
                DeliveryEligible: r.GetBoolean(24),
                OriginalAgreedPrice: r.GetDecimal(25),
                ChargeType: r.GetString(26),
                ChargeValue: r.GetDecimal(27),
                AdditionalChargeAmount: r.GetDecimal(28),
                FinalInstallmentTotal: r.GetDecimal(29),
                MinInitialPaymentAmount: r.GetDecimal(30),
                InitialPaymentAmount: r.GetDecimal(31),
                CompletionDiscountPercent: r.GetDecimal(32),
                CompletionDiscountAmount: compDiscAmt,
                CompletionDiscountApplied: compDiscApplied,
                NextCompletionDiscountAvailable: nextDisc,
                FinalAmountDueAfterDiscount: finalDue,
                AgreementStatus: r.GetString(35),
                TotalPaid: r.GetDecimal(36),
                RemainingBalance: remaining,
                OrderStatus: r.GetString(38),
                PaymentStatus: r.GetString(39),
                LinkedJobId: r.IsDBNull(40) ? null : r.GetInt32(40),
                LinkedJobTicketNo: r.IsDBNull(41) ? null : r.GetString(41),
                LinkedJobStage: r.IsDBNull(42) ? null : r.GetString(42),
                CreatedAt: r.GetFieldValue<DateTimeOffset>(43),
                Schedule: Array.Empty<InstallmentScheduleItemDto>(),
                Payments: Array.Empty<CustomOrderPaymentReceiptDto>(),
                RetailInvoiceId: r.IsDBNull(44) ? null : r.GetInt32(44),
                OrderReference: orderRef,
                DeliveryConfirmed: r.GetBoolean(45),
                DeliveryConfirmedAt: r.IsDBNull(46) ? null : r.GetFieldValue<DateTimeOffset>(46),
                CancellationReason: r.IsDBNull(47) ? null : r.GetString(47),
                CancelledByName: r.IsDBNull(48) ? null : r.GetString(48),
                CancelledAt: r.IsDBNull(49) ? null : r.GetFieldValue<DateTimeOffset>(49),
                RequiresRefundReview: r.GetBoolean(50),
                RequiresProductionReview: r.GetBoolean(51),
                LastAdjustmentReason: r.IsDBNull(52) ? null : r.GetString(52));
        }

        // Load schedule items & compute live overdue amount + display status
        var today = DateOnly.FromDateTime(DateTime.Today);
        var schedule = new List<InstallmentScheduleItemDto>();
        decimal overdueAmt = 0m;
        const string schedSql = """
            SELECT schedule_item_id, installment_number, due_date, scheduled_amount,
                   paid_amount, discount_applied_amount, item_status, paid_at, last_deposit_id
            FROM public.installment_schedule_items
            WHERE agreement_id = @aid
            ORDER BY installment_number ASC;
            """;
        await using (var cmd = new NpgsqlCommand(schedSql, conn))
        {
            cmd.Parameters.Add("aid", NpgsqlDbType.Integer).Value = header.AgreementId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var dueDate = r.GetFieldValue<DateOnly>(2);
                var schedAmt = r.GetDecimal(3);
                var paidAmt = r.GetDecimal(4);
                var discAmt = r.GetDecimal(5);
                var rawStatus = r.GetString(6);
                var itemRem = Math.Max(0m, Math.Round(schedAmt - paidAmt - discAmt, 2, MidpointRounding.AwayFromZero));
                var displayItemStatus = InstallmentPlanCalculator.ComputeScheduleDisplayStatus(rawStatus, dueDate, today);
                if (rawStatus != "PAID" && dueDate < today) overdueAmt += itemRem;

                schedule.Add(new InstallmentScheduleItemDto(
                    ScheduleItemId: r.GetInt32(0),
                    InstallmentNumber: r.GetInt32(1),
                    DueDate: dueDate,
                    ScheduledAmount: schedAmt,
                    PaidAmount: paidAmt,
                    DiscountAppliedAmount: discAmt,
                    RemainingAmount: itemRem,
                    ItemStatus: displayItemStatus,
                    PaidAt: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
                    LastDepositId: r.IsDBNull(8) ? null : r.GetInt32(8)));
            }
        }

        var displayStatus = header.AgreementStatus switch
        {
            "COMPLETED" => "COMPLETED",
            "CANCELLED" => "CANCELLED",
            _ => overdueAmt > 0m ? "OVERDUE" : "ONGOING"
        };

        // Load full payment history & receipts for this agreement (works for both CUSTOM_ORDER and RETAIL_ORDER)
        var payments = new List<CustomOrderPaymentReceiptDto>();
        const string paySql = """
            SELECT
                d.deposit_id,
                COALESCE(d.receipt_number, 'RCP-' || d.deposit_id::text),
                COALESCE(co.order_id, 0),
                COALESCE(co.order_number, si.invoice_number, ia.retail_order_number, ia.agreement_number),
                COALESCE(co.quotation_id, ia.quotation_id, 0),
                COALESCE(q.quotation_number, co.order_number, si.invoice_number, ia.agreement_number),
                c.full_name, c.phone_number, c.whatsapp_number,
                COALESCE(co.agreed_price, ia.final_installment_total), d.deposit_amount, ia.remaining_balance,
                d.payment_method, d.payment_type, d.payment_status,
                COALESCE(co.order_status, si.invoice_status, ia.agreement_status),
                d.reference_number, d.payment_date, d.received_by,
                COALESCE(NULLIF(BTRIM(d.recorded_by_name), ''), u.full_name, 'Staff'),
                d.proof_file_name, d.proof_storage_key,
                pj.job_id, pj.job_ticket_no, pj.current_stage,
                d.whatsapp_status, d.whatsapp_share_url,
                'INSTALLMENTS'
            FROM public.order_deposits d
            JOIN public.installment_agreements ia ON ia.agreement_id = d.agreement_id
            JOIN public.customers c ON c.customer_id = ia.customer_id
            LEFT JOIN public.custom_orders co ON co.order_id = ia.custom_order_id
            LEFT JOIN public.custom_quotations q ON q.quotation_id = ia.quotation_id
            LEFT JOIN public.showroom_invoices si ON si.invoice_id = ia.retail_invoice_id
            LEFT JOIN public.users u ON u.user_id = d.received_by
            LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
            WHERE d.agreement_id = @aid
            ORDER BY d.deposit_id ASC;
            """;
        await using (var cmd = new NpgsqlCommand(paySql, conn))
        {
            cmd.Parameters.Add("aid", NpgsqlDbType.Integer).Value = header.AgreementId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var depositId = r.GetInt32(0);
                var proofKey = r.IsDBNull(21) ? null : r.GetString(21);
                var hasProof = !string.IsNullOrWhiteSpace(proofKey);
                payments.Add(new CustomOrderPaymentReceiptDto(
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
                    PaymentPlan: r.IsDBNull(27) ? null : r.GetString(27)));
            }
        }

        return header with
        {
            DisplayStatus = displayStatus,
            OverdueAmount = Math.Round(overdueAmt, 2, MidpointRounding.AwayFromZero),
            Schedule = schedule,
            Payments = payments
        };
    }

    private static CustomOrderPaymentResult<InstallmentAgreementDetailsDto> MapAgreementPostgresRaise(PostgresException ex)
    {
        var msg = ex.MessageText ?? "Installment agreement action failed.";
        var code = msg.Contains(':') ? msg[..msg.IndexOf(':')].Trim() : "INSTALLMENT_ERROR";
        var cleanMsg = msg.Contains(':') ? msg[(msg.IndexOf(':') + 1)..].Trim() : msg;
        var errType = code switch
        {
            "AGREEMENT_NOT_FOUND" => CustomOrderPaymentError.NotFound,
            "AGREEMENT_NOT_ACTIVE" or "AGREEMENT_CANCELLED" or "OWNER_ONLY_FINANCIAL_EDIT" => CustomOrderPaymentError.Conflict,
            _ => CustomOrderPaymentError.Validation
        };
        return new(Error: errType, ErrorCode: code, Message: cleanMsg);
    }

    private static CustomOrderPaymentResult<InstallmentPaymentConfirmationDto> MapPostgresRaise(PostgresException ex)
    {
        var msg = ex.MessageText ?? "Installment validation failed.";
        var code = msg.Contains(':') ? msg[..msg.IndexOf(':')].Trim() : "INSTALLMENT_ERROR";
        var cleanMsg = msg.Contains(':') ? msg[(msg.IndexOf(':') + 1)..].Trim() : msg;
        var errType = code switch
        {
            "QUOTATION_NOT_FOUND" or "AGREEMENT_NOT_FOUND" => CustomOrderPaymentError.NotFound,
            "QUOTATION_NOT_AGREED" or "QUOTATION_ALREADY_CONVERTED" or "AGREEMENT_ALREADY_COMPLETED" => CustomOrderPaymentError.Conflict,
            _ => CustomOrderPaymentError.Validation
        };
        return new(Error: errType, ErrorCode: code, Message: cleanMsg);
    }
}
