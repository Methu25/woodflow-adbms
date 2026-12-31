using System.Data;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;
using WoodFlow.Domain;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class PosCounterRepository(
    Database database,
    IInstallmentRepository? installmentRepository = null,
    ICustomOrderPaymentRepository? paymentRepository = null) : IPosCounterRepository
{
    private readonly SemaphoreSlim _schemaInitLock = new(1, 1);
    private bool _schemaInitialized;

    private async Task EnsureExtendedSchemaAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        if (_schemaInitialized) return;
        await _schemaInitLock.WaitAsync(ct);
        try
        {
            if (_schemaInitialized) return;

            const string sql = """
                ALTER TABLE public.finished_furniture
                    ADD COLUMN IF NOT EXISTS barcode VARCHAR(30),
                    ADD COLUMN IF NOT EXISTS min_reorder_level INT NOT NULL DEFAULT 3,
                    ADD COLUMN IF NOT EXISTS image_key VARCHAR(40) NOT NULL DEFAULT 'lounge',
                    ADD COLUMN IF NOT EXISTS cost_price DECIMAL(12,2);

                ALTER TABLE public.showroom_stock_movements
                    DROP CONSTRAINT IF EXISTS showroom_stock_movements_movement_type_check;
                ALTER TABLE public.showroom_stock_movements
                    ADD CONSTRAINT showroom_stock_movements_movement_type_check
                    CHECK (movement_type IN ('SHOWROOM_INTAKE', 'POS_SALE', 'WORKSHOP_COMPLETED', 'STOCK_CORRECTION', 'CUSTOM_DELIVERY', 'SHOWROOM_RETURN'));

                ALTER TABLE public.showroom_invoices
                    ADD COLUMN IF NOT EXISTS subtotal_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    ADD COLUMN IF NOT EXISTS discount_code VARCHAR(40),
                    ADD COLUMN IF NOT EXISTS discount_percent DECIMAL(5,2) NOT NULL DEFAULT 0.00,
                    ADD COLUMN IF NOT EXISTS discount_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    ADD COLUMN IF NOT EXISTS cash_received DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    ADD COLUMN IF NOT EXISTS change_due DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    ADD COLUMN IF NOT EXISTS payment_reference VARCHAR(60),
                    ADD COLUMN IF NOT EXISTS invoice_status VARCHAR(20) NOT NULL DEFAULT 'PAID',
                    ADD COLUMN IF NOT EXISTS is_custom_order_deposit BOOLEAN NOT NULL DEFAULT FALSE,
                    ADD COLUMN IF NOT EXISTS till_number VARCHAR(20) NOT NULL DEFAULT 'Till #01',
                    ADD COLUMN IF NOT EXISTS billed_by_name VARCHAR(100) NOT NULL DEFAULT 'Yohan Methusael E J',
                    ADD COLUMN IF NOT EXISTS void_reason TEXT,
                    ADD COLUMN IF NOT EXISTS voided_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
                    ADD COLUMN IF NOT EXISTS voided_at TIMESTAMP WITH TIME ZONE,
                    ADD COLUMN IF NOT EXISTS payment_plan VARCHAR(20) NOT NULL DEFAULT 'FULL',
                    ADD COLUMN IF NOT EXISTS idempotency_key VARCHAR(100),
                    ADD COLUMN IF NOT EXISTS delivery_confirmed BOOLEAN NOT NULL DEFAULT TRUE,
                    ADD COLUMN IF NOT EXISTS delivery_confirmed_at TIMESTAMP WITH TIME ZONE,
                    ADD COLUMN IF NOT EXISTS delivery_confirmed_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
                    ADD COLUMN IF NOT EXISTS proof_file_name VARCHAR(200),
                    ADD COLUMN IF NOT EXISTS proof_content_type VARCHAR(100),
                    ADD COLUMN IF NOT EXISTS proof_storage_key VARCHAR(200);

                ALTER TABLE public.showroom_invoice_items
                    ADD COLUMN IF NOT EXISTS item_name_snapshot VARCHAR(120),
                    ADD COLUMN IF NOT EXISTS sku_code_snapshot VARCHAR(30),
                    ADD COLUMN IF NOT EXISTS is_refunded BOOLEAN NOT NULL DEFAULT FALSE;

                CREATE TABLE IF NOT EXISTS public.cash_counter_transactions (
                    transaction_id BIGSERIAL PRIMARY KEY,
                    invoice_id INT REFERENCES public.showroom_invoices(invoice_id) ON DELETE SET NULL,
                    till_number VARCHAR(20) NOT NULL DEFAULT 'Till #01',
                    transaction_type VARCHAR(30) NOT NULL,
                    payment_mode VARCHAR(20) NOT NULL,
                    amount DECIMAL(12,2) NOT NULL,
                    cash_received DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    change_due DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    reference_code VARCHAR(60),
                    recorded_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
                    recorded_by_name VARCHAR(100) NOT NULL DEFAULT 'Yohan Methusael E J',
                    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
                );

                CREATE TABLE IF NOT EXISTS public.pos_till_sessions (
                    session_id SERIAL PRIMARY KEY,
                    session_date DATE NOT NULL UNIQUE,
                    till_number VARCHAR(20) NOT NULL DEFAULT 'Till #01',
                    opening_float DECIMAL(12,2) NOT NULL DEFAULT 25000.00,
                    opened_at VARCHAR(20) NOT NULL DEFAULT '08:30 AM',
                    notes_5000_count INT NOT NULL DEFAULT 5,
                    notes_1000_count INT NOT NULL DEFAULT 0,
                    notes_500_count INT NOT NULL DEFAULT 0,
                    notes_100_count INT NOT NULL DEFAULT 0,
                    coins_50_count INT NOT NULL DEFAULT 0,
                    coins_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    counted_cash_amount DECIMAL(12,2) NOT NULL DEFAULT 25000.00,
                    expected_cash_amount DECIMAL(12,2) NOT NULL DEFAULT 25000.00,
                    variance_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    gross_day_revenue DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    safe_deposit_cash DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    session_status VARCHAR(20) NOT NULL DEFAULT 'OPEN',
                    z_report_number VARCHAR(40),
                    closed_by_name VARCHAR(100),
                    verified_by_name VARCHAR(100),
                    closed_at TIMESTAMP WITH TIME ZONE
                );

                ALTER TABLE public.pos_till_sessions
                    ADD COLUMN IF NOT EXISTS coins_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00;

                CREATE SEQUENCE IF NOT EXISTS public.seq_pos_draft_number START WITH 1 INCREMENT BY 1;

                CREATE TABLE IF NOT EXISTS public.pos_draft_bills (
                    draft_id SERIAL PRIMARY KEY,
                    draft_number VARCHAR(30) NOT NULL UNIQUE,
                    draft_status VARCHAR(30) NOT NULL DEFAULT 'DRAFT',
                    approval_type VARCHAR(30) NOT NULL DEFAULT 'NONE',
                    customer_id INT REFERENCES public.customers(customer_id) ON DELETE SET NULL,
                    plan_type VARCHAR(20) NOT NULL DEFAULT 'FULL',
                    full_payment_mode VARCHAR(20) NOT NULL DEFAULT 'FULL',
                    custom_advance_amount DECIMAL(12,2),
                    discount_type VARCHAR(15) NOT NULL DEFAULT 'PERCENT',
                    discount_value DECIMAL(12,2) NOT NULL DEFAULT 0.00,
                    payment_mode VARCHAR(20) NOT NULL DEFAULT 'CASH',
                    items_json JSONB NOT NULL,
                    installment_json JSONB,
                    notes TEXT,
                    created_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
                    created_by_name VARCHAR(100) NOT NULL DEFAULT 'Showroom Staff',
                    updated_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
                    updated_by_name VARCHAR(100),
                    approved_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
                    approved_by_name VARCHAR(100),
                    approved_at TIMESTAMP WITH TIME ZONE,
                    approval_notes TEXT,
                    converted_invoice_id INT REFERENCES public.showroom_invoices(invoice_id) ON DELETE SET NULL,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                """;

            await using (var cmd = new NpgsqlCommand(sql, connection))
            {
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await SeedCustomersAndPosShowcaseIfEmptyAsync(connection, ct);
            _schemaInitialized = true;
        }
        finally
        {
            _schemaInitLock.Release();
        }
    }

    private static async Task SeedCustomersAndPosShowcaseIfEmptyAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        const string seedCustomers = """
            INSERT INTO public.customers (full_name, phone_number, whatsapp_number, delivery_address) VALUES
            ('Nimal Silva', '+94 77 123 4567', '+94 77 123 4567', 'Walk-in · Kottawa Showroom'),
            ('Kavinda Bandara', '077 842 1190', '077 842 1190', 'No. 18, High Level Road, Pannipitiya'),
            ('Sunethra J.', '071 553 9082', '071 553 9082', '42/B, Mattegoda Housing Scheme, Kottawa'),
            ('Dilshan M.', '076 910 3341', '076 910 3341', 'Walk-in · Kottawa Showroom'),
            ('Ceylon Timber Co.', '011 284 7720', '077 284 7720', 'Industrial Zone, Homagama'),
            ('Hasini Peiris', '077 612 4409', '077 612 4409', 'No. 9, Rukmalgama Road, Kottawa'),
            ('Roshan Silva', '075 339 8120', '075 339 8120', 'Walk-in · Kottawa Showroom'),
            ('Amaya Fernando', '077 998 2301', '077 998 2301', '74/1, Old Road, Maharagama')
            ON CONFLICT (phone_number) DO NOTHING;

            INSERT INTO public.finished_furniture (sku_code, barcode, item_name, category, retail_price, current_stock, min_reorder_level, image_key, is_active)
            VALUES ('FF-WAR-003', '8901245002024', 'Royal Arch 3-Door Teak Wardrobe', 'Bedroom', 145000.00, 0, 3, 'wardrobe', TRUE)
            ON CONFLICT (sku_code) DO NOTHING;
            """;

        await using var custCmd = new NpgsqlCommand(seedCustomers, connection);
        await custCmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ShowroomPosProduct>> ListProductsAsync(string? category, string? search, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        const string sql = """
            SELECT
                product_id,
                sku_code,
                COALESCE(barcode, '890124500' || LPAD(product_id::text, 4, '0')) AS barcode,
                item_name,
                category,
                retail_price,
                current_stock,
                COALESCE(min_reorder_level, 3) AS min_reorder_level,
                COALESCE(image_key, 'lounge') AS image_key,
                COALESCE(is_active, TRUE) AS is_active,
                cost_price
            FROM public.finished_furniture
            WHERE COALESCE(is_active, TRUE) = TRUE
            ORDER BY
                CASE WHEN current_stock > 0 THEN 0 ELSE 1 END,
                product_id ASC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<ShowroomPosProduct>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(new ShowroomPosProduct(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetDecimal(5),
                reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetString(8),
                reader.GetBoolean(9),
                reader.IsDBNull(10) ? null : reader.GetDecimal(10)));
        }

        return list;
    }

    public async Task<ShowroomPosProduct?> GetProductByIdAsync(int productId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        const string sql = """
            SELECT
                product_id,
                sku_code,
                COALESCE(barcode, '890124500' || LPAD(product_id::text, 4, '0')) AS barcode,
                item_name,
                category,
                retail_price,
                current_stock,
                COALESCE(min_reorder_level, 3) AS min_reorder_level,
                COALESCE(image_key, 'lounge') AS image_key,
                COALESCE(is_active, TRUE) AS is_active,
                cost_price
            FROM public.finished_furniture
            WHERE product_id = @id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", productId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        return new ShowroomPosProduct(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetDecimal(5),
            reader.GetInt32(6),
            reader.GetInt32(7),
            reader.GetString(8),
            reader.GetBoolean(9),
            reader.IsDBNull(10) ? null : reader.GetDecimal(10));
    }

    public async Task<IReadOnlyList<PosCustomerSummary>> ListCustomersAsync(string? search, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        const string sql = """
            SELECT customer_id, full_name, phone_number, whatsapp_number, delivery_address, created_at
            FROM public.customers
            WHERE (@search IS NULL OR full_name ILIKE '%' || @search || '%' OR phone_number ILIKE '%' || @search || '%')
            ORDER BY customer_id DESC
            LIMIT 50;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("search", NpgsqlDbType.Text, string.IsNullOrWhiteSpace(search) ? DBNull.Value : search.Trim());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<PosCustomerSummary>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(new PosCustomerSummary(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5)));
        }
        return list;
    }

    public async Task<PosCustomerSummary?> GetCustomerByIdAsync(int customerId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        const string sql = """
            SELECT customer_id, full_name, phone_number, whatsapp_number, delivery_address, created_at
            FROM public.customers
            WHERE customer_id = @id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", customerId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        return new PosCustomerSummary(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5));
    }

    public async Task<PosWriteResult<PosCustomerSummary>> CreateCustomerAsync(CreatePosCustomerRequest request, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        const string sql = """
            INSERT INTO public.customers (full_name, phone_number, whatsapp_number, delivery_address)
            VALUES (@name, @phone, @whatsapp, @address)
            RETURNING customer_id, full_name, phone_number, whatsapp_number, delivery_address, created_at;
            """;

        try
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("name", request.FullName);
            cmd.Parameters.AddWithValue("phone", request.PhoneNumber);
            cmd.Parameters.AddWithValue("whatsapp", NpgsqlDbType.Text, (object?)request.WhatsappNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue("address", NpgsqlDbType.Text, (object?)request.DeliveryAddress ?? DBNull.Value);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            return new(new PosCustomerSummary(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5)));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new(Error: PosWriteError.DuplicatePhone, Message: $"A customer with phone number '{request.PhoneNumber}' already exists.");
        }
    }

    public async Task<IReadOnlyList<PosActiveOrderSummary>> ListActiveOrdersAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        const string sql = """
            SELECT
                co.order_number,
                COALESCE(c.full_name, 'Walk-in Customer') AS customer_name,
                COALESCE(co.furniture_description, '') AS furniture_description,
                co.agreed_price,
                co.deposit_paid,
                COALESCE(co.order_status, 'DEPOSIT_PENDING') AS order_status
            FROM public.custom_orders co
            LEFT JOIN public.customers c ON c.customer_id = co.customer_id
            WHERE COALESCE(co.order_status, 'DEPOSIT_PENDING') NOT IN ('COMPLETED', 'CANCELLED')
            ORDER BY co.created_at DESC
            LIMIT 10;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<PosActiveOrderSummary>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(new PosActiveOrderSummary(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetDecimal(3),
                reader.GetDecimal(4),
                reader.GetString(5)));
        }
        return list;
    }

    public async Task<PosWriteResult<ShowroomInvoiceRecord>> CreateInvoiceAsync(
        int actorId,
        string actorName,
        PosComputedCheckout checkout,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            if (!string.IsNullOrWhiteSpace(checkout.IdempotencyKey))
            {
                await using var idemCmd = new NpgsqlCommand(
                    "SELECT invoice_id FROM public.showroom_invoices WHERE idempotency_key = @idem LIMIT 1;", conn, tx);
                idemCmd.Parameters.Add("idem", NpgsqlDbType.Varchar).Value = checkout.IdempotencyKey.Trim();
                var existingIdObj = await idemCmd.ExecuteScalarAsync(ct);
                if (existingIdObj is int existingId)
                {
                    await tx.CommitAsync(ct);
                    return new(await GetInvoiceByIdAsync(existingId, ct));
                }
            }

            await using var seqCmd = new NpgsqlCommand("""
                SELECT pg_advisory_xact_lock(3699901);
                SELECT COALESCE(
                    MAX(
                        CASE
                            WHEN invoice_number ~ '^INV-[0-9]{4}-[0-9]+$'
                            THEN SUBSTRING(invoice_number FROM '[0-9]+$')::INT
                            ELSE invoice_id
                        END
                    ),
                    890
                ) + 1
                FROM public.showroom_invoices;
                """, conn, tx);
            await using var seqReader = await seqCmd.ExecuteReaderAsync(ct);
            await seqReader.NextResultAsync(ct);
            await seqReader.ReadAsync(ct);
            var nextSeq = seqReader.GetInt32(0);
            await seqReader.CloseAsync();
            var invoiceNumber = $"INV-{DateTime.UtcNow.AddHours(5.5):yyyy}-{Math.Max(nextSeq, 891):D4}";

            const string insertInvoiceSql = """
                INSERT INTO public.showroom_invoices (
                    invoice_number, customer_id, subtotal_amount, discount_code, discount_percent,
                    discount_amount, total_amount, payment_mode, payment_reference,
                    cash_received, change_due, invoice_status, is_custom_order_deposit,
                    till_number, billed_by, billed_by_name, payment_plan, idempotency_key,
                    delivery_confirmed, delivery_confirmed_at,
                    proof_file_name, proof_content_type, proof_storage_key
                ) VALUES (
                    @invNo, @custId, @subtotal, @discCode, @discPct,
                    @discAmt, @total, @mode, @payRef,
                    @cashRecv, @changeDue, @status, @isDeposit,
                    @till, @billedBy, @billedByName, @paymentPlan, @idempotencyKey,
                    @deliveryConfirmed, CASE WHEN @deliveryConfirmed THEN CURRENT_TIMESTAMP ELSE NULL END,
                    @proofName, @proofMime, @proofKey
                )
                RETURNING invoice_id;
                """;

            int invoiceId;
            await using (var invCmd = new NpgsqlCommand(insertInvoiceSql, conn, tx))
            {
                invCmd.Parameters.AddWithValue("invNo", invoiceNumber);
                invCmd.Parameters.AddWithValue("custId", NpgsqlDbType.Integer, (object?)checkout.CustomerId ?? DBNull.Value);
                invCmd.Parameters.AddWithValue("subtotal", checkout.SubtotalAmount);
                invCmd.Parameters.AddWithValue("discCode", NpgsqlDbType.Text, (object?)checkout.DiscountCode ?? DBNull.Value);
                invCmd.Parameters.AddWithValue("discPct", checkout.DiscountPercent);
                invCmd.Parameters.AddWithValue("discAmt", checkout.DiscountAmount);
                invCmd.Parameters.AddWithValue("total", checkout.TotalAmount);
                invCmd.Parameters.AddWithValue("mode", checkout.PaymentMode);
                invCmd.Parameters.AddWithValue("payRef", NpgsqlDbType.Text, (object?)checkout.PaymentReference ?? DBNull.Value);
                invCmd.Parameters.AddWithValue("cashRecv", checkout.CashReceived);
                invCmd.Parameters.AddWithValue("changeDue", checkout.ChangeDue);
                invCmd.Parameters.AddWithValue("status", checkout.InvoiceStatus);
                invCmd.Parameters.AddWithValue("isDeposit", checkout.IsCustomOrderDeposit);
                invCmd.Parameters.AddWithValue("till", checkout.TillNumber);
                invCmd.Parameters.AddWithValue("billedBy", actorId);
                invCmd.Parameters.AddWithValue("billedByName", actorName);
                invCmd.Parameters.AddWithValue("paymentPlan", string.IsNullOrWhiteSpace(checkout.PaymentPlan) ? "FULL" : checkout.PaymentPlan);
                invCmd.Parameters.Add("idempotencyKey", NpgsqlDbType.Varchar).Value = string.IsNullOrWhiteSpace(checkout.IdempotencyKey) ? DBNull.Value : checkout.IdempotencyKey.Trim();
                invCmd.Parameters.AddWithValue("deliveryConfirmed", checkout.DeliveryConfirmed);
                invCmd.Parameters.Add("proofName", NpgsqlDbType.Varchar).Value = (object?)checkout.ProofFileName ?? DBNull.Value;
                invCmd.Parameters.Add("proofMime", NpgsqlDbType.Varchar).Value = (object?)checkout.ProofContentType ?? DBNull.Value;
                invCmd.Parameters.Add("proofKey", NpgsqlDbType.Varchar).Value = (object?)checkout.ProofStorageKey ?? DBNull.Value;
                invoiceId = Convert.ToInt32(await invCmd.ExecuteScalarAsync(ct));
            }

            const string insertLineSql = """
                INSERT INTO public.showroom_invoice_items (
                    invoice_id, product_id, quantity, unit_price, item_name_snapshot, sku_code_snapshot
                ) VALUES (
                    @invoiceId, @productId, @quantity, @unitPrice, @itemName, @skuCode
                );
                """;

            foreach (var line in checkout.Lines)
            {
                await using var lineCmd = new NpgsqlCommand(insertLineSql, conn, tx);
                lineCmd.Parameters.AddWithValue("invoiceId", invoiceId);
                lineCmd.Parameters.AddWithValue("productId", line.ProductId);
                lineCmd.Parameters.AddWithValue("quantity", line.Quantity);
                lineCmd.Parameters.AddWithValue("unitPrice", line.UnitPrice);
                lineCmd.Parameters.AddWithValue("itemName", line.ItemName);
                lineCmd.Parameters.AddWithValue("skuCode", line.SkuCode);
                await lineCmd.ExecuteNonQueryAsync(ct);
            }

            var txType = checkout.PaymentMode switch
            {
                PosPaymentModes.Card => "CARD_SALE",
                PosPaymentModes.BankTransfer => "BANK_TRANSFER_SALE",
                _ => "CASH_SALE"
            };

            const string insertLedgerSql = """
                INSERT INTO public.cash_counter_transactions (
                    invoice_id, till_number, transaction_type, payment_mode,
                    amount, cash_received, change_due, reference_code, recorded_by, recorded_by_name
                ) VALUES (
                    @invoiceId, @till, @txType, @mode,
                    @amount, @cashRecv, @changeDue, @refCode, @recordedBy, @recordedByName
                );
                """;

            await using (var ledgerCmd = new NpgsqlCommand(insertLedgerSql, conn, tx))
            {
                ledgerCmd.Parameters.AddWithValue("invoiceId", invoiceId);
                ledgerCmd.Parameters.AddWithValue("till", checkout.TillNumber);
                ledgerCmd.Parameters.AddWithValue("txType", txType);
                ledgerCmd.Parameters.AddWithValue("mode", checkout.PaymentMode);
                ledgerCmd.Parameters.AddWithValue("amount", checkout.TotalAmount);
                ledgerCmd.Parameters.AddWithValue("cashRecv", checkout.CashReceived);
                ledgerCmd.Parameters.AddWithValue("changeDue", checkout.ChangeDue);
                ledgerCmd.Parameters.AddWithValue("refCode", NpgsqlDbType.Text, (object?)(checkout.PaymentReference ?? invoiceNumber) ?? DBNull.Value);
                ledgerCmd.Parameters.AddWithValue("recordedBy", actorId);
                ledgerCmd.Parameters.AddWithValue("recordedByName", actorName);
                await ledgerCmd.ExecuteNonQueryAsync(ct);
            }

            if (checkout.DraftId is > 0)
            {
                await MarkDraftConvertedAsync(conn, tx, checkout.DraftId.Value, invoiceId, actorId, actorName, ct);
            }

            await tx.CommitAsync(ct);
            var created = await GetInvoiceByIdAsync(invoiceId, ct);
            return new(created);
        }
        catch (PostgresException ex) when (ex.MessageText.Contains("Insufficient showroom stock", StringComparison.OrdinalIgnoreCase))
        {
            await tx.RollbackAsync(ct);
            return new(
                Error: PosWriteError.InsufficientStock,
                Message: $"Database trigger trg_pos_stock_deduct aborted checkout: {ex.MessageText}");
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<PosWriteResult<PosInstallmentWriteRecord>> CreateInstallmentInvoiceAsync(
        int actorId,
        string actorName,
        PosComputedCheckout checkout,
        RegisterRetailInstallmentCommand installmentCommand,
        CancellationToken ct)
    {
        if (installmentRepository is null || paymentRepository is null)
            return new(Error: PosWriteError.Validation, Message: "Installment repositories are not configured.");

        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            // Idempotency check BEFORE inserting invoice or deducting stock
            if (!string.IsNullOrWhiteSpace(checkout.IdempotencyKey))
            {
                await using var idemCmd = new NpgsqlCommand("""
                    SELECT ia.retail_invoice_id, ia.agreement_id, d.deposit_id
                    FROM public.order_deposits d
                    JOIN public.installment_agreements ia ON ia.agreement_id = d.agreement_id
                    WHERE d.idempotency_key = @idem
                    LIMIT 1;
                    """, conn, tx);
                idemCmd.Parameters.Add("idem", NpgsqlDbType.Varchar).Value = checkout.IdempotencyKey.Trim();
                await using var ir = await idemCmd.ExecuteReaderAsync(ct);
                if (await ir.ReadAsync(ct))
                {
                    var exInvId = ir.IsDBNull(0) ? 0 : ir.GetInt32(0);
                    var exAgId = ir.GetInt32(1);
                    var exDepId = ir.GetInt32(2);
                    await ir.CloseAsync();
                    await tx.CommitAsync(ct);

                    var exInv = exInvId > 0 ? await GetInvoiceByIdAsync(exInvId, ct) : null;
                    var exAg = await installmentRepository.GetByAgreementIdAsync(exAgId, ct);
                    var exRec = await paymentRepository.GetByDepositIdAsync(exDepId, ct);
                    if (exInv is not null && exAg is not null && exRec is not null)
                        return new(new PosInstallmentWriteRecord(exInv, exAg, exRec with { WasDuplicate = true }, true));
                }
            }

            await using var seqCmd = new NpgsqlCommand("""
                SELECT pg_advisory_xact_lock(3699901);
                SELECT COALESCE(
                    MAX(
                        CASE
                            WHEN invoice_number ~ '^INV-[0-9]{4}-[0-9]+$'
                            THEN SUBSTRING(invoice_number FROM '[0-9]+$')::INT
                            ELSE invoice_id
                        END
                    ),
                    890
                ) + 1
                FROM public.showroom_invoices;
                """, conn, tx);
            await using var seqReader = await seqCmd.ExecuteReaderAsync(ct);
            await seqReader.NextResultAsync(ct);
            await seqReader.ReadAsync(ct);
            var nextSeq = seqReader.GetInt32(0);
            await seqReader.CloseAsync();
            var invoiceNumber = $"INV-{DateTime.UtcNow.AddHours(5.5):yyyy}-{Math.Max(nextSeq, 891):D4}";

            const string insertInvoiceSql = """
                INSERT INTO public.showroom_invoices (
                    invoice_number, customer_id, subtotal_amount, discount_code, discount_percent,
                    discount_amount, total_amount, payment_mode, payment_reference,
                    cash_received, change_due, invoice_status, is_custom_order_deposit,
                    till_number, billed_by, billed_by_name, payment_plan, idempotency_key,
                    delivery_confirmed, proof_file_name, proof_content_type, proof_storage_key
                ) VALUES (
                    @invNo, @custId, @subtotal, @discCode, @discPct,
                    @discAmt, @total, @mode, @payRef,
                    @cashRecv, @changeDue, @status, FALSE,
                    @till, @billedBy, @billedByName, 'INSTALLMENTS', @idempotencyKey,
                    FALSE, @proofName, @proofMime, @proofKey
                )
                RETURNING invoice_id;
                """;

            int invoiceId;
            await using (var invCmd = new NpgsqlCommand(insertInvoiceSql, conn, tx))
            {
                invCmd.Parameters.AddWithValue("invNo", invoiceNumber);
                invCmd.Parameters.AddWithValue("custId", NpgsqlDbType.Integer, (object?)checkout.CustomerId ?? DBNull.Value);
                invCmd.Parameters.AddWithValue("subtotal", checkout.SubtotalAmount);
                invCmd.Parameters.AddWithValue("discCode", NpgsqlDbType.Text, (object?)checkout.DiscountCode ?? DBNull.Value);
                invCmd.Parameters.AddWithValue("discPct", checkout.DiscountPercent);
                invCmd.Parameters.AddWithValue("discAmt", checkout.DiscountAmount);
                invCmd.Parameters.AddWithValue("total", checkout.TotalAmount);
                invCmd.Parameters.AddWithValue("mode", checkout.PaymentMode);
                invCmd.Parameters.AddWithValue("payRef", NpgsqlDbType.Text, (object?)checkout.PaymentReference ?? DBNull.Value);
                invCmd.Parameters.AddWithValue("cashRecv", checkout.CashReceived);
                invCmd.Parameters.AddWithValue("changeDue", checkout.ChangeDue);
                invCmd.Parameters.AddWithValue("status", checkout.InvoiceStatus);
                invCmd.Parameters.AddWithValue("till", checkout.TillNumber);
                invCmd.Parameters.AddWithValue("billedBy", actorId);
                invCmd.Parameters.AddWithValue("billedByName", actorName);
                invCmd.Parameters.Add("idempotencyKey", NpgsqlDbType.Varchar).Value = string.IsNullOrWhiteSpace(checkout.IdempotencyKey) ? DBNull.Value : checkout.IdempotencyKey.Trim();
                invCmd.Parameters.Add("proofName", NpgsqlDbType.Varchar).Value = (object?)checkout.ProofFileName ?? DBNull.Value;
                invCmd.Parameters.Add("proofMime", NpgsqlDbType.Varchar).Value = (object?)checkout.ProofContentType ?? DBNull.Value;
                invCmd.Parameters.Add("proofKey", NpgsqlDbType.Varchar).Value = (object?)checkout.ProofStorageKey ?? DBNull.Value;
                invoiceId = Convert.ToInt32(await invCmd.ExecuteScalarAsync(ct));
            }

            const string insertLineSql = """
                INSERT INTO public.showroom_invoice_items (
                    invoice_id, product_id, quantity, unit_price, item_name_snapshot, sku_code_snapshot
                ) VALUES (
                    @invoiceId, @productId, @quantity, @unitPrice, @itemName, @skuCode
                );
                """;

            foreach (var line in checkout.Lines)
            {
                await using var lineCmd = new NpgsqlCommand(insertLineSql, conn, tx);
                lineCmd.Parameters.AddWithValue("invoiceId", invoiceId);
                lineCmd.Parameters.AddWithValue("productId", line.ProductId);
                lineCmd.Parameters.AddWithValue("quantity", line.Quantity);
                lineCmd.Parameters.AddWithValue("unitPrice", line.UnitPrice);
                lineCmd.Parameters.AddWithValue("itemName", line.ItemName);
                lineCmd.Parameters.AddWithValue("skuCode", line.SkuCode);
                await lineCmd.ExecuteNonQueryAsync(ct);
            }

            var txType = checkout.PaymentMode switch
            {
                PosPaymentModes.Card => "CARD_SALE",
                PosPaymentModes.BankTransfer => "BANK_TRANSFER_SALE",
                _ => "CASH_SALE"
            };

            const string insertLedgerSql = """
                INSERT INTO public.cash_counter_transactions (
                    invoice_id, till_number, transaction_type, payment_mode,
                    amount, cash_received, change_due, reference_code, recorded_by, recorded_by_name
                ) VALUES (
                    @invoiceId, @till, @txType, @mode,
                    @amount, @cashRecv, @changeDue, @refCode, @recordedBy, @recordedByName
                );
                """;

            await using (var ledgerCmd = new NpgsqlCommand(insertLedgerSql, conn, tx))
            {
                ledgerCmd.Parameters.AddWithValue("invoiceId", invoiceId);
                ledgerCmd.Parameters.AddWithValue("till", checkout.TillNumber);
                ledgerCmd.Parameters.AddWithValue("txType", txType);
                ledgerCmd.Parameters.AddWithValue("mode", checkout.PaymentMode);
                ledgerCmd.Parameters.AddWithValue("amount", checkout.TotalAmount);
                ledgerCmd.Parameters.AddWithValue("cashRecv", checkout.CashReceived);
                ledgerCmd.Parameters.AddWithValue("changeDue", checkout.ChangeDue);
                ledgerCmd.Parameters.AddWithValue("refCode", NpgsqlDbType.Text, (object?)(checkout.PaymentReference ?? invoiceNumber) ?? DBNull.Value);
                ledgerCmd.Parameters.AddWithValue("recordedBy", actorId);
                ledgerCmd.Parameters.AddWithValue("recordedByName", actorName);
                await ledgerCmd.ExecuteNonQueryAsync(ct);
            }

            // Atomically register retail installment agreement inside the SAME transaction (no workshop job!)
            await using var instCmd = new NpgsqlCommand("public.sp_register_retail_installment_agreement", conn, tx)
            {
                CommandType = CommandType.StoredProcedure
            };
            instCmd.Parameters.Add("p_retail_invoice_id", NpgsqlDbType.Integer).Value = invoiceId;
            instCmd.Parameters.Add("p_retail_order_number", NpgsqlDbType.Varchar).Value = invoiceNumber;
            instCmd.Parameters.Add("p_customer_id", NpgsqlDbType.Integer).Value = installmentCommand.CustomerId;
            instCmd.Parameters.Add("p_original_bill_total", NpgsqlDbType.Numeric).Value = installmentCommand.OriginalBillTotal;
            instCmd.Parameters.Add("p_is_trusted_customer", NpgsqlDbType.Boolean).Value = installmentCommand.IsTrustedCustomer;
            instCmd.Parameters.Add("p_guarantor_name", NpgsqlDbType.Varchar).Value = installmentCommand.GuarantorName;
            instCmd.Parameters.Add("p_guarantor_phone", NpgsqlDbType.Varchar).Value = installmentCommand.GuarantorPhone;
            instCmd.Parameters.Add("p_guarantor_nic", NpgsqlDbType.Varchar).Value = installmentCommand.GuarantorNic;
            instCmd.Parameters.Add("p_guarantor_address", NpgsqlDbType.Text).Value = installmentCommand.GuarantorAddress;
            instCmd.Parameters.Add("p_guarantee_notes", NpgsqlDbType.Text).Value = (object?)installmentCommand.GuaranteeNotes ?? DBNull.Value;
            instCmd.Parameters.Add("p_collection_option", NpgsqlDbType.Varchar).Value = installmentCommand.CollectionOption;
            instCmd.Parameters.Add("p_installment_count", NpgsqlDbType.Integer).Value = installmentCommand.InstallmentCount;
            instCmd.Parameters.Add("p_charge_type", NpgsqlDbType.Varchar).Value = installmentCommand.ChargeType;
            instCmd.Parameters.Add("p_charge_value", NpgsqlDbType.Numeric).Value = installmentCommand.ChargeValue;
            instCmd.Parameters.Add("p_completion_discount_percent", NpgsqlDbType.Numeric).Value = (object?)installmentCommand.CompletionDiscountPercent ?? DBNull.Value;
            instCmd.Parameters.Add("p_due_dates", NpgsqlDbType.Array | NpgsqlDbType.Date).Value = installmentCommand.DueDates.ToArray();
            instCmd.Parameters.Add("p_initial_payment_amount", NpgsqlDbType.Numeric).Value = installmentCommand.InitialPaymentAmount;
            instCmd.Parameters.Add("p_initial_payment_method", NpgsqlDbType.Varchar).Value = installmentCommand.InitialPaymentMethod;
            instCmd.Parameters.Add("p_initial_receipt_reference", NpgsqlDbType.Varchar).Value = invoiceNumber;
            instCmd.Parameters.Add("p_idempotency_key", NpgsqlDbType.Varchar).Value = string.IsNullOrWhiteSpace(checkout.IdempotencyKey) ? DBNull.Value : checkout.IdempotencyKey.Trim();
            instCmd.Parameters.Add("p_actor_id", NpgsqlDbType.Integer).Value = actorId;
            instCmd.Parameters.Add("p_actor_name", NpgsqlDbType.Varchar).Value = actorName;

            var outAgreementId = instCmd.Parameters.Add(new NpgsqlParameter("p_agreement_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            instCmd.Parameters.Add(new NpgsqlParameter("p_agreement_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            var outDepositId = instCmd.Parameters.Add(new NpgsqlParameter("p_deposit_id", NpgsqlDbType.Integer) { Direction = ParameterDirection.Output });
            instCmd.Parameters.Add(new NpgsqlParameter("p_receipt_number", NpgsqlDbType.Varchar) { Direction = ParameterDirection.Output });
            var outWasDuplicate = instCmd.Parameters.Add(new NpgsqlParameter("p_was_duplicate", NpgsqlDbType.Boolean) { Direction = ParameterDirection.Output });

            await instCmd.ExecuteNonQueryAsync(ct);

            var agreementId = Convert.ToInt32(outAgreementId.Value);
            var depositId = Convert.ToInt32(outDepositId.Value);
            var wasDuplicate = outWasDuplicate.Value is bool b && b;

            if (!wasDuplicate && !string.IsNullOrWhiteSpace(checkout.ProofStorageKey))
            {
                await using var proofUpd = new NpgsqlCommand("""
                    UPDATE public.order_deposits
                    SET proof_file_name = @pName,
                        proof_content_type = @pMime,
                        proof_storage_key = @pKey
                    WHERE deposit_id = @depId;
                    """, conn, tx);
                proofUpd.Parameters.Add("pName", NpgsqlDbType.Varchar).Value = (object?)checkout.ProofFileName ?? DBNull.Value;
                proofUpd.Parameters.Add("pMime", NpgsqlDbType.Varchar).Value = (object?)checkout.ProofContentType ?? DBNull.Value;
                proofUpd.Parameters.Add("pKey", NpgsqlDbType.Varchar).Value = checkout.ProofStorageKey;
                proofUpd.Parameters.Add("depId", NpgsqlDbType.Integer).Value = depositId;
                await proofUpd.ExecuteNonQueryAsync(ct);
            }

            if (!wasDuplicate && !string.IsNullOrWhiteSpace(checkout.GuaranteeStorageKey))
            {
                await using var guarUpd = new NpgsqlCommand("""
                    UPDATE public.installment_agreements
                    SET guarantee_file_name = @gName,
                        guarantee_content_type = @gMime,
                        guarantee_storage_key = @gKey
                    WHERE agreement_id = @agId;
                    """, conn, tx);
                guarUpd.Parameters.Add("gName", NpgsqlDbType.Varchar).Value = (object?)checkout.GuaranteeFileName ?? DBNull.Value;
                guarUpd.Parameters.Add("gMime", NpgsqlDbType.Varchar).Value = (object?)checkout.GuaranteeContentType ?? DBNull.Value;
                guarUpd.Parameters.Add("gKey", NpgsqlDbType.Varchar).Value = checkout.GuaranteeStorageKey;
                guarUpd.Parameters.Add("agId", NpgsqlDbType.Integer).Value = agreementId;
                await guarUpd.ExecuteNonQueryAsync(ct);
            }

            if (checkout.DraftId is > 0)
            {
                await MarkDraftConvertedAsync(conn, tx, checkout.DraftId.Value, invoiceId, actorId, actorName, ct);
            }

            await tx.CommitAsync(ct);

            var createdInv = await GetInvoiceByIdAsync(invoiceId, ct);
            var createdAg = await installmentRepository.GetByAgreementIdAsync(agreementId, ct);
            var createdRec = await paymentRepository.GetByDepositIdAsync(depositId, ct);
            if (createdInv is null || createdAg is null || createdRec is null)
                return new(Error: PosWriteError.NotFound, Message: "Installment checkout committed, but confirmation details could not be reloaded.");

            return new(new PosInstallmentWriteRecord(createdInv, createdAg, createdRec with { WasDuplicate = wasDuplicate }, wasDuplicate));
        }
        catch (PostgresException ex) when (ex.MessageText.Contains("Insufficient showroom stock", StringComparison.OrdinalIgnoreCase))
        {
            await tx.RollbackAsync(ct);
            return new(
                Error: PosWriteError.InsufficientStock,
                Message: $"Database trigger trg_pos_stock_deduct aborted installment checkout: {ex.MessageText}");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            var msg = ex.MessageText ?? "Installment validation failed.";
            var cleanMsg = msg.Contains(':') ? msg[(msg.IndexOf(':') + 1)..].Trim() : msg;
            return new(Error: PosWriteError.Validation, Message: cleanMsg);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            return new(Error: PosWriteError.Validation, Message: "Duplicate retail installment submission detected.");
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<ShowroomInvoiceRecord>> ListInvoicesAsync(
        string? search,
        string? paymentMode,
        DateOnly? date,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        const string sql = """
            SELECT
                si.invoice_id,
                si.invoice_number,
                si.customer_id,
                COALESCE(c.full_name, 'Walk-in Customer') AS customer_name,
                COALESCE(c.phone_number, '+94 77 000 0000') AS customer_phone,
                c.delivery_address,
                COALESCE(NULLIF(si.subtotal_amount, 0), si.total_amount) AS subtotal_amount,
                si.discount_code,
                COALESCE(si.discount_percent, 0) AS discount_percent,
                COALESCE(si.discount_amount, 0) AS discount_amount,
                si.total_amount,
                si.payment_mode,
                si.payment_reference,
                COALESCE(NULLIF(si.cash_received, 0), si.total_amount) AS cash_received,
                COALESCE(si.change_due, 0) AS change_due,
                COALESCE(si.invoice_status, 'PAID') AS invoice_status,
                COALESCE(si.is_custom_order_deposit, FALSE) AS is_custom_order_deposit,
                COALESCE(si.till_number, 'Till #01') AS till_number,
                si.billed_by,
                COALESCE(u.full_name, si.billed_by_name, 'Yohan Methusael E J') AS billed_by_name,
                si.invoice_date,
                si.void_reason,
                si.voided_at,
                COALESCE(si.delivery_confirmed, TRUE) AS delivery_confirmed,
                si.proof_file_name,
                si.proof_content_type,
                si.proof_storage_key,
                COALESCE(si.payment_plan, 'FULL') AS payment_plan,
                COALESCE(dep.extra_count, 0)::INT AS extra_deposit_count,
                COALESCE(dep.extra_paid, 0.00) AS extra_deposits_paid,
                ia.agreement_number AS linked_installment_agreement_number
            FROM public.showroom_invoices si
            LEFT JOIN public.customers c ON c.customer_id = si.customer_id
            LEFT JOIN public.users u ON u.user_id = si.billed_by
            LEFT JOIN LATERAL (
                SELECT COUNT(*)::INT AS extra_count, COALESCE(SUM(d.deposit_amount), 0.00) AS extra_paid
                FROM public.order_deposits d
                WHERE d.retail_invoice_id = si.invoice_id
                  AND d.agreement_id IS NULL
                  AND COALESCE(d.payment_status, 'SUCCEEDED') = 'SUCCEEDED'
            ) dep ON TRUE
            LEFT JOIN public.installment_agreements ia
              ON ia.retail_invoice_id = si.invoice_id AND ia.agreement_status = 'ACTIVE'
            WHERE (@search IS NULL
                   OR si.invoice_number ILIKE '%' || @search || '%'
                   OR COALESCE(c.full_name, 'Walk-in Customer') ILIKE '%' || @search || '%'
                   OR COALESCE(c.phone_number, '') ILIKE '%' || @search || '%')
              AND (@mode IS NULL OR si.payment_mode = @mode)
              AND (@saleDate IS NULL OR DATE(si.invoice_date AT TIME ZONE 'Asia/Colombo') = @saleDate)
            ORDER BY si.invoice_date DESC, si.invoice_id DESC
            LIMIT 100;
            """;

        string? normalizedMode = string.IsNullOrWhiteSpace(paymentMode) || paymentMode.Equals("ALL", StringComparison.OrdinalIgnoreCase)
            ? null
            : paymentMode.Trim().ToUpperInvariant();

        var headers = new List<(
            int Id, string Number, int? CustId, string CustName, string CustPhone, string? CustAddr,
            decimal Subtotal, string? DiscCode, decimal DiscPct, decimal DiscAmt, decimal Total,
            string Mode, string? PayRef, decimal CashRecv, decimal Change, string Status,
            bool IsDeposit, string Till, int? BilledBy, string BilledByName, DateTimeOffset Date,
            string? VoidReason, DateTimeOffset? VoidedAt, bool DeliveryConfirmed,
            string? ProofName, string? ProofMime, string? ProofKey, string PaymentPlan,
            int ExtraCount, decimal ExtraPaid, string? LinkedAgreement)>();

        await using (var cmd = new NpgsqlCommand(sql, conn))
        {
            cmd.Parameters.AddWithValue("search", NpgsqlDbType.Text, string.IsNullOrWhiteSpace(search) ? DBNull.Value : search.Trim());
            cmd.Parameters.AddWithValue("mode", NpgsqlDbType.Text, (object?)normalizedMode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("saleDate", NpgsqlDbType.Date, date.HasValue ? date.Value : DBNull.Value);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                headers.Add((
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.GetDecimal(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.GetDecimal(8),
                    reader.GetDecimal(9),
                    reader.GetDecimal(10),
                    reader.GetString(11),
                    reader.IsDBNull(12) ? null : reader.GetString(12),
                    reader.GetDecimal(13),
                    reader.GetDecimal(14),
                    reader.GetString(15),
                    reader.GetBoolean(16),
                    reader.GetString(17),
                    reader.IsDBNull(18) ? null : reader.GetInt32(18),
                    reader.GetString(19),
                    reader.GetFieldValue<DateTimeOffset>(20),
                    reader.IsDBNull(21) ? null : reader.GetString(21),
                    reader.IsDBNull(22) ? null : reader.GetFieldValue<DateTimeOffset>(22),
                    reader.GetBoolean(23),
                    reader.IsDBNull(24) ? null : reader.GetString(24),
                    reader.IsDBNull(25) ? null : reader.GetString(25),
                    reader.IsDBNull(26) ? null : reader.GetString(26),
                    reader.GetString(27),
                    reader.GetInt32(28),
                    reader.GetDecimal(29),
                    reader.IsDBNull(30) ? null : reader.GetString(30)));
            }
        }

        if (headers.Count == 0) return [];

        var linesByInvoice = await LoadLinesByInvoiceIdsAsync(conn, headers.Select(h => h.Id).ToArray(), ct);
        return headers.Select(h => new ShowroomInvoiceRecord(
            h.Id, h.Number, h.CustId, h.CustName, h.CustPhone, h.CustAddr,
            h.Subtotal, h.DiscCode, h.DiscPct, h.DiscAmt, h.Total,
            h.Mode, h.PayRef, h.CashRecv, h.Change, h.Status,
            h.IsDeposit, h.Till, h.BilledBy, h.BilledByName, h.Date,
            h.VoidReason, h.VoidedAt,
            linesByInvoice.GetValueOrDefault(h.Id) ?? [],
            h.DeliveryConfirmed, h.ProofName, h.ProofMime, h.ProofKey,
            h.PaymentPlan, h.ExtraCount, h.ExtraPaid, h.LinkedAgreement)).ToList();
    }

    public async Task<ShowroomInvoiceRecord?> GetInvoiceByIdAsync(int invoiceId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        const string sql = """
            SELECT
                si.invoice_id,
                si.invoice_number,
                si.customer_id,
                COALESCE(c.full_name, 'Walk-in Customer') AS customer_name,
                COALESCE(c.phone_number, '+94 77 000 0000') AS customer_phone,
                c.delivery_address,
                COALESCE(NULLIF(si.subtotal_amount, 0), si.total_amount) AS subtotal_amount,
                si.discount_code,
                COALESCE(si.discount_percent, 0) AS discount_percent,
                COALESCE(si.discount_amount, 0) AS discount_amount,
                si.total_amount,
                si.payment_mode,
                si.payment_reference,
                COALESCE(NULLIF(si.cash_received, 0), si.total_amount) AS cash_received,
                COALESCE(si.change_due, 0) AS change_due,
                COALESCE(si.invoice_status, 'PAID') AS invoice_status,
                COALESCE(si.is_custom_order_deposit, FALSE) AS is_custom_order_deposit,
                COALESCE(si.till_number, 'Till #01') AS till_number,
                si.billed_by,
                COALESCE(u.full_name, si.billed_by_name, 'Yohan Methusael E J') AS billed_by_name,
                si.invoice_date,
                si.void_reason,
                si.voided_at,
                COALESCE(si.delivery_confirmed, TRUE) AS delivery_confirmed,
                si.proof_file_name,
                si.proof_content_type,
                si.proof_storage_key,
                COALESCE(si.payment_plan, 'FULL') AS payment_plan,
                COALESCE(dep.extra_count, 0)::INT AS extra_deposit_count,
                COALESCE(dep.extra_paid, 0.00) AS extra_deposits_paid,
                ia.agreement_number AS linked_installment_agreement_number
            FROM public.showroom_invoices si
            LEFT JOIN public.customers c ON c.customer_id = si.customer_id
            LEFT JOIN public.users u ON u.user_id = si.billed_by
            LEFT JOIN LATERAL (
                SELECT COUNT(*)::INT AS extra_count, COALESCE(SUM(d.deposit_amount), 0.00) AS extra_paid
                FROM public.order_deposits d
                WHERE d.retail_invoice_id = si.invoice_id
                  AND d.agreement_id IS NULL
                  AND COALESCE(d.payment_status, 'SUCCEEDED') = 'SUCCEEDED'
            ) dep ON TRUE
            LEFT JOIN public.installment_agreements ia
              ON ia.retail_invoice_id = si.invoice_id AND ia.agreement_status = 'ACTIVE'
            WHERE si.invoice_id = @id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", invoiceId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var id = reader.GetInt32(0);
        var number = reader.GetString(1);
        var custId = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2);
        var custName = reader.GetString(3);
        var custPhone = reader.GetString(4);
        var custAddr = reader.IsDBNull(5) ? null : reader.GetString(5);
        var subtotal = reader.GetDecimal(6);
        var discCode = reader.IsDBNull(7) ? null : reader.GetString(7);
        var discPct = reader.GetDecimal(8);
        var discAmt = reader.GetDecimal(9);
        var total = reader.GetDecimal(10);
        var mode = reader.GetString(11);
        var payRef = reader.IsDBNull(12) ? null : reader.GetString(12);
        var cashRecv = reader.GetDecimal(13);
        var change = reader.GetDecimal(14);
        var status = reader.GetString(15);
        var isDeposit = reader.GetBoolean(16);
        var till = reader.GetString(17);
        var billedBy = reader.IsDBNull(18) ? (int?)null : reader.GetInt32(18);
        var billedByName = reader.GetString(19);
        var date = reader.GetFieldValue<DateTimeOffset>(20);
        var voidReason = reader.IsDBNull(21) ? null : reader.GetString(21);
        var voidedAt = reader.IsDBNull(22) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(22);
        var deliveryConfirmed = reader.GetBoolean(23);
        var proofName = reader.IsDBNull(24) ? null : reader.GetString(24);
        var proofMime = reader.IsDBNull(25) ? null : reader.GetString(25);
        var proofKey = reader.IsDBNull(26) ? null : reader.GetString(26);
        var paymentPlan = reader.GetString(27);
        var extraCount = reader.GetInt32(28);
        var extraPaid = reader.GetDecimal(29);
        var linkedAg = reader.IsDBNull(30) ? null : reader.GetString(30);
        await reader.CloseAsync();

        var lines = await LoadLinesByInvoiceIdsAsync(conn, [id], ct);
        return new ShowroomInvoiceRecord(
            id, number, custId, custName, custPhone, custAddr,
            subtotal, discCode, discPct, discAmt, total,
            mode, payRef, cashRecv, change, status,
            isDeposit, till, billedBy, billedByName, date,
            voidReason, voidedAt, lines.GetValueOrDefault(id) ?? [], deliveryConfirmed,
            proofName, proofMime, proofKey, paymentPlan, extraCount, extraPaid, linkedAg);
    }

    public async Task<PosWriteResult<ShowroomInvoiceRecord>> VoidOrRefundInvoiceAsync(
        int actorId,
        string actorName,
        int invoiceId,
        string reason,
        IReadOnlyCollection<int>? itemIds,
        CancellationToken ct)
    {
        var existing = await GetInvoiceByIdAsync(invoiceId, ct);
        if (existing is null)
            return new(Error: PosWriteError.NotFound, Message: "Invoice not found.");

        if (existing.InvoiceStatus == PosInvoiceStatuses.Voided ||
            (existing.Items.Count > 0 && existing.Items.All(i => i.IsRefunded)))
        {
            return new(Error: PosWriteError.AlreadyVoided, Message: $"Invoice #{existing.InvoiceNumber} has already been fully {existing.InvoiceStatus.ToLowerInvariant()}.");
        }

        if (!string.IsNullOrWhiteSpace(existing.LinkedInstallmentAgreementNumber))
        {
            return new(
                Error: PosWriteError.AlreadyVoided,
                Message: $"Invoice #{existing.InvoiceNumber} is linked to active installment agreement {existing.LinkedInstallmentAgreementNumber}. Cancel the installment agreement in Universal Installment Payments first.");
        }

        var activeLines = existing.Items.Where(i => !i.IsRefunded).ToList();
        var targetLines = itemIds is { Count: > 0 }
            ? activeLines.Where(i => itemIds.Contains(i.ItemId)).ToList()
            : activeLines;

        if (targetLines.Count == 0)
            return new(Error: PosWriteError.Validation, Message: "Select at least one non-refunded line item to void or return.");

        var isFullVoid = existing.InvoiceStatus != PosInvoiceStatuses.Refunded && targetLines.Count == existing.Items.Count;

        if (existing.ExtraDepositsPaid > 0m && !isFullVoid)
        {
            return new(
                Error: PosWriteError.AlreadyVoided,
                Message: $"Partial line-item refund is disabled after additional Full Payments receipts exist on #{existing.InvoiceNumber}. Perform a full void to refund the cumulative Rs. {(existing.TotalAmount + existing.ExtraDepositsPaid):N2}.");
        }

        var newStatus = isFullVoid ? PosInvoiceStatuses.Voided : PosInvoiceStatuses.Refunded;

        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            foreach (var line in targetLines)
            {
                await using var stockCmd = new NpgsqlCommand(
                    "SELECT current_stock FROM public.finished_furniture WHERE product_id = @pid FOR UPDATE;", conn, tx);
                stockCmd.Parameters.AddWithValue("pid", line.ProductId);
                var stockBefore = Convert.ToInt32(await stockCmd.ExecuteScalarAsync(ct));
                var stockAfter = stockBefore + line.Quantity;

                await using (var updStock = new NpgsqlCommand(
                    "UPDATE public.finished_furniture SET current_stock = @after WHERE product_id = @pid;", conn, tx))
                {
                    updStock.Parameters.AddWithValue("after", stockAfter);
                    updStock.Parameters.AddWithValue("pid", line.ProductId);
                    await updStock.ExecuteNonQueryAsync(ct);
                }

                await using (var movCmd = new NpgsqlCommand("""
                    INSERT INTO public.showroom_stock_movements (
                        product_id, movement_type, quantity_changed, stock_before, stock_after, reference_id, performed_by
                    ) VALUES (
                        @pid, 'SHOWROOM_RETURN', @qty, @before, @after, @refId, @actor
                    );
                    """, conn, tx))
                {
                    movCmd.Parameters.AddWithValue("pid", line.ProductId);
                    movCmd.Parameters.AddWithValue("qty", line.Quantity);
                    movCmd.Parameters.AddWithValue("before", stockBefore);
                    movCmd.Parameters.AddWithValue("after", stockAfter);
                    movCmd.Parameters.AddWithValue("refId", $"VOID-{existing.InvoiceNumber}");
                    movCmd.Parameters.AddWithValue("actor", actorId);
                    await movCmd.ExecuteNonQueryAsync(ct);
                }

                await using (var markLine = new NpgsqlCommand(
                    "UPDATE public.showroom_invoice_items SET is_refunded = TRUE WHERE item_id = @itemId;", conn, tx))
                {
                    markLine.Parameters.AddWithValue("itemId", line.ItemId);
                    await markLine.ExecuteNonQueryAsync(ct);
                }
            }

            var refundRatio = existing.SubtotalAmount > 0m
                ? targetLines.Sum(l => l.Subtotal) / existing.SubtotalAmount
                : 1m;
            var refundAmount = isFullVoid
                ? existing.TotalAmount + existing.ExtraDepositsPaid
                : Math.Round(existing.TotalAmount * refundRatio, 2, MidpointRounding.AwayFromZero);

            await using (var updInv = new NpgsqlCommand("""
                UPDATE public.showroom_invoices
                SET invoice_status = @status,
                    void_reason = @reason,
                    voided_by = @actor,
                    voided_at = CURRENT_TIMESTAMP
                WHERE invoice_id = @id;
                """, conn, tx))
            {
                updInv.Parameters.AddWithValue("status", newStatus);
                updInv.Parameters.AddWithValue("reason", reason);
                updInv.Parameters.AddWithValue("actor", actorId);
                updInv.Parameters.AddWithValue("id", invoiceId);
                await updInv.ExecuteNonQueryAsync(ct);
            }

            await using (var ledgerCmd = new NpgsqlCommand("""
                INSERT INTO public.cash_counter_transactions (
                    invoice_id, till_number, transaction_type, payment_mode,
                    amount, reference_code, recorded_by, recorded_by_name
                ) VALUES (
                    @id, @till, 'VOID_REFUND', @mode,
                    @amount, @refCode, @actor, @actorName
                );
                """, conn, tx))
            {
                ledgerCmd.Parameters.AddWithValue("id", invoiceId);
                ledgerCmd.Parameters.AddWithValue("till", existing.TillNumber);
                ledgerCmd.Parameters.AddWithValue("mode", existing.PaymentMode);
                ledgerCmd.Parameters.AddWithValue("amount", -refundAmount);
                ledgerCmd.Parameters.AddWithValue("refCode", $"VOID-{existing.InvoiceNumber}");
                ledgerCmd.Parameters.AddWithValue("actor", actorId);
                ledgerCmd.Parameters.AddWithValue("actorName", actorName);
                await ledgerCmd.ExecuteNonQueryAsync(ct);
            }

            var oldJson = JsonSerializer.Serialize(new { status = existing.InvoiceStatus, totalAmount = existing.TotalAmount });
            var newJson = JsonSerializer.Serialize(new { status = newStatus, refundAmount, reason, restoredUnits = targetLines.Sum(l => l.Quantity) });

            await using (var auditCmd = new NpgsqlCommand("""
                INSERT INTO public.audit_logs (user_id, action, entity_name, entity_id, old_values, new_values)
                VALUES (@actor, @action, 'showroom_invoices', @id, @old::jsonb, @new::jsonb);
                """, conn, tx))
            {
                auditCmd.Parameters.AddWithValue("actor", actorId);
                auditCmd.Parameters.AddWithValue("action", isFullVoid ? "POS_INVOICE_VOIDED" : "POS_INVOICE_REFUNDED");
                auditCmd.Parameters.AddWithValue("id", invoiceId);
                auditCmd.Parameters.AddWithValue("old", oldJson);
                auditCmd.Parameters.AddWithValue("new", newJson);
                await auditCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return new(await GetInvoiceByIdAsync(invoiceId, ct));
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<PosTillSessionRecord> GetTillSessionAsync(DateOnly date, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);
        return await ReadOrCreateTillSessionAsync(conn, date, ct);
    }

    public async Task<PosTillSessionRecord> SaveTillCountAsync(int actorId, DateOnly date, TillDenominationRequest request, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        var session = await ReadOrCreateTillSessionAsync(conn, date, ct);
        var normalizedCoins = Math.Round(request.CoinsAmount, 2, MidpointRounding.AwayFromZero);
        var counted = CounterReceiptService.ComputeCountedCash(
            request.Notes5000Count, request.Notes1000Count, request.Notes500Count, request.Notes100Count, request.Coins50Count, normalizedCoins);
        var variance = counted - session.ExpectedCashAmount;

        const string sql = """
            UPDATE public.pos_till_sessions
            SET notes_5000_count = @n5000,
                notes_1000_count = @n1000,
                notes_500_count = @n500,
                notes_100_count = @n100,
                coins_50_count = @c50,
                coins_amount = @coinsAmount,
                counted_cash_amount = @counted,
                expected_cash_amount = @expected,
                variance_amount = @variance,
                gross_day_revenue = @gross,
                safe_deposit_cash = @safeDeposit
            WHERE session_date = @date;
            """;

        await using var tx = await conn.BeginTransactionAsync(ct);
        await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);
        await using (var cmd = new NpgsqlCommand(sql, conn, tx))
        {
            cmd.Parameters.AddWithValue("n5000", request.Notes5000Count);
            cmd.Parameters.AddWithValue("n1000", request.Notes1000Count);
            cmd.Parameters.AddWithValue("n500", request.Notes500Count);
            cmd.Parameters.AddWithValue("n100", request.Notes100Count);
            cmd.Parameters.AddWithValue("c50", request.Coins50Count);
            cmd.Parameters.AddWithValue("coinsAmount", normalizedCoins);
            cmd.Parameters.AddWithValue("counted", counted);
            cmd.Parameters.AddWithValue("expected", session.ExpectedCashAmount);
            cmd.Parameters.AddWithValue("variance", variance);
            cmd.Parameters.AddWithValue("gross", session.GrossDayRevenue);
            cmd.Parameters.AddWithValue("safeDeposit", Math.Max(0m, counted - session.OpeningFloat));
            cmd.Parameters.AddWithValue("date", NpgsqlDbType.Date, date);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);

        return await ReadOrCreateTillSessionAsync(conn, date, ct);
    }

    public async Task<PosWriteResult<PosTillSessionRecord>> CloseTillDayAsync(
        int actorId,
        string actorName,
        DateOnly date,
        CloseTillDayRequest request,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        var session = await ReadOrCreateTillSessionAsync(conn, date, ct);
        if (string.Equals(session.SessionStatus, "CLOSED", StringComparison.OrdinalIgnoreCase))
            return new(Error: PosWriteError.TillClosed, Message: $"Register {session.TillNumber} is already closed for {date:yyyy-MM-dd}.");

        var normalizedCoins = Math.Round(request.CoinsAmount, 2, MidpointRounding.AwayFromZero);
        var counted = CounterReceiptService.ComputeCountedCash(
            request.Notes5000Count, request.Notes1000Count, request.Notes500Count, request.Notes100Count, request.Coins50Count, normalizedCoins);
        var variance = counted - session.ExpectedCashAmount;
        var safeDeposit = Math.Max(0m, counted - session.OpeningFloat);
        var zReportNo = $"ZR-{date:yyyy-MMdd}-01";
        var verifier = string.IsNullOrWhiteSpace(request.VerifiedByName) ? "Wimalasiri (Owner)" : request.VerifiedByName.Trim();

        const string sql = """
            UPDATE public.pos_till_sessions
            SET notes_5000_count = @n5000,
                notes_1000_count = @n1000,
                notes_500_count = @n500,
                notes_100_count = @n100,
                coins_50_count = @c50,
                coins_amount = @coinsAmount,
                counted_cash_amount = @counted,
                expected_cash_amount = @expected,
                variance_amount = @variance,
                gross_day_revenue = @gross,
                safe_deposit_cash = @safeDeposit,
                session_status = 'CLOSED',
                z_report_number = @zReport,
                closed_by_name = @closedBy,
                verified_by_name = @verifiedBy,
                closed_at = CURRENT_TIMESTAMP
            WHERE session_date = @date;
            """;

        await using var tx = await conn.BeginTransactionAsync(ct);
        await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);
        await using (var cmd = new NpgsqlCommand(sql, conn, tx))
        {
            cmd.Parameters.AddWithValue("n5000", request.Notes5000Count);
            cmd.Parameters.AddWithValue("n1000", request.Notes1000Count);
            cmd.Parameters.AddWithValue("n500", request.Notes500Count);
            cmd.Parameters.AddWithValue("n100", request.Notes100Count);
            cmd.Parameters.AddWithValue("c50", request.Coins50Count);
            cmd.Parameters.AddWithValue("coinsAmount", normalizedCoins);
            cmd.Parameters.AddWithValue("counted", counted);
            cmd.Parameters.AddWithValue("expected", session.ExpectedCashAmount);
            cmd.Parameters.AddWithValue("variance", variance);
            cmd.Parameters.AddWithValue("gross", session.GrossDayRevenue);
            cmd.Parameters.AddWithValue("safeDeposit", safeDeposit);
            cmd.Parameters.AddWithValue("zReport", zReportNo);
            cmd.Parameters.AddWithValue("closedBy", actorName);
            cmd.Parameters.AddWithValue("verifiedBy", verifier);
            cmd.Parameters.AddWithValue("date", NpgsqlDbType.Date, date);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);

        return new(await ReadOrCreateTillSessionAsync(conn, date, ct));
    }

    public async Task<PosWriteResult<PosTillSessionRecord>> ReopenTillDayAsync(
        int actorId,
        DateOnly date,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        _ = await ReadOrCreateTillSessionAsync(conn, date, ct);

        const string sql = """
            UPDATE public.pos_till_sessions
            SET session_status = 'OPEN',
                closed_at = NULL
            WHERE session_date = @date;
            """;

        await using var tx = await conn.BeginTransactionAsync(ct);
        await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);
        await using (var cmd = new NpgsqlCommand(sql, conn, tx))
        {
            cmd.Parameters.AddWithValue("date", NpgsqlDbType.Date, date);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);

        return new(await ReadOrCreateTillSessionAsync(conn, date, ct));
    }

    private static async Task<PosTillSessionRecord> ReadOrCreateTillSessionAsync(NpgsqlConnection conn, DateOnly date, CancellationToken ct)
    {
        const string salesAggSql = """
            WITH inv_net AS (
                SELECT
                    si.payment_mode,
                    COALESCE(si.invoice_status, 'PAID') AS invoice_status,
                    GREATEST(0.00, si.total_amount + COALESCE(rf.refund_delta, 0.00)) AS net_amount
                FROM public.showroom_invoices si
                LEFT JOIN (
                    SELECT invoice_id, SUM(amount) AS refund_delta
                    FROM public.cash_counter_transactions
                    WHERE transaction_type = 'VOID_REFUND'
                    GROUP BY invoice_id
                ) rf ON rf.invoice_id = si.invoice_id
                WHERE DATE(si.invoice_date AT TIME ZONE 'Asia/Colombo') = @saleDate
                  AND COALESCE(si.invoice_status, 'PAID') <> 'VOIDED'

                UNION ALL

                SELECT
                    cct.payment_mode,
                    'PAID'::VARCHAR(20) AS invoice_status,
                    cct.amount AS net_amount
                FROM public.cash_counter_transactions cct
                WHERE cct.transaction_type = 'RETAIL_BALANCE_PAYMENT'
                  AND DATE(cct.created_at AT TIME ZONE 'Asia/Colombo') = @saleDate
                  AND cct.amount > 0
            )
            SELECT
                COUNT(*) FILTER (WHERE payment_mode = 'CASH' AND invoice_status IN ('PAID', 'REFUNDED') AND net_amount > 0),
                COALESCE(SUM(net_amount) FILTER (WHERE payment_mode = 'CASH' AND invoice_status IN ('PAID', 'REFUNDED')), 0.00),
                COUNT(*) FILTER (WHERE payment_mode = 'CARD' AND invoice_status IN ('PAID', 'REFUNDED') AND net_amount > 0),
                COALESCE(SUM(net_amount) FILTER (WHERE payment_mode = 'CARD' AND invoice_status IN ('PAID', 'REFUNDED')), 0.00),
                COUNT(*) FILTER (WHERE payment_mode = 'BANK_TRANSFER' AND invoice_status IN ('PAID', 'PENDING', 'REFUNDED') AND net_amount > 0),
                COALESCE(SUM(net_amount) FILTER (WHERE payment_mode = 'BANK_TRANSFER' AND invoice_status IN ('PAID', 'PENDING', 'REFUNDED')), 0.00)
            FROM inv_net;
            """;

        int cashCount, cardCount, bankCount;
        decimal cashSales, cardSales, bankSales;
        await using (var aggCmd = new NpgsqlCommand(salesAggSql, conn))
        {
            aggCmd.Parameters.AddWithValue("saleDate", NpgsqlDbType.Date, date);
            await using var r = await aggCmd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            cashCount = r.GetInt32(0);
            cashSales = r.GetDecimal(1);
            cardCount = r.GetInt32(2);
            cardSales = r.GetDecimal(3);
            bankCount = r.GetInt32(4);
            bankSales = r.GetDecimal(5);
        }

        var initialExpected = 25000.00m + cashSales;
        var rem = initialExpected;
        var init5000 = (int)(rem / 5000m); rem %= 5000m;
        var init1000 = (int)(rem / 1000m); rem %= 1000m;
        var init500 = (int)(rem / 500m); rem %= 500m;
        var init100 = (int)(rem / 100m); rem %= 100m;
        var init50 = (int)(rem / 50m); rem %= 50m;
        var initCoins = Math.Round(rem, 2, MidpointRounding.AwayFromZero);
        var initCounted = CounterReceiptService.ComputeCountedCash(init5000, init1000, init500, init100, init50, initCoins);

        const string ensureSessionSql = """
            INSERT INTO public.pos_till_sessions (
                session_date, till_number, opening_float, opened_at,
                notes_5000_count, notes_1000_count, notes_500_count, notes_100_count, coins_50_count, coins_amount,
                counted_cash_amount, expected_cash_amount, variance_amount
            ) VALUES (
                @date, 'Till #01', 25000.00, '08:30 AM',
                @n5000, @n1000, @n500, @n100, @c50, @coinsAmount,
                @counted, @expected, @variance
            )
            ON CONFLICT (session_date) DO NOTHING;

            SELECT
                session_id, till_number, opening_float, opened_at,
                notes_5000_count, notes_1000_count, notes_500_count, notes_100_count, coins_50_count, coins_amount,
                counted_cash_amount, session_status, z_report_number, closed_by_name, verified_by_name, closed_at
            FROM public.pos_till_sessions
            WHERE session_date = @date;
            """;

        await using var cmd = new NpgsqlCommand(ensureSessionSql, conn);
        cmd.Parameters.AddWithValue("date", NpgsqlDbType.Date, date);
        cmd.Parameters.AddWithValue("n5000", init5000);
        cmd.Parameters.AddWithValue("n1000", init1000);
        cmd.Parameters.AddWithValue("n500", init500);
        cmd.Parameters.AddWithValue("n100", init100);
        cmd.Parameters.AddWithValue("c50", init50);
        cmd.Parameters.AddWithValue("coinsAmount", initCoins);
        cmd.Parameters.AddWithValue("counted", initCounted);
        cmd.Parameters.AddWithValue("expected", initialExpected);
        cmd.Parameters.AddWithValue("variance", initCounted - initialExpected);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);

        var sessionId = reader.GetInt32(0);
        var tillNo = reader.GetString(1);
        var openingFloat = reader.GetDecimal(2);
        var openedAt = reader.GetString(3);
        var n5000 = reader.GetInt32(4);
        var n1000 = reader.GetInt32(5);
        var n500 = reader.GetInt32(6);
        var n100 = reader.GetInt32(7);
        var c50 = reader.GetInt32(8);
        var coinsAmount = reader.GetDecimal(9);
        var counted = reader.GetDecimal(10);
        var status = reader.GetString(11);
        var zReport = reader.IsDBNull(12) ? null : reader.GetString(12);
        var closedBy = reader.IsDBNull(13) ? null : reader.GetString(13);
        var verifiedBy = reader.IsDBNull(14) ? null : reader.GetString(14);
        var closedAt = reader.IsDBNull(15) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(15);

        var expectedCash = openingFloat + cashSales;
        var grossRevenue = cashSales + cardSales + bankSales;
        var variance = counted - expectedCash;
        var safeDeposit = Math.Max(0m, counted - openingFloat);

        return new PosTillSessionRecord(
            sessionId, date, tillNo, openingFloat, openedAt,
            cashCount, cashSales, cardCount, cardSales, bankCount, bankSales,
            n5000, n1000, n500, n100, c50,
            counted, expectedCash, variance, grossRevenue, safeDeposit,
            status, zReport, closedBy, verifiedBy, closedAt, coinsAmount);
    }

    private static async Task<Dictionary<int, List<ShowroomInvoiceLine>>> LoadLinesByInvoiceIdsAsync(
        NpgsqlConnection conn,
        int[] invoiceIds,
        CancellationToken ct)
    {
        const string sql = """
            SELECT
                sii.item_id,
                sii.invoice_id,
                sii.product_id,
                COALESCE(sii.sku_code_snapshot, ff.sku_code, 'SKU-' || sii.product_id::text) AS sku_code,
                COALESCE(sii.item_name_snapshot, ff.item_name, 'Showroom Furniture Item') AS item_name,
                sii.quantity,
                sii.unit_price,
                sii.subtotal,
                COALESCE(sii.is_refunded, FALSE) AS is_refunded
            FROM public.showroom_invoice_items sii
            LEFT JOIN public.finished_furniture ff ON ff.product_id = sii.product_id
            WHERE sii.invoice_id = ANY(@ids)
            ORDER BY sii.item_id ASC;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("ids", invoiceIds);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var map = new Dictionary<int, List<ShowroomInvoiceLine>>();
        while (await reader.ReadAsync(ct))
        {
            var invId = reader.GetInt32(1);
            if (!map.TryGetValue(invId, out var list))
            {
                list = [];
                map[invId] = list;
            }
            list.Add(new ShowroomInvoiceLine(
                reader.GetInt32(0),
                invId,
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetInt32(5),
                reader.GetDecimal(6),
                reader.GetDecimal(7),
                reader.GetBoolean(8)));
        }
        return map;
    }

    public async Task<(decimal DefaultDiscountPercent, decimal AssistantMaxDeltaPercent, decimal SafeMaxDiscountPercent)> GetDiscountPolicyAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand("""
                SELECT COALESCE(default_discount_percent, 5.00), COALESCE(assistant_max_delta_percent, 3.00)
                FROM public.quotation_discount_settings
                WHERE settings_id = 1;
                """, conn);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var def = r.GetDecimal(0);
                var delta = r.GetDecimal(1);
                return (def, delta, Math.Min(50m, def + delta));
            }
        }
        catch (PostgresException)
        {
            // Table not present on minimal test schema; use safe defaults
        }
        return (5.00m, 3.00m, 8.00m);
    }

    public async Task<ProofFileRecord?> GetInvoiceProofAsync(int invoiceId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT invoice_id, proof_file_name, proof_content_type, proof_storage_key
            FROM public.showroom_invoices
            WHERE invoice_id = @id;
            """, conn);
        cmd.Parameters.AddWithValue("id", invoiceId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new ProofFileRecord(
            r.GetInt32(0),
            r.IsDBNull(1) ? null : r.GetString(1),
            r.IsDBNull(2) ? null : r.GetString(2),
            r.IsDBNull(3) ? null : r.GetString(3));
    }

    public async Task<IReadOnlyList<PosDraftBillRecord>> ListDraftsAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        const string sql = """
            SELECT
                d.draft_id, d.draft_number, d.draft_status, d.approval_type,
                d.customer_id, c.full_name, c.phone_number,
                d.plan_type, d.full_payment_mode, d.custom_advance_amount,
                d.discount_type, d.discount_value, d.payment_mode,
                d.items_json::text, d.installment_json::text, d.notes,
                d.created_by, d.created_by_name,
                d.updated_by, d.updated_by_name,
                d.approved_by, d.approved_by_name, d.approved_at, d.approval_notes,
                d.converted_invoice_id, d.created_at, d.updated_at
            FROM public.pos_draft_bills d
            LEFT JOIN public.customers c ON c.customer_id = d.customer_id
            WHERE d.draft_status IN ('DRAFT', 'PENDING_APPROVAL', 'APPROVED')
            ORDER BY
                CASE d.draft_status
                    WHEN 'PENDING_APPROVAL' THEN 0
                    WHEN 'APPROVED' THEN 1
                    ELSE 2
                END,
                d.updated_at DESC
            LIMIT 100;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<PosDraftBillRecord>();
        while (await r.ReadAsync(ct))
            list.Add(MapDraftRecord(r));
        return list;
    }

    public async Task<PosDraftBillRecord?> GetDraftByIdAsync(int draftId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);

        const string sql = """
            SELECT
                d.draft_id, d.draft_number, d.draft_status, d.approval_type,
                d.customer_id, c.full_name, c.phone_number,
                d.plan_type, d.full_payment_mode, d.custom_advance_amount,
                d.discount_type, d.discount_value, d.payment_mode,
                d.items_json::text, d.installment_json::text, d.notes,
                d.created_by, d.created_by_name,
                d.updated_by, d.updated_by_name,
                d.approved_by, d.approved_by_name, d.approved_at, d.approval_notes,
                d.converted_invoice_id, d.created_at, d.updated_at
            FROM public.pos_draft_bills d
            LEFT JOIN public.customers c ON c.customer_id = d.customer_id
            WHERE d.draft_id = @id;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", draftId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? MapDraftRecord(r) : null;
    }

    public async Task<PosWriteResult<PosDraftBillRecord>> SaveDraftAsync(
        int actorId,
        string actorName,
        PosDraftBillRecord draft,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            await using var seqCmd = new NpgsqlCommand("SELECT NEXTVAL('public.seq_pos_draft_number');", conn, tx);
            var seqVal = Convert.ToInt64(await seqCmd.ExecuteScalarAsync(ct));
            var draftNumber = $"DRF-{DateTime.UtcNow.AddHours(5.5):yyyy}-{seqVal:D4}";

            const string insertSql = """
                INSERT INTO public.pos_draft_bills (
                    draft_number, draft_status, approval_type, customer_id,
                    plan_type, full_payment_mode, custom_advance_amount,
                    discount_type, discount_value, payment_mode,
                    items_json, installment_json, notes,
                    created_by, created_by_name, updated_by, updated_by_name
                ) VALUES (
                    @num, @status, @approvalType, @custId,
                    @planType, @fullMode, @customAdv,
                    @discType, @discVal, @payMode,
                    @itemsJson::jsonb, @instJson::jsonb, @notes,
                    @actorId, @actorName, @actorId, @actorName
                )
                RETURNING draft_id;
                """;

            int draftId;
            await using (var cmd = new NpgsqlCommand(insertSql, conn, tx))
            {
                cmd.Parameters.AddWithValue("num", draftNumber);
                cmd.Parameters.AddWithValue("status", draft.DraftStatus);
                cmd.Parameters.AddWithValue("approvalType", draft.ApprovalType);
                cmd.Parameters.AddWithValue("custId", NpgsqlDbType.Integer, (object?)draft.CustomerId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("planType", draft.PlanType);
                cmd.Parameters.AddWithValue("fullMode", draft.FullPaymentMode);
                cmd.Parameters.Add("customAdv", NpgsqlDbType.Numeric).Value = (object?)draft.CustomAdvanceAmount ?? DBNull.Value;
                cmd.Parameters.AddWithValue("discType", draft.DiscountType);
                cmd.Parameters.AddWithValue("discVal", draft.DiscountValue);
                cmd.Parameters.AddWithValue("payMode", draft.PaymentMode);
                cmd.Parameters.AddWithValue("itemsJson", draft.ItemsJson);
                cmd.Parameters.Add("instJson", NpgsqlDbType.Text).Value = (object?)draft.InstallmentJson ?? DBNull.Value;
                cmd.Parameters.Add("notes", NpgsqlDbType.Text).Value = (object?)draft.Notes ?? DBNull.Value;
                cmd.Parameters.AddWithValue("actorId", actorId);
                cmd.Parameters.AddWithValue("actorName", actorName);
                draftId = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            }

            if (draft.DraftStatus == "PENDING_APPROVAL")
            {
                await InsertOwnerNotificationAsync(conn, tx, actorId, actorName,
                    "POS_DRAFT_APPROVAL_REQUESTED", "pos_draft_bills", draftId,
                    $"{actorName} submitted retail bill {draftNumber} for {draft.ApprovalType.ToLowerInvariant()} approval.", ct);
            }

            await tx.CommitAsync(ct);
            return new(await GetDraftByIdAsync(draftId, ct));
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<PosWriteResult<PosDraftBillRecord>> UpdateDraftAsync(
        int actorId,
        string actorName,
        PosDraftBillRecord draft,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            const string sql = """
                UPDATE public.pos_draft_bills
                SET draft_status = @status,
                    approval_type = @approvalType,
                    customer_id = @custId,
                    plan_type = @planType,
                    full_payment_mode = @fullMode,
                    custom_advance_amount = @customAdv,
                    discount_type = @discType,
                    discount_value = @discVal,
                    payment_mode = @payMode,
                    items_json = @itemsJson::jsonb,
                    installment_json = @instJson::jsonb,
                    notes = @notes,
                    updated_by = @actorId,
                    updated_by_name = @actorName,
                    updated_at = CURRENT_TIMESTAMP
                WHERE draft_id = @id;
                """;

            await using (var cmd = new NpgsqlCommand(sql, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", draft.DraftId);
                cmd.Parameters.AddWithValue("status", draft.DraftStatus);
                cmd.Parameters.AddWithValue("approvalType", draft.ApprovalType);
                cmd.Parameters.AddWithValue("custId", NpgsqlDbType.Integer, (object?)draft.CustomerId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("planType", draft.PlanType);
                cmd.Parameters.AddWithValue("fullMode", draft.FullPaymentMode);
                cmd.Parameters.Add("customAdv", NpgsqlDbType.Numeric).Value = (object?)draft.CustomAdvanceAmount ?? DBNull.Value;
                cmd.Parameters.AddWithValue("discType", draft.DiscountType);
                cmd.Parameters.AddWithValue("discVal", draft.DiscountValue);
                cmd.Parameters.AddWithValue("payMode", draft.PaymentMode);
                cmd.Parameters.AddWithValue("itemsJson", draft.ItemsJson);
                cmd.Parameters.Add("instJson", NpgsqlDbType.Text).Value = (object?)draft.InstallmentJson ?? DBNull.Value;
                cmd.Parameters.Add("notes", NpgsqlDbType.Text).Value = (object?)draft.Notes ?? DBNull.Value;
                cmd.Parameters.AddWithValue("actorId", actorId);
                cmd.Parameters.AddWithValue("actorName", actorName);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            if (draft.DraftStatus == "PENDING_APPROVAL")
            {
                await InsertOwnerNotificationAsync(conn, tx, actorId, actorName,
                    "POS_DRAFT_APPROVAL_REQUESTED", "pos_draft_bills", draft.DraftId,
                    $"{actorName} submitted retail bill {draft.DraftNumber} for {draft.ApprovalType.ToLowerInvariant()} approval.", ct);
            }

            await tx.CommitAsync(ct);
            return new(await GetDraftByIdAsync(draft.DraftId, ct));
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<PosWriteResult<PosDraftBillRecord>> ApproveDraftDiscountAsync(
        int draftId,
        int actorId,
        string actorName,
        string discountType,
        decimal discountValue,
        string? approvalNotes,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            await using (var cmd = new NpgsqlCommand("""
                UPDATE public.pos_draft_bills
                SET draft_status = 'APPROVED',
                    approval_type = 'DISCOUNT',
                    discount_type = @discType,
                    discount_value = @discVal,
                    approved_by = @actorId,
                    approved_by_name = @actorName,
                    approved_at = CURRENT_TIMESTAMP,
                    approval_notes = @notes,
                    updated_by = @actorId,
                    updated_by_name = @actorName,
                    updated_at = CURRENT_TIMESTAMP
                WHERE draft_id = @id;
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", draftId);
                cmd.Parameters.AddWithValue("discType", discountType);
                cmd.Parameters.AddWithValue("discVal", discountValue);
                cmd.Parameters.AddWithValue("actorId", actorId);
                cmd.Parameters.AddWithValue("actorName", actorName);
                cmd.Parameters.Add("notes", NpgsqlDbType.Text).Value = (object?)approvalNotes ?? DBNull.Value;
                await cmd.ExecuteNonQueryAsync(ct);
            }

            var label = discountType == "FIXED" ? $"Rs. {discountValue:N2}" : $"{discountValue:0.##}%";
            await using (var auditCmd = new NpgsqlCommand("""
                INSERT INTO public.audit_logs (user_id, action, entity_name, entity_id, new_values)
                VALUES (@actorId, 'POS_DISCOUNT_APPROVED', 'pos_draft_bills', @id,
                        jsonb_build_object('discount_type', @discType, 'discount_value', @discVal, 'approved_by_name', @actorName, 'notes', @notes));
                """, conn, tx))
            {
                auditCmd.Parameters.AddWithValue("actorId", actorId);
                auditCmd.Parameters.AddWithValue("id", draftId);
                auditCmd.Parameters.AddWithValue("discType", discountType);
                auditCmd.Parameters.AddWithValue("discVal", discountValue);
                auditCmd.Parameters.AddWithValue("actorName", actorName);
                auditCmd.Parameters.Add("notes", NpgsqlDbType.Text).Value = (object?)approvalNotes ?? DBNull.Value;
                await auditCmd.ExecuteNonQueryAsync(ct);
            }

            await InsertOwnerNotificationAsync(conn, tx, actorId, actorName,
                "POS_DISCOUNT_APPROVED", "pos_draft_bills", draftId,
                $"{actorName} approved retail discount ({label}) on draft bill #{draftId}.", ct);

            await tx.CommitAsync(ct);
            return new(await GetDraftByIdAsync(draftId, ct));
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<PosWriteResult<PosDraftBillRecord>> ReturnDraftAsync(
        int draftId,
        int actorId,
        string actorName,
        string? notes,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            await using (var cmd = new NpgsqlCommand("""
                UPDATE public.pos_draft_bills
                SET draft_status = 'DRAFT',
                    approval_notes = @notes,
                    updated_by = @actorId,
                    updated_by_name = @actorName,
                    updated_at = CURRENT_TIMESTAMP
                WHERE draft_id = @id;
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", draftId);
                cmd.Parameters.Add("notes", NpgsqlDbType.Text).Value = (object?)notes ?? DBNull.Value;
                cmd.Parameters.AddWithValue("actorId", actorId);
                cmd.Parameters.AddWithValue("actorName", actorName);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return new(await GetDraftByIdAsync(draftId, ct));
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<PosWriteResult<bool>> CancelDraftAsync(int draftId, int actorId, string actorName, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await EnsureExtendedSchemaAsync(conn, ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE public.pos_draft_bills
            SET draft_status = 'CANCELLED',
                updated_by = @actorId,
                updated_by_name = @actorName,
                updated_at = CURRENT_TIMESTAMP
            WHERE draft_id = @id AND draft_status IN ('DRAFT', 'PENDING_APPROVAL', 'APPROVED');
            """, conn);
        cmd.Parameters.AddWithValue("id", draftId);
        cmd.Parameters.AddWithValue("actorId", actorId);
        cmd.Parameters.AddWithValue("actorName", actorName);
        var rows = await cmd.ExecuteNonQueryAsync(ct);
        return rows > 0 ? new(true) : new(Error: PosWriteError.NotFound, Message: "Draft bill not found or already closed.");
    }

    private static async Task MarkDraftConvertedAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        int draftId,
        int invoiceId,
        int actorId,
        string actorName,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            UPDATE public.pos_draft_bills
            SET draft_status = 'CONVERTED',
                converted_invoice_id = @invId,
                updated_by = @actorId,
                updated_by_name = @actorName,
                updated_at = CURRENT_TIMESTAMP
            WHERE draft_id = @draftId
              AND draft_status IN ('DRAFT', 'PENDING_APPROVAL', 'APPROVED');
            """, conn, tx);
        cmd.Parameters.AddWithValue("invId", invoiceId);
        cmd.Parameters.AddWithValue("actorId", actorId);
        cmd.Parameters.AddWithValue("actorName", actorName);
        cmd.Parameters.AddWithValue("draftId", draftId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task InsertOwnerNotificationAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        int actorId,
        string actorName,
        string actionType,
        string entityName,
        int entityId,
        string message,
        CancellationToken ct)
    {
        try
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO public.owner_notifications (
                    actor_user_id, actor_name, action_type, entity_name, entity_id, message
                ) VALUES (@actorId, @actorName, @action, @entity, @entityId, @msg);
                """, conn, tx);
            cmd.Parameters.AddWithValue("actorId", actorId);
            cmd.Parameters.AddWithValue("actorName", actorName);
            cmd.Parameters.AddWithValue("action", actionType);
            cmd.Parameters.AddWithValue("entity", entityName);
            cmd.Parameters.AddWithValue("entityId", entityId);
            cmd.Parameters.AddWithValue("msg", message);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException)
        {
            // Ignore gracefully if owner_notifications is absent
        }
    }

    private static PosDraftBillRecord MapDraftRecord(NpgsqlDataReader r) => new(
        DraftId: r.GetInt32(0),
        DraftNumber: r.GetString(1),
        DraftStatus: r.GetString(2),
        ApprovalType: r.GetString(3),
        CustomerId: r.IsDBNull(4) ? null : r.GetInt32(4),
        CustomerName: r.IsDBNull(5) ? null : r.GetString(5),
        CustomerPhone: r.IsDBNull(6) ? null : r.GetString(6),
        PlanType: r.GetString(7),
        FullPaymentMode: r.GetString(8),
        CustomAdvanceAmount: r.IsDBNull(9) ? null : r.GetDecimal(9),
        DiscountType: r.GetString(10),
        DiscountValue: r.GetDecimal(11),
        PaymentMode: r.GetString(12),
        ItemsJson: r.GetString(13),
        InstallmentJson: r.IsDBNull(14) ? null : r.GetString(14),
        Notes: r.IsDBNull(15) ? null : r.GetString(15),
        CreatedBy: r.IsDBNull(16) ? null : r.GetInt32(16),
        CreatedByName: r.GetString(17),
        UpdatedBy: r.IsDBNull(18) ? null : r.GetInt32(18),
        UpdatedByName: r.IsDBNull(19) ? null : r.GetString(19),
        ApprovedBy: r.IsDBNull(20) ? null : r.GetInt32(20),
        ApprovedByName: r.IsDBNull(21) ? null : r.GetString(21),
        ApprovedAt: r.IsDBNull(22) ? null : r.GetFieldValue<DateTimeOffset>(22),
        ApprovalNotes: r.IsDBNull(23) ? null : r.GetString(23),
        ConvertedInvoiceId: r.IsDBNull(24) ? null : r.GetInt32(24),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(25),
        UpdatedAt: r.GetFieldValue<DateTimeOffset>(26));

}
