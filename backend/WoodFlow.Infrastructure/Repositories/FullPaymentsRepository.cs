using System.Data;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class FullPaymentsRepository(
    Database database,
    ICustomOrderPaymentRepository paymentRepository) : IFullPaymentsRepository
{
    public async Task<UniversalFullPaymentsWorkspaceDto> GetWorkspaceAsync(FullPaymentFilterQuery query, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);

        const string summarySql = """
            SELECT
                COUNT(*) FILTER (WHERE payment_status NOT IN ('CANCELLED', 'VOIDED'))::INT AS total_orders,
                COUNT(*) FILTER (WHERE source_type = 'CUSTOM_ORDER' AND payment_status NOT IN ('CANCELLED', 'VOIDED') AND remaining_balance > 0)::INT AS outstanding_custom_orders,
                COUNT(*) FILTER (WHERE source_type = 'RETAIL_ORDER' AND payment_status NOT IN ('CANCELLED', 'VOIDED') AND remaining_balance > 0)::INT AS outstanding_retail_orders,
                COUNT(*) FILTER (WHERE payment_status = 'PARTIALLY_PAID')::INT AS partially_paid_orders,
                COUNT(*) FILTER (WHERE payment_status = 'PAID')::INT AS completed_orders,
                COALESCE(SUM(remaining_balance) FILTER (WHERE payment_status NOT IN ('CANCELLED', 'VOIDED')), 0.00) AS total_outstanding_balance,
                COALESCE(SUM(total_paid) FILTER (WHERE payment_status NOT IN ('CANCELLED', 'VOIDED', 'REFUNDED')), 0.00) AS total_payments_received,
                COUNT(*) FILTER (WHERE source_type = 'CUSTOM_ORDER' AND payment_status = 'PAID')::INT AS completed_custom_orders,
                COUNT(*) FILTER (WHERE source_type = 'RETAIL_ORDER' AND payment_status = 'PAID')::INT AS completed_retail_orders,
                COUNT(*) FILTER (WHERE source_type = 'CUSTOM_ORDER' AND payment_status = 'CANCELLED')::INT AS cancelled_custom_orders,
                COUNT(*) FILTER (WHERE source_type = 'RETAIL_ORDER' AND payment_status IN ('VOIDED', 'REFUNDED'))::INT AS voided_or_refunded_retail_orders
            FROM public.vw_universal_full_payment_orders;
            """;

        UniversalFullPaymentsSummaryDto summary;
        await using (var sumCmd = new NpgsqlCommand(summarySql, conn))
        await using (var sr = await sumCmd.ExecuteReaderAsync(ct))
        {
            await sr.ReadAsync(ct);
            summary = new UniversalFullPaymentsSummaryDto(
                sr.GetInt32(0),
                sr.GetInt32(1),
                sr.GetInt32(2),
                sr.GetInt32(3),
                sr.GetInt32(4),
                sr.GetDecimal(5),
                sr.GetDecimal(6),
                sr.GetInt32(7),
                sr.GetInt32(8),
                sr.GetInt32(9),
                sr.GetInt32(10));
        }

        var where = new StringBuilder("WHERE 1=1");
        var parameters = new List<NpgsqlParameter>();

        var src = (query.SourceType ?? string.Empty).Trim().ToUpperInvariant();
        if (src is "CUSTOM_ORDER" or "RETAIL_ORDER")
        {
            where.Append(" AND source_type = @sourceType");
            parameters.Add(new NpgsqlParameter("sourceType", NpgsqlDbType.Varchar) { Value = src });
        }

        var status = (query.PaymentStatus ?? string.Empty).Trim().ToUpperInvariant();
        switch (status)
        {
            case "OUTSTANDING":
                where.Append(" AND remaining_balance > 0 AND payment_status NOT IN ('CANCELLED', 'VOIDED')");
                break;
            case "VOIDED_OR_REFUNDED":
                where.Append(" AND payment_status IN ('VOIDED', 'REFUNDED')");
                break;
            case "PARTIALLY_PAID":
            case "PAID":
            case "UNPAID":
            case "CANCELLED":
            case "VOIDED":
            case "REFUNDED":
                where.Append(" AND payment_status = @paymentStatus");
                parameters.Add(new NpgsqlParameter("paymentStatus", NpgsqlDbType.Varchar) { Value = status });
                break;
        }

        var method = (query.PaymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        if (method is "CASH" or "CARD" or "BANK_TRANSFER")
        {
            where.Append(" AND latest_payment_method = @paymentMethod");
            parameters.Add(new NpgsqlParameter("paymentMethod", NpgsqlDbType.Varchar) { Value = method });
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            where.Append(" AND (order_number ILIKE @search OR COALESCE(secondary_reference, '') ILIKE @search OR customer_name ILIKE @search OR COALESCE(customer_phone, '') ILIKE @search OR item_summary ILIKE @search)");
            parameters.Add(new NpgsqlParameter("search", NpgsqlDbType.Text) { Value = $"%{query.Search.Trim()}%" });
        }

        if (query.DateFrom.HasValue)
        {
            where.Append(" AND DATE(order_date AT TIME ZONE 'Asia/Colombo') >= @dateFrom");
            parameters.Add(new NpgsqlParameter("dateFrom", NpgsqlDbType.Date) { Value = query.DateFrom.Value });
        }

        if (query.DateTo.HasValue)
        {
            where.Append(" AND DATE(order_date AT TIME ZONE 'Asia/Colombo') <= @dateTo");
            parameters.Add(new NpgsqlParameter("dateTo", NpgsqlDbType.Date) { Value = query.DateTo.Value });
        }

        int totalCount;
        await using (var countCmd = new NpgsqlCommand($"SELECT COUNT(*)::INT FROM public.vw_universal_full_payment_orders {where};", conn))
        {
            foreach (var p in parameters)
                countCmd.Parameters.Add(p.Clone());
            totalCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));
        }

        var pageSize = Math.Clamp(query.PageSize, 5, 100);
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        var page = Math.Clamp(query.Page, 1, totalPages);
        var offset = (page - 1) * pageSize;

        var listSql = $"""
            SELECT
                source_type, source_id, order_number, secondary_reference,
                customer_id, customer_name, customer_phone, order_date,
                original_order_total, total_paid, remaining_balance,
                payment_status, order_status, production_stage, linked_job_ticket_no,
                latest_payment_date, latest_payment_method, payment_count, item_summary,
                delivery_eligible, delivery_confirmed, delivery_confirmed_at
            FROM public.vw_universal_full_payment_orders
            {where}
            ORDER BY
                CASE WHEN remaining_balance > 0 AND payment_status NOT IN ('CANCELLED', 'VOIDED') THEN 0 ELSE 1 END,
                latest_payment_date DESC NULLS LAST,
                order_date DESC
            LIMIT @limit OFFSET @offset;
            """;

        var items = new List<UniversalFullPaymentOrderCardDto>();
        await using (var listCmd = new NpgsqlCommand(listSql, conn))
        {
            foreach (var p in parameters)
                listCmd.Parameters.Add(p.Clone());
            listCmd.Parameters.Add("limit", NpgsqlDbType.Integer).Value = pageSize;
            listCmd.Parameters.Add("offset", NpgsqlDbType.Integer).Value = offset;

            await using var r = await listCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var origTotal = r.GetDecimal(8);
                var paid = r.GetDecimal(9);
                var payStatus = r.GetString(11);
                var progress = ComputeProgressPercent(origTotal, paid, payStatus);

                items.Add(new UniversalFullPaymentOrderCardDto(
                    SourceType: r.GetString(0),
                    SourceId: r.GetInt32(1),
                    OrderNumber: r.GetString(2),
                    SecondaryReference: r.IsDBNull(3) ? null : r.GetString(3),
                    CustomerId: r.IsDBNull(4) ? null : r.GetInt32(4),
                    CustomerName: r.GetString(5),
                    CustomerPhone: r.IsDBNull(6) ? null : r.GetString(6),
                    OrderDate: r.GetFieldValue<DateTimeOffset>(7),
                    OriginalOrderTotal: origTotal,
                    TotalPaid: paid,
                    RemainingBalance: r.GetDecimal(10),
                    PaymentStatus: payStatus,
                    OrderStatus: r.GetString(12),
                    ProductionStage: r.IsDBNull(13) ? null : r.GetString(13),
                    LinkedJobTicketNo: r.IsDBNull(14) ? null : r.GetString(14),
                    LatestPaymentDate: r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15),
                    LatestPaymentMethod: r.IsDBNull(16) ? null : r.GetString(16),
                    PaymentCount: r.GetInt32(17),
                    ItemSummary: r.GetString(18),
                    ProgressPercent: progress,
                    DeliveryEligible: r.GetBoolean(19),
                    DeliveryConfirmed: r.GetBoolean(20),
                    DeliveryConfirmedAt: r.IsDBNull(21) ? null : r.GetFieldValue<DateTimeOffset>(21)));
            }
        }

        return new UniversalFullPaymentsWorkspaceDto(summary, items, totalCount, page, pageSize, totalPages);
    }

    public async Task<UniversalFullPaymentOrderDetailDto?> GetOrderDetailAsync(string sourceType, int sourceId, CancellationToken ct)
    {
        var normalizedType = (sourceType ?? string.Empty).Trim().ToUpperInvariant();
        if (normalizedType == "CUSTOM_ORDER")
            return await GetCustomOrderDetailAsync(sourceId, ct);
        if (normalizedType == "RETAIL_ORDER")
            return await GetRetailOrderDetailAsync(sourceId, ct);
        return null;
    }

    private async Task<UniversalFullPaymentOrderDetailDto?> GetCustomOrderDetailAsync(int orderId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);

        const string headerSql = """
            SELECT
                co.order_id,
                co.order_number,
                q.quotation_number,
                co.customer_id,
                c.full_name,
                c.phone_number,
                c.whatsapp_number,
                c.delivery_address,
                COALESCE(co.confirmed_at, co.created_at) AS order_date,
                COALESCE(q.price_after_profit, co.agreed_price) AS subtotal_amount,
                COALESCE(q.discount_amount, 0.00) AS discount_amount,
                co.agreed_price,
                co.deposit_paid,
                GREATEST(COALESCE(co.remaining_balance, co.agreed_price - co.deposit_paid), 0.00) AS remaining_balance,
                COALESCE(co.order_status, 'CONFIRMED') AS order_status,
                pj.current_stage,
                pj.job_ticket_no,
                co.furniture_description,
                COALESCE(q.quantity, 1) AS qty,
                q.dimensions_spec,
                q.timber_type,
                COALESCE(co.delivery_confirmed, FALSE) AS delivery_confirmed,
                co.delivery_confirmed_at
            FROM public.custom_orders co
            JOIN public.customers c ON c.customer_id = co.customer_id
            LEFT JOIN public.custom_quotations q ON q.quotation_id = co.quotation_id
            LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
            WHERE co.order_id = @orderId
              AND NOT EXISTS (
                  SELECT 1 FROM public.installment_agreements ia
                  WHERE ia.custom_order_id = co.order_id
              );
            """;

        int id;
        string orderNumber;
        string? quotationNumber;
        int customerId;
        string customerName;
        string? customerPhone, customerWhatsapp, customerAddress;
        DateTimeOffset orderDate;
        decimal subtotal, discount, agreedPrice, totalPaid, remaining;
        string orderStatus;
        string? prodStage, jobTicketNo, spec, timber;
        string description;
        int qty;
        bool deliveryConfirmed;
        DateTimeOffset? deliveryConfirmedAt;

        await using (var cmd = new NpgsqlCommand(headerSql, conn))
        {
            cmd.Parameters.Add("orderId", NpgsqlDbType.Integer).Value = orderId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;

            id = r.GetInt32(0);
            orderNumber = r.GetString(1);
            quotationNumber = r.IsDBNull(2) ? null : r.GetString(2);
            customerId = r.GetInt32(3);
            customerName = r.GetString(4);
            customerPhone = r.IsDBNull(5) ? null : r.GetString(5);
            customerWhatsapp = r.IsDBNull(6) ? null : r.GetString(6);
            customerAddress = r.IsDBNull(7) ? null : r.GetString(7);
            orderDate = r.GetFieldValue<DateTimeOffset>(8);
            subtotal = r.GetDecimal(9);
            discount = r.GetDecimal(10);
            agreedPrice = r.GetDecimal(11);
            totalPaid = r.GetDecimal(12);
            remaining = r.GetDecimal(13);
            orderStatus = r.GetString(14);
            prodStage = r.IsDBNull(15) ? null : r.GetString(15);
            jobTicketNo = r.IsDBNull(16) ? null : r.GetString(16);
            description = r.IsDBNull(17) ? "Custom Furniture Order" : r.GetString(17);
            qty = Math.Max(1, r.GetInt32(18));
            spec = r.IsDBNull(19) ? null : r.GetString(19);
            timber = r.IsDBNull(20) ? null : r.GetString(20);
            deliveryConfirmed = r.GetBoolean(21);
            deliveryConfirmedAt = r.IsDBNull(22) ? null : r.GetFieldValue<DateTimeOffset>(22);
        }

        const string paymentsSql = """
            SELECT
                d.deposit_id,
                COALESCE(d.receipt_number, 'RCP-' || d.deposit_id::text),
                d.payment_date,
                d.deposit_amount,
                d.payment_method,
                d.payment_type,
                d.payment_status,
                d.reference_number,
                COALESCE(NULLIF(BTRIM(d.recorded_by_name), ''), u.full_name, 'Staff'),
                d.proof_file_name,
                d.proof_storage_key,
                d.whatsapp_status,
                d.whatsapp_share_url
            FROM public.order_deposits d
            LEFT JOIN public.users u ON u.user_id = d.received_by
            WHERE d.order_id = @orderId
              AND d.agreement_id IS NULL
            ORDER BY d.payment_date ASC, d.deposit_id ASC;
            """;

        var payments = new List<FullPaymentHistoryItemDto>();
        await using (var pCmd = new NpgsqlCommand(paymentsSql, conn))
        {
            pCmd.Parameters.Add("orderId", NpgsqlDbType.Integer).Value = orderId;
            await using var pr = await pCmd.ExecuteReaderAsync(ct);
            while (await pr.ReadAsync(ct))
            {
                var depId = pr.GetInt32(0);
                var method = pr.GetString(4);
                var proofKey = pr.IsDBNull(10) ? null : pr.GetString(10);
                var hasProof = !string.IsNullOrWhiteSpace(proofKey);
                payments.Add(new FullPaymentHistoryItemDto(
                    DepositId: depId,
                    ReceiptNumber: pr.GetString(1),
                    PaymentDate: pr.GetFieldValue<DateTimeOffset>(2),
                    AmountPaid: pr.GetDecimal(3),
                    PaymentMethod: method,
                    PaymentMethodLabel: FormatMethodLabel(method),
                    PaymentType: pr.GetString(5),
                    PaymentStatus: pr.GetString(6),
                    ReferenceNumber: pr.IsDBNull(7) ? null : pr.GetString(7),
                    RecordedByName: pr.GetString(8),
                    HasProofImage: hasProof,
                    ProofFileName: pr.IsDBNull(9) ? null : pr.GetString(9),
                    ProofUrl: hasProof ? $"/api/full-payments/receipts/{depId}/proof" : null,
                    WhatsappStatus: pr.GetString(11),
                    WhatsappShareUrl: pr.IsDBNull(12) ? null : pr.GetString(12)));
            }
        }

        var paymentStatus = orderStatus == "CANCELLED"
            ? "CANCELLED"
            : remaining <= 0m
                ? "PAID"
                : totalPaid > 0m
                    ? "PARTIALLY_PAID"
                    : "UNPAID";

        var (canPay, restriction) = orderStatus == "CANCELLED"
            ? (false, "Payments cannot be recorded against a cancelled order.")
            : remaining <= 0m
                ? (false, "This customized order is fully settled.")
                : (true, null);

        var unitPrice = Math.Round(agreedPrice / qty, 2, MidpointRounding.AwayFromZero);
        var specText = string.Join(" · ", new[] { timber, spec }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var initialAdvance = payments.Count > 0 ? payments[0].AmountPaid : totalPaid;
        var deliveryEligible = orderStatus != "CANCELLED" && remaining <= 0m;
        var progress = ComputeProgressPercent(agreedPrice, totalPaid, paymentStatus);

        return new UniversalFullPaymentOrderDetailDto(
            SourceType: "CUSTOM_ORDER",
            SourceId: id,
            OrderNumber: orderNumber,
            SecondaryReference: quotationNumber,
            CustomerId: customerId,
            CustomerName: customerName,
            CustomerPhone: customerPhone,
            CustomerWhatsapp: customerWhatsapp,
            CustomerAddress: customerAddress,
            OrderDate: orderDate,
            SubtotalAmount: subtotal,
            DiscountAmount: discount,
            OriginalOrderTotal: agreedPrice,
            InitialAdvanceAmount: initialAdvance,
            TotalPaid: totalPaid,
            RemainingBalance: remaining,
            PaymentStatus: paymentStatus,
            OrderStatus: orderStatus,
            ProductionStage: prodStage,
            LinkedJobTicketNo: jobTicketNo,
            CanRecordPayment: canPay,
            PaymentRestrictionReason: restriction,
            OriginalOrderRoute: "/quotations",
            Items:
            [
                new FullPaymentLineItemDto(description, string.IsNullOrWhiteSpace(specText) ? null : specText, qty, unitPrice, agreedPrice)
            ],
            Payments: payments,
            ProgressPercent: progress,
            DeliveryEligible: deliveryEligible,
            DeliveryConfirmed: deliveryConfirmed,
            DeliveryConfirmedAt: deliveryConfirmedAt);
    }

    private async Task<UniversalFullPaymentOrderDetailDto?> GetRetailOrderDetailAsync(int invoiceId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);

        const string headerSql = """
            SELECT
                si.invoice_id,
                si.invoice_number,
                si.payment_reference,
                si.customer_id,
                COALESCE(c.full_name, 'Walk-in Customer'),
                c.phone_number,
                c.whatsapp_number,
                c.delivery_address,
                si.invoice_date,
                COALESCE(NULLIF(si.subtotal_amount, 0), si.total_amount),
                COALESCE(si.discount_amount, 0.00),
                si.total_amount,
                si.payment_mode,
                COALESCE(si.invoice_status, 'PAID'),
                COALESCE(u.full_name, si.billed_by_name, 'Showroom Staff'),
                COALESCE(si.is_custom_order_deposit, FALSE),
                COALESCE(si.delivery_confirmed, TRUE),
                si.delivery_confirmed_at,
                si.proof_file_name,
                si.proof_storage_key
            FROM public.showroom_invoices si
            LEFT JOIN public.customers c ON c.customer_id = si.customer_id
            LEFT JOIN public.users u ON u.user_id = si.billed_by
            WHERE si.invoice_id = @invoiceId
              AND COALESCE(si.payment_plan, 'FULL') = 'FULL'
              AND NOT EXISTS (
                  SELECT 1 FROM public.installment_agreements ia
                  WHERE ia.retail_invoice_id = si.invoice_id
              );
            """;

        int id;
        string invoiceNo;
        string? payRef;
        int? custId;
        string custName;
        string? custPhone, custWa, custAddr;
        DateTimeOffset invDate;
        decimal subtotal, discount, total;
        string mode, status, billedBy;
        bool isDeposit, deliveryConfirmed;
        DateTimeOffset? deliveryConfirmedAt;
        string? invProofFileName, invProofStorageKey;

        await using (var cmd = new NpgsqlCommand(headerSql, conn))
        {
            cmd.Parameters.Add("invoiceId", NpgsqlDbType.Integer).Value = invoiceId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;

            id = r.GetInt32(0);
            invoiceNo = r.GetString(1);
            payRef = r.IsDBNull(2) ? null : r.GetString(2);
            custId = r.IsDBNull(3) ? null : r.GetInt32(3);
            custName = r.GetString(4);
            custPhone = r.IsDBNull(5) ? null : r.GetString(5);
            custWa = r.IsDBNull(6) ? null : r.GetString(6);
            custAddr = r.IsDBNull(7) ? null : r.GetString(7);
            invDate = r.GetFieldValue<DateTimeOffset>(8);
            subtotal = r.GetDecimal(9);
            discount = r.GetDecimal(10);
            total = r.GetDecimal(11);
            mode = r.GetString(12);
            status = r.GetString(13);
            billedBy = r.GetString(14);
            isDeposit = r.GetBoolean(15);
            deliveryConfirmed = r.GetBoolean(16);
            deliveryConfirmedAt = r.IsDBNull(17) ? null : r.GetFieldValue<DateTimeOffset>(17);
            invProofFileName = r.IsDBNull(18) ? null : r.GetString(18);
            invProofStorageKey = r.IsDBNull(19) ? null : r.GetString(19);
        }

        const string linesSql = """
            SELECT
                COALESCE(NULLIF(BTRIM(sii.item_name_snapshot), ''), ff.item_name, 'Furniture Item'),
                COALESCE(NULLIF(BTRIM(sii.sku_code_snapshot), ''), ff.sku_code),
                sii.quantity,
                sii.unit_price,
                sii.subtotal
            FROM public.showroom_invoice_items sii
            LEFT JOIN public.finished_furniture ff ON ff.product_id = sii.product_id
            WHERE sii.invoice_id = @invoiceId
            ORDER BY sii.item_id ASC;
            """;

        var items = new List<FullPaymentLineItemDto>();
        await using (var lCmd = new NpgsqlCommand(linesSql, conn))
        {
            lCmd.Parameters.Add("invoiceId", NpgsqlDbType.Integer).Value = invoiceId;
            await using var lr = await lCmd.ExecuteReaderAsync(ct);
            while (await lr.ReadAsync(ct))
            {
                items.Add(new FullPaymentLineItemDto(
                    lr.GetString(0),
                    lr.IsDBNull(1) ? null : lr.GetString(1),
                    lr.GetInt32(2),
                    lr.GetDecimal(3),
                    lr.GetDecimal(4)));
            }
        }

        decimal refundDelta = 0m;
        await using (var rfCmd = new NpgsqlCommand("""
            SELECT COALESCE(SUM(amount), 0.00)
            FROM public.cash_counter_transactions
            WHERE invoice_id = @invoiceId AND transaction_type = 'VOID_REFUND';
            """, conn))
        {
            rfCmd.Parameters.Add("invoiceId", NpgsqlDbType.Integer).Value = invoiceId;
            refundDelta = Convert.ToDecimal(await rfCmd.ExecuteScalarAsync(ct));
        }

        var extraPayments = new List<FullPaymentHistoryItemDto>();
        decimal extraPaid = 0m;
        await using (var pCmd = new NpgsqlCommand("""
            SELECT
                d.deposit_id,
                COALESCE(d.receipt_number, 'RCP-' || d.deposit_id::text),
                d.payment_date,
                d.deposit_amount,
                d.payment_method,
                d.payment_type,
                d.payment_status,
                d.reference_number,
                COALESCE(NULLIF(BTRIM(d.recorded_by_name), ''), u.full_name, 'Staff'),
                d.proof_file_name,
                d.proof_storage_key,
                d.whatsapp_status,
                d.whatsapp_share_url
            FROM public.order_deposits d
            LEFT JOIN public.users u ON u.user_id = d.received_by
            WHERE d.retail_invoice_id = @invoiceId
              AND d.agreement_id IS NULL
            ORDER BY d.payment_date ASC, d.deposit_id ASC;
            """, conn))
        {
            pCmd.Parameters.Add("invoiceId", NpgsqlDbType.Integer).Value = invoiceId;
            await using var pr = await pCmd.ExecuteReaderAsync(ct);
            while (await pr.ReadAsync(ct))
            {
                var depId = pr.GetInt32(0);
                var depAmt = pr.GetDecimal(3);
                var depMethod = pr.GetString(4);
                var depStatus = pr.GetString(6);
                var proofKey = pr.IsDBNull(10) ? null : pr.GetString(10);
                var hasProof = !string.IsNullOrWhiteSpace(proofKey);
                if (string.Equals(depStatus, "SUCCEEDED", StringComparison.OrdinalIgnoreCase))
                    extraPaid += depAmt;

                extraPayments.Add(new FullPaymentHistoryItemDto(
                    DepositId: depId,
                    ReceiptNumber: pr.GetString(1),
                    PaymentDate: pr.GetFieldValue<DateTimeOffset>(2),
                    AmountPaid: depAmt,
                    PaymentMethod: depMethod,
                    PaymentMethodLabel: FormatMethodLabel(depMethod),
                    PaymentType: pr.GetString(5),
                    PaymentStatus: depStatus,
                    ReferenceNumber: pr.IsDBNull(7) ? null : pr.GetString(7),
                    RecordedByName: pr.GetString(8),
                    HasProofImage: hasProof,
                    ProofFileName: pr.IsDBNull(9) ? null : pr.GetString(9),
                    ProofUrl: hasProof ? $"/api/full-payments/receipts/{depId}/proof" : null,
                    WhatsappStatus: pr.GetString(11),
                    WhatsappShareUrl: pr.IsDBNull(12) ? null : pr.GetString(12)));
            }
        }

        var originalOrderTotal = Math.Round(Math.Max(total, Math.Max(0m, subtotal - discount)), 2, MidpointRounding.AwayFromZero);
        var isVoidOrRefund = status is "VOIDED" or "REFUNDED";
        var paidAmount = status == "VOIDED"
            ? 0m
            : Math.Max(0m, Math.Round(total + extraPaid + refundDelta, 2, MidpointRounding.AwayFromZero));
        var remainingBalance = isVoidOrRefund
            ? 0m
            : Math.Max(0m, Math.Round(originalOrderTotal - paidAmount, 2, MidpointRounding.AwayFromZero));

        var payStatus = status == "VOIDED"
            ? "VOIDED"
            : status == "REFUNDED"
                ? "REFUNDED"
                : remainingBalance <= 0m
                    ? "PAID"
                    : paidAmount > 0m
                        ? "PARTIALLY_PAID"
                        : "UNPAID";

        var canPay = !isVoidOrRefund && remainingBalance > 0m;
        var restriction = isVoidOrRefund
            ? $"Retail invoice is {status.ToLowerInvariant()}."
            : remainingBalance <= 0m
                ? "This non-customized retail order is fully settled."
                : null;

        var methodLabel = FormatMethodLabel(mode);
        var waUrl = BuildRetailWhatsAppUrl(custWa ?? custPhone, custName, invoiceNo, total, remainingBalance, methodLabel, payStatus);
        var deliveryEligible = !isVoidOrRefund && remainingBalance <= 0m;
        var progress = ComputeProgressPercent(originalOrderTotal, paidAmount, payStatus);

        var allPayments = new List<FullPaymentHistoryItemDto>(1 + extraPayments.Count)
        {
            new(
                DepositId: 0,
                ReceiptNumber: invoiceNo,
                PaymentDate: invDate,
                AmountPaid: total,
                PaymentMethod: mode,
                PaymentMethodLabel: methodLabel,
                PaymentType: (isDeposit || total < originalOrderTotal) ? "ADVANCE_DEPOSIT" : "FULL_PAYMENT",
                PaymentStatus: status == "VOIDED" ? "VOIDED" : "SUCCEEDED",
                ReferenceNumber: payRef,
                RecordedByName: billedBy,
                HasProofImage: !string.IsNullOrWhiteSpace(invProofStorageKey),
                ProofFileName: invProofFileName,
                ProofUrl: !string.IsNullOrWhiteSpace(invProofStorageKey) ? $"/api/pos/invoices/{id}/proof" : null,
                WhatsappStatus: waUrl is not null ? "READY" : "UNAVAILABLE",
                WhatsappShareUrl: waUrl)
        };
        allPayments.AddRange(extraPayments);

        return new UniversalFullPaymentOrderDetailDto(
            SourceType: "RETAIL_ORDER",
            SourceId: id,
            OrderNumber: invoiceNo,
            SecondaryReference: payRef,
            CustomerId: custId,
            CustomerName: custName,
            CustomerPhone: custPhone,
            CustomerWhatsapp: custWa,
            CustomerAddress: custAddr,
            OrderDate: invDate,
            SubtotalAmount: subtotal,
            DiscountAmount: discount,
            OriginalOrderTotal: originalOrderTotal,
            InitialAdvanceAmount: total,
            TotalPaid: paidAmount,
            RemainingBalance: remainingBalance,
            PaymentStatus: payStatus,
            OrderStatus: status,
            ProductionStage: null,
            LinkedJobTicketNo: null,
            CanRecordPayment: canPay,
            PaymentRestrictionReason: restriction,
            OriginalOrderRoute: "/pos/invoices",
            Items: items,
            Payments: allPayments,
            ProgressPercent: progress,
            DeliveryEligible: deliveryEligible,
            DeliveryConfirmed: deliveryConfirmed,
            DeliveryConfirmedAt: deliveryConfirmedAt);
    }

    public async Task<CustomOrderPaymentResult<FullPaymentConfirmationDto>> RecordCustomOrderRemainingPaymentAsync(
        int actorId,
        string actorName,
        RecordCustomOrderRemainingPaymentCommand command,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            await using var cmd = new NpgsqlCommand("public.sp_record_custom_order_remaining_payment", conn, tx)
            {
                CommandType = CommandType.StoredProcedure
            };

            cmd.Parameters.Add("p_order_id", NpgsqlDbType.Integer).Value = command.OrderId;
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
            cmd.Parameters.Add(new NpgsqlParameter("p_new_total_paid", NpgsqlDbType.Numeric) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_new_remaining", NpgsqlDbType.Numeric) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_new_payment_status", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            var outWasDuplicate = cmd.Parameters.Add(new NpgsqlParameter("p_was_duplicate", NpgsqlDbType.Boolean) { Direction = ParameterDirection.Output });

            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);

            var depositId = Convert.ToInt32(outDepositId.Value);
            var wasDuplicate = outWasDuplicate.Value is bool b && b;

            var receipt = await paymentRepository.GetByDepositIdAsync(depositId, ct);
            var detail = await GetCustomOrderDetailAsync(command.OrderId, ct);
            if (receipt is null || detail is null)
            {
                return new(
                    Error: CustomOrderPaymentError.NotFound,
                    ErrorCode: "RECEIPT_LOAD_FAILED",
                    Message: "Payment was saved but receipt details could not be reloaded.");
            }

            var changeDue = command.PaymentMethod == "CASH"
                ? Math.Max(0m, command.CashReceived - receipt.AmountPaid)
                : 0m;

            return new(new FullPaymentConfirmationDto(
                receipt with { WasDuplicate = wasDuplicate },
                detail,
                command.CashReceived,
                changeDue,
                wasDuplicate));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            var msg = ex.MessageText ?? "Payment validation failed.";
            var code = msg.Contains(':') ? msg[..msg.IndexOf(':')].Trim() : "PAYMENT_ERROR";
            var cleanMsg = msg.Contains(':') ? msg[(msg.IndexOf(':') + 1)..].Trim() : msg;
            var errType = code switch
            {
                "ORDER_NOT_FOUND" => CustomOrderPaymentError.NotFound,
                "ORDER_CANCELLED" or "ALREADY_PAID" or "INSTALLMENT_ORDER_NOT_ALLOWED" => CustomOrderPaymentError.Conflict,
                _ => CustomOrderPaymentError.Validation
            };
            return new(Error: errType, ErrorCode: code, Message: cleanMsg);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            return new(
                Error: CustomOrderPaymentError.Conflict,
                ErrorCode: "DUPLICATE_PAYMENT",
                Message: "This payment submission has already been recorded.");
        }
    }

    public async Task<CustomOrderPaymentResult<FullPaymentConfirmationDto>> RecordRetailOrderRemainingPaymentAsync(
        int actorId,
        string actorName,
        RecordRetailOrderRemainingPaymentCommand command,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            await using var cmd = new NpgsqlCommand("public.sp_record_retail_order_remaining_payment", conn, tx)
            {
                CommandType = CommandType.StoredProcedure
            };

            cmd.Parameters.Add("p_invoice_id", NpgsqlDbType.Integer).Value = command.InvoiceId;
            cmd.Parameters.Add("p_amount_paid", NpgsqlDbType.Numeric).Value = command.AmountPaid;
            cmd.Parameters.Add("p_payment_method", NpgsqlDbType.Varchar).Value = command.PaymentMethod;
            cmd.Parameters.Add("p_reference_number", NpgsqlDbType.Varchar).Value = (object?)command.ReferenceNumber ?? DBNull.Value;
            cmd.Parameters.Add("p_cash_received", NpgsqlDbType.Numeric).Value = command.CashReceived;
            cmd.Parameters.Add("p_idempotency_key", NpgsqlDbType.Varchar).Value = (object?)command.IdempotencyKey ?? DBNull.Value;
            cmd.Parameters.Add("p_actor_id", NpgsqlDbType.Integer).Value = actorId;
            cmd.Parameters.Add("p_actor_name", NpgsqlDbType.Varchar).Value = actorName;
            cmd.Parameters.Add("p_proof_file_name", NpgsqlDbType.Varchar).Value = (object?)command.ProofFileName ?? DBNull.Value;
            cmd.Parameters.Add("p_proof_content_type", NpgsqlDbType.Varchar).Value = (object?)command.ProofContentType ?? DBNull.Value;
            cmd.Parameters.Add("p_proof_storage_key", NpgsqlDbType.Varchar).Value = (object?)command.ProofStorageKey ?? DBNull.Value;

            var outDepositId = cmd.Parameters.Add(new NpgsqlParameter("p_deposit_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_receipt_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_new_total_paid", NpgsqlDbType.Numeric) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_new_remaining", NpgsqlDbType.Numeric) { Direction = ParameterDirection.Output });
            cmd.Parameters.Add(new NpgsqlParameter("p_new_payment_status", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            var outWasDuplicate = cmd.Parameters.Add(new NpgsqlParameter("p_was_duplicate", NpgsqlDbType.Boolean) { Direction = ParameterDirection.Output });

            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);

            var depositId = Convert.ToInt32(outDepositId.Value);
            var wasDuplicate = outWasDuplicate.Value is bool b && b;

            var receipt = await GetReceiptByDepositIdAsync(depositId, ct);
            var detail = await GetRetailOrderDetailAsync(command.InvoiceId, ct);
            if (receipt is null || detail is null)
            {
                return new(
                    Error: CustomOrderPaymentError.NotFound,
                    ErrorCode: "RECEIPT_LOAD_FAILED",
                    Message: "Payment was saved but receipt details could not be reloaded.");
            }

            var changeDue = command.PaymentMethod == "CASH"
                ? Math.Max(0m, command.CashReceived - receipt.AmountPaid)
                : 0m;

            return new(new FullPaymentConfirmationDto(
                receipt with { WasDuplicate = wasDuplicate },
                detail,
                command.CashReceived,
                changeDue,
                wasDuplicate));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            var msg = ex.MessageText ?? "Payment validation failed.";
            var code = msg.Contains(':') ? msg[..msg.IndexOf(':')].Trim() : "PAYMENT_ERROR";
            var cleanMsg = msg.Contains(':') ? msg[(msg.IndexOf(':') + 1)..].Trim() : msg;
            var errType = code switch
            {
                "ORDER_NOT_FOUND" => CustomOrderPaymentError.NotFound,
                "ORDER_CANCELLED" or "ALREADY_PAID" or "INSTALLMENT_ORDER_NOT_ALLOWED" => CustomOrderPaymentError.Conflict,
                _ => CustomOrderPaymentError.Validation
            };
            return new(Error: errType, ErrorCode: code, Message: cleanMsg);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            return new(
                Error: CustomOrderPaymentError.Conflict,
                ErrorCode: "DUPLICATE_PAYMENT",
                Message: "This payment submission has already been recorded.");
        }
    }

    public async Task<CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>> ConfirmDeliveryAsync(
        string sourceType,
        int sourceId,
        int actorId,
        string actorName,
        CancellationToken ct)
    {
        var src = (sourceType ?? string.Empty).Trim().ToUpperInvariant();
        if (src is not ("CUSTOM_ORDER" or "RETAIL_ORDER"))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_SOURCE_TYPE", Message: "Order source type must be CUSTOM_ORDER or RETAIL_ORDER.");

        var detail = await GetOrderDetailAsync(src, sourceId, ct);
        if (detail is null)
            return new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "ORDER_NOT_FOUND", Message: "Order not found.");

        if (detail.OrderStatus is "CANCELLED" or "VOIDED" or "REFUNDED")
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "ORDER_CANCELLED", Message: "Cannot confirm delivery for a cancelled, voided, or refunded order.");

        if (detail.RemainingBalance > 0m)
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "BALANCE_OUTSTANDING", Message: $"Settle the remaining balance of Rs. {detail.RemainingBalance:N2} before confirming delivery/collection.");

        if (detail.DeliveryConfirmed)
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "ALREADY_DELIVERED", Message: "Delivery / collection has already been confirmed for this order.");

        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            var updateSql = src == "CUSTOM_ORDER"
                ? """
                  UPDATE public.custom_orders
                  SET delivery_confirmed = TRUE,
                      delivery_confirmed_at = CURRENT_TIMESTAMP,
                      delivery_confirmed_by = @actorId
                  WHERE order_id = @id AND COALESCE(delivery_confirmed, FALSE) = FALSE;
                  """
                : """
                  UPDATE public.showroom_invoices
                  SET delivery_confirmed = TRUE,
                      delivery_confirmed_at = CURRENT_TIMESTAMP,
                      delivery_confirmed_by = @actorId
                  WHERE invoice_id = @id AND COALESCE(delivery_confirmed, FALSE) = FALSE;
                  """;

            await using (var cmd = new NpgsqlCommand(updateSql, conn, tx))
            {
                cmd.Parameters.Add("actorId", NpgsqlDbType.Integer).Value = actorId;
                cmd.Parameters.Add("id", NpgsqlDbType.Integer).Value = sourceId;
                var rows = await cmd.ExecuteNonQueryAsync(ct);
                if (rows == 0)
                {
                    await tx.RollbackAsync(ct);
                    return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "ALREADY_DELIVERED", Message: "Delivery / collection has already been confirmed.");
                }
            }

            var entityName = src == "CUSTOM_ORDER" ? "custom_orders" : "showroom_invoices";
            await using (var auditCmd = new NpgsqlCommand("""
                INSERT INTO public.audit_logs (user_id, action, entity_name, entity_id, new_values)
                VALUES (
                    @actorId,
                    'FULL_PAYMENT_DELIVERY_CONFIRMED',
                    @entityName,
                    @entityId,
                    jsonb_build_object(
                        'order_number', @orderNo,
                        'source_type', @sourceType,
                        'delivery_confirmed', TRUE,
                        'confirmed_by_name', @actorName
                    )
                );
                """, conn, tx))
            {
                auditCmd.Parameters.Add("actorId", NpgsqlDbType.Integer).Value = actorId;
                auditCmd.Parameters.Add("entityName", NpgsqlDbType.Varchar).Value = entityName;
                auditCmd.Parameters.Add("entityId", NpgsqlDbType.Integer).Value = sourceId;
                auditCmd.Parameters.Add("orderNo", NpgsqlDbType.Varchar).Value = detail.OrderNumber;
                auditCmd.Parameters.Add("sourceType", NpgsqlDbType.Varchar).Value = src;
                auditCmd.Parameters.Add("actorName", NpgsqlDbType.Varchar).Value = actorName;
                await auditCmd.ExecuteNonQueryAsync(ct);
            }

            var label = src == "CUSTOM_ORDER" ? "Custom Order" : "Non-Custom Order";
            await using (var notifyCmd = new NpgsqlCommand("""
                INSERT INTO public.owner_notifications (
                    actor_user_id, actor_name, action_type, entity_name, entity_id, message
                ) VALUES (
                    @actorId, @actorName, 'FULL_PAYMENT_DELIVERY_CONFIRMED', @entityName, @entityId, @msg
                );
                """, conn, tx))
            {
                notifyCmd.Parameters.Add("actorId", NpgsqlDbType.Integer).Value = actorId;
                notifyCmd.Parameters.Add("actorName", NpgsqlDbType.Varchar).Value = actorName;
                notifyCmd.Parameters.Add("entityName", NpgsqlDbType.Varchar).Value = entityName;
                notifyCmd.Parameters.Add("entityId", NpgsqlDbType.Integer).Value = sourceId;
                notifyCmd.Parameters.Add("msg", NpgsqlDbType.Text).Value =
                    $"{actorName} confirmed delivery / collection for {label} {detail.OrderNumber} ({detail.CustomerName}).";
                await notifyCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            var refreshed = await GetOrderDetailAsync(src, sourceId, ct);
            return refreshed is not null
                ? new(refreshed)
                : new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "ORDER_NOT_FOUND", Message: "Order could not be reloaded.");
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<CustomOrderPaymentReceiptDto?> GetReceiptByDepositIdAsync(int depositId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = """
            SELECT
                d.deposit_id,
                COALESCE(d.receipt_number, 'RCP-' || d.deposit_id::text) AS receipt_number,
                COALESCE(co.order_id, d.retail_invoice_id, 0) AS order_id,
                COALESCE(co.order_number, si.invoice_number, ia.retail_order_number, ia.agreement_number, 'ORD-' || d.deposit_id::text) AS order_number,
                COALESCE(co.quotation_id, ia.quotation_id, 0) AS quotation_id,
                COALESCE(q.quotation_number, co.order_number, si.invoice_number, ia.agreement_number) AS quotation_number,
                COALESCE(c.full_name, 'Walk-in Customer') AS customer_name,
                c.phone_number AS customer_phone,
                c.whatsapp_number AS customer_whatsapp,
                CASE
                    WHEN d.retail_invoice_id IS NOT NULL AND d.agreement_id IS NULL THEN
                        ROUND(GREATEST(COALESCE(NULLIF(si.subtotal_amount, 0), si.total_amount) - COALESCE(si.discount_amount, 0.00), si.total_amount), 2)
                    ELSE COALESCE(co.agreed_price, ia.final_installment_total, d.deposit_amount)
                END AS final_order_total,
                d.deposit_amount,
                CASE
                    WHEN d.retail_invoice_id IS NOT NULL AND d.agreement_id IS NULL THEN
                        GREATEST(0.00, ROUND(
                            GREATEST(COALESCE(NULLIF(si.subtotal_amount, 0), si.total_amount) - COALESCE(si.discount_amount, 0.00), si.total_amount)
                            - si.total_amount
                            - COALESCE((
                                SELECT SUM(d2.deposit_amount)
                                FROM public.order_deposits d2
                                WHERE d2.retail_invoice_id = d.retail_invoice_id
                                  AND d2.agreement_id IS NULL
                                  AND COALESCE(d2.payment_status, 'SUCCEEDED') = 'SUCCEEDED'
                            ), 0.00),
                        2))
                    ELSE COALESCE(ia.remaining_balance, co.remaining_balance, 0.00)
                END AS remaining_balance,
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
                COALESCE(co.payment_plan, si.payment_plan, CASE WHEN d.agreement_id IS NOT NULL THEN 'INSTALLMENTS' ELSE 'FULL' END) AS payment_plan
            FROM public.order_deposits d
            LEFT JOIN public.custom_orders co ON co.order_id = d.order_id
            LEFT JOIN public.installment_agreements ia ON ia.agreement_id = d.agreement_id
            LEFT JOIN public.showroom_invoices si ON si.invoice_id = COALESCE(ia.retail_invoice_id, d.retail_invoice_id)
            LEFT JOIN public.customers c ON c.customer_id = COALESCE(co.customer_id, ia.customer_id, si.customer_id)
            LEFT JOIN public.custom_quotations q ON q.quotation_id = COALESCE(co.quotation_id, ia.quotation_id)
            LEFT JOIN public.users u ON u.user_id = d.received_by
            LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
            WHERE d.deposit_id = @depositId;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("depositId", NpgsqlDbType.Integer).Value = depositId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;

        var proofKey = r.IsDBNull(21) ? null : r.GetString(21);
        var hasProof = !string.IsNullOrWhiteSpace(proofKey);
        return new CustomOrderPaymentReceiptDto(
            DepositId: r.GetInt32(0),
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
            ProofUrl: hasProof ? $"/api/full-payments/receipts/{depositId}/proof" : null,
            LinkedJobId: r.IsDBNull(22) ? null : r.GetInt32(22),
            LinkedJobTicketNo: r.IsDBNull(23) ? null : r.GetString(23),
            LinkedJobStage: r.IsDBNull(24) ? null : r.GetString(24),
            WhatsappStatus: r.GetString(25),
            WhatsappShareUrl: r.IsDBNull(26) ? null : r.GetString(26),
            WhatsappNotice: null,
            WasDuplicate: false,
            PaymentPlan: r.IsDBNull(27) ? null : r.GetString(27));
    }

    private static int ComputeProgressPercent(decimal total, decimal paid, string paymentStatus)
    {
        if (total <= 0m) return paymentStatus == "PAID" ? 100 : 0;
        if (paymentStatus == "VOIDED") return 0;
        return (int)Math.Clamp(Math.Round((paid / total) * 100m, MidpointRounding.AwayFromZero), 0m, 100m);
    }

    private static string FormatMethodLabel(string method) => method.ToUpperInvariant() switch
    {
        "BANK_TRANSFER" => "Bank Transfer",
        "CARD" => "Card",
        _ => "Cash"
    };

    private static string? BuildRetailWhatsAppUrl(
        string? rawPhone,
        string customerName,
        string invoiceNo,
        decimal paidNow,
        decimal remainingBalance,
        string methodLabel,
        string payStatus)
    {
        var digits = Regex.Replace(rawPhone ?? string.Empty, "[^0-9]", "");
        if (digits.StartsWith("0", StringComparison.Ordinal) && digits.Length == 10)
            digits = "94" + digits[1..];
        if (digits.Length < 9) return null;

        var msg = remainingBalance > 0m
            ? $"Wimalasiri Furniture — WoodFlow Retail Advance Receipt\n" +
              $"Hi {customerName}, thank you for your advance payment of Rs. {paidNow:N2} ({methodLabel}) for invoice {invoiceNo}.\n" +
              $"Remaining Balance: Rs. {remainingBalance:N2} ({payStatus})."
            : $"Wimalasiri Furniture — WoodFlow Retail Receipt\n" +
              $"Hi {customerName}, thank you for your full payment of Rs. {paidNow:N2} ({methodLabel}) for invoice {invoiceNo}.\n" +
              $"Remaining Balance: Rs. 0.00 (PAID).";
        return $"https://wa.me/{digits}?text={Uri.EscapeDataString(msg)}";
    }
}
