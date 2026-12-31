using Npgsql;
using NpgsqlTypes;
using WoodFlow.Application.Interfaces;
using WoodFlow.Domain;

namespace WoodFlow.Infrastructure.Repositories;

public sealed class QuotationRepository(Database database) : IQuotationRepository
{
    private const string SelectColumns = """
        SELECT
            q.quotation_id,
            q.quotation_number,
            q.customer_id,
            c.full_name AS customer_name,
            c.phone_number AS primary_phone,
            c.whatsapp_number,
            c.delivery_address,
            q.secondary_phone,
            q.representative_name,
            q.customer_notes,
            q.furniture_category,
            q.item_name,
            q.timber_type,
            q.furniture_description,
            q.quantity,
            q.dimensions_spec,
            q.design_notes,
            q.sketch_file_name,
            q.sketch_content_type,
            q.sketch_storage_key,
            q.raw_moratuwa_cost,
            q.delivery_cost,
            q.finishing_cost,
            q.other_costs,
            q.profit_percent,
            q.tax_percent,
            q.discount_percent,
            q.total_estimated_cost,
            q.price_after_profit,
            q.tax_amount,
            q.discount_amount,
            q.suggested_selling_price,
            q.agreed_price,
            q.quotation_status,
            q.created_by,
            u.full_name AS created_by_name,
            q.updated_by,
            co.order_id AS linked_order_id,
            co.order_number AS linked_order_number,
            q.created_at,
            q.updated_at
        FROM public.custom_quotations q
        JOIN public.customers c ON c.customer_id = q.customer_id
        LEFT JOIN public.users u ON u.user_id = q.created_by
        LEFT JOIN public.custom_orders co ON co.quotation_id = q.quotation_id
        """;

    public async Task<IReadOnlyList<CustomQuotationRecord>> ListAsync(string? status, string? search, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);

        const string sql = SelectColumns + """

            WHERE (@status IS NULL OR q.quotation_status = @status)
              AND (
                  @search IS NULL
                  OR q.quotation_number ILIKE @search
                  OR c.full_name ILIKE @search
                  OR c.phone_number ILIKE @search
                  OR q.furniture_category ILIKE @search
                  OR q.item_name ILIKE @search
                  OR COALESCE(q.representative_name, '') ILIKE @search
                  OR q.timber_type ILIKE @search
                  OR q.furniture_description ILIKE @search
              )
            ORDER BY q.updated_at DESC, q.quotation_id DESC
            LIMIT 200;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("status", NpgsqlDbType.Text).Value =
            string.IsNullOrWhiteSpace(status) || status.Equals("ALL", StringComparison.OrdinalIgnoreCase)
                ? DBNull.Value
                : status.Trim().ToUpperInvariant();
        cmd.Parameters.Add("search", NpgsqlDbType.Text).Value =
            string.IsNullOrWhiteSpace(search)
                ? DBNull.Value
                : $"%{search.Trim()}%";

        var list = new List<CustomQuotationRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(MapQuotation(reader));

        return list;
    }

    public async Task<WoodFlow.Application.DTOs.QuotationSummaryCountsDto> GetSummaryCountsAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);

        await using (var purgeCmd = new NpgsqlCommand("CALL public.sp_purge_expired_cancelled_quotations();", conn))
            await purgeCmd.ExecuteNonQueryAsync(ct);

        const string sql = """
            SELECT
                (SELECT COUNT(*)::INT
                 FROM public.custom_orders
                 WHERE DATE_TRUNC('month', created_at) = DATE_TRUNC('month', CURRENT_TIMESTAMP)
                   AND order_status NOT IN ('DEPOSIT_PENDING', 'CANCELLED')) AS monthly_confirmed_orders,
                COUNT(*) FILTER (WHERE quotation_status = 'DRAFT')::INT AS draft_count,
                COUNT(*) FILTER (WHERE quotation_status = 'PRICE_AGREED')::INT AS price_agreed_count,
                COUNT(*) FILTER (WHERE quotation_status = 'CONVERTED')::INT AS converted_count,
                COUNT(*) FILTER (WHERE quotation_status = 'CANCELLED')::INT AS cancelled_count
            FROM public.custom_quotations;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            return new WoodFlow.Application.DTOs.QuotationSummaryCountsDto(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetInt32(4));
        }

        return new WoodFlow.Application.DTOs.QuotationSummaryCountsDto(0, 0, 0, 0, 0);
    }

    public async Task<CustomQuotationRecord?> GetByIdAsync(int quotationId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = SelectColumns + "\nWHERE q.quotation_id = @id;";
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", quotationId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapQuotation(reader) : null;
    }

    public async Task<QuotationWriteResult<CustomQuotationRecord>> CreateAsync(
        int actorId,
        CustomQuotationWriteModel model,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);
            var customerId = await UpsertCustomerAsync(conn, tx, model, ct);

            const string sql = """
                INSERT INTO public.custom_quotations (
                    quotation_number, customer_id, secondary_phone, representative_name, customer_notes,
                    furniture_category, item_name, timber_type, furniture_description, quantity,
                    dimensions_spec, design_notes,
                    raw_moratuwa_cost, delivery_cost, finishing_cost, other_costs,
                    profit_percent, tax_percent, discount_percent,
                    agreed_price, quotation_status, created_by, updated_by
                ) VALUES (
                    '', @customerId, @secondaryPhone, @representativeName, @customerNotes,
                    @category, @itemName, @timber, @description, @quantity,
                    @dimensions, @designNotes,
                    @rawCost, @deliveryCost, @finishingCost, @otherCosts,
                    @profitPct, @taxPct, @discountPct,
                    @agreedPrice, @status, @actorId, @actorId
                )
                RETURNING quotation_id;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            BindWriteParameters(cmd, actorId, customerId, model);

            var newId = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            await tx.CommitAsync(ct);

            var created = await GetByIdAsync(newId, ct);
            return created is not null
                ? new(created)
                : new(Error: QuotationWriteError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Created quotation could not be reloaded.");
        }
        catch (CustomerPhoneConflictException ex)
        {
            await tx.RollbackAsync(ct);
            return new(Error: QuotationWriteError.DuplicatePhone, ErrorCode: "DUPLICATE_PHONE", Message: ex.Message);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            await tx.RollbackAsync(ct);
            return new(Error: QuotationWriteError.Validation, ErrorCode: "CUSTOMER_NOT_FOUND", Message: "Selected customer does not exist.");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.CheckViolation || ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            return new(Error: QuotationWriteError.Validation, ErrorCode: "DATABASE_VALIDATION", Message: ex.MessageText);
        }
    }

    public async Task<QuotationWriteResult<CustomQuotationRecord>> UpdateAsync(
        int actorId,
        int quotationId,
        CustomQuotationWriteModel model,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);
            var customerId = await UpsertCustomerAsync(conn, tx, model, ct);

            const string sql = """
                UPDATE public.custom_quotations
                SET customer_id = @customerId,
                    secondary_phone = @secondaryPhone,
                    representative_name = @representativeName,
                    customer_notes = @customerNotes,
                    furniture_category = @category,
                    item_name = @itemName,
                    timber_type = @timber,
                    furniture_description = @description,
                    quantity = @quantity,
                    dimensions_spec = @dimensions,
                    design_notes = @designNotes,
                    raw_moratuwa_cost = @rawCost,
                    delivery_cost = @deliveryCost,
                    finishing_cost = @finishingCost,
                    other_costs = @otherCosts,
                    profit_percent = @profitPct,
                    tax_percent = @taxPct,
                    discount_percent = @discountPct,
                    agreed_price = @agreedPrice,
                    quotation_status = @status,
                    updated_by = @actorId
                WHERE quotation_id = @id;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.Add("id", NpgsqlDbType.Integer).Value = quotationId;
            BindWriteParameters(cmd, actorId, customerId, model);

            var rows = await cmd.ExecuteNonQueryAsync(ct);
            if (rows == 0)
            {
                await tx.RollbackAsync(ct);
                return new(Error: QuotationWriteError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Quotation not found.");
            }

            await tx.CommitAsync(ct);
            var updated = await GetByIdAsync(quotationId, ct);
            return updated is not null
                ? new(updated)
                : new(Error: QuotationWriteError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Updated quotation could not be reloaded.");
        }
        catch (CustomerPhoneConflictException ex)
        {
            await tx.RollbackAsync(ct);
            return new(Error: QuotationWriteError.DuplicatePhone, ErrorCode: "DUPLICATE_PHONE", Message: ex.Message);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            await tx.RollbackAsync(ct);
            return new(Error: QuotationWriteError.Validation, ErrorCode: "CUSTOMER_NOT_FOUND", Message: "Selected customer does not exist.");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            return new(Error: QuotationWriteError.Conflict, ErrorCode: "QUOTATION_LOCKED", Message: ex.MessageText);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.CheckViolation)
        {
            await tx.RollbackAsync(ct);
            return new(Error: QuotationWriteError.Validation, ErrorCode: "DATABASE_VALIDATION", Message: ex.MessageText);
        }
    }

    public async Task<QuotationWriteResult<bool>> DeleteDraftAsync(int actorId, int quotationId, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);
            await using var cmd = new NpgsqlCommand("DELETE FROM public.custom_quotations WHERE quotation_id = @id;", conn, tx);
            cmd.Parameters.Add("id", NpgsqlDbType.Integer).Value = quotationId;
            var rows = await cmd.ExecuteNonQueryAsync(ct);
            if (rows == 0)
            {
                await tx.RollbackAsync(ct);
                return new(Error: QuotationWriteError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Quotation not found.");
            }
            await tx.CommitAsync(ct);
            return new(true);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException || ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            await tx.RollbackAsync(ct);
            return new(Error: QuotationWriteError.Conflict, ErrorCode: "ONLY_DRAFTS_DELETABLE", Message: ex.MessageText);
        }
    }

    public async Task<QuotationWriteResult<CustomQuotationRecord>> UpdateSketchAsync(
        int actorId,
        int quotationId,
        string fileName,
        string contentType,
        string storageKey,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

            const string sql = """
                UPDATE public.custom_quotations
                SET sketch_file_name = @fileName,
                    sketch_content_type = @contentType,
                    sketch_storage_key = @storageKey,
                    updated_by = @actorId
                WHERE quotation_id = @id;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("id", quotationId);
            cmd.Parameters.AddWithValue("fileName", fileName);
            cmd.Parameters.AddWithValue("contentType", contentType);
            cmd.Parameters.AddWithValue("storageKey", storageKey);
            cmd.Parameters.AddWithValue("actorId", actorId);

            var rows = await cmd.ExecuteNonQueryAsync(ct);
            if (rows == 0)
            {
                await tx.RollbackAsync(ct);
                return new(Error: QuotationWriteError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Quotation not found.");
            }

            await tx.CommitAsync(ct);
            var updated = await GetByIdAsync(quotationId, ct);
            return updated is not null
                ? new(updated)
                : new(Error: QuotationWriteError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Quotation not found.");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException)
        {
            await tx.RollbackAsync(ct);
            return new(Error: QuotationWriteError.Conflict, ErrorCode: "QUOTATION_LOCKED", Message: ex.MessageText);
        }
    }

    public async Task<QuotationDiscountSettings> GetDiscountSettingsAsync(CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = """
            SELECT default_profit_percent, default_discount_percent, assistant_max_delta_percent, updated_by, updated_at
            FROM public.quotation_discount_settings
            WHERE settings_id = 1;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            return new QuotationDiscountSettings(
                reader.GetDecimal(0),
                reader.GetDecimal(1),
                reader.GetDecimal(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                reader.GetFieldValue<DateTimeOffset>(4));
        }

        return new QuotationDiscountSettings(20.00m, 5.00m, 3.00m, null, DateTimeOffset.UtcNow);
    }

    public async Task<QuotationDiscountSettings> UpdateDiscountSettingsAsync(
        int actorId,
        decimal defaultProfitPercent,
        decimal defaultDiscountPercent,
        decimal assistantMaxDeltaPercent,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await FinancialAuditContext.SetAsync(conn, tx, actorId, ct);

        const string sql = """
            INSERT INTO public.quotation_discount_settings (
                settings_id, default_profit_percent, default_discount_percent, assistant_max_delta_percent, updated_by, updated_at
            ) VALUES (1, @defaultProfit, @defaultDiscount, @maxDelta, @actorId, CURRENT_TIMESTAMP)
            ON CONFLICT (settings_id) DO UPDATE
            SET default_profit_percent = EXCLUDED.default_profit_percent,
                default_discount_percent = EXCLUDED.default_discount_percent,
                assistant_max_delta_percent = EXCLUDED.assistant_max_delta_percent,
                updated_by = EXCLUDED.updated_by,
                updated_at = CURRENT_TIMESTAMP
            RETURNING default_profit_percent, default_discount_percent, assistant_max_delta_percent, updated_by, updated_at;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.Add("defaultProfit", NpgsqlDbType.Numeric).Value = defaultProfitPercent;
        cmd.Parameters.Add("defaultDiscount", NpgsqlDbType.Numeric).Value = defaultDiscountPercent;
        cmd.Parameters.Add("maxDelta", NpgsqlDbType.Numeric).Value = assistantMaxDeltaPercent;
        cmd.Parameters.Add("actorId", NpgsqlDbType.Integer).Value = actorId;

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var updated = new QuotationDiscountSettings(
            reader.GetDecimal(0),
            reader.GetDecimal(1),
            reader.GetDecimal(2),
            reader.IsDBNull(3) ? null : reader.GetInt32(3),
            reader.GetFieldValue<DateTimeOffset>(4));
        await reader.DisposeAsync();
        await tx.CommitAsync(ct);
        return updated;
    }

    public async Task<IReadOnlyList<QuotationCustomerRecord>> SearchCustomersAsync(string? search, CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        const string sql = """
            SELECT customer_id, full_name, phone_number, whatsapp_number, delivery_address, created_at
            FROM public.customers
            WHERE @search IS NULL
               OR full_name ILIKE @search
               OR phone_number ILIKE @search
               OR COALESCE(whatsapp_number, '') ILIKE @search
            ORDER BY full_name ASC
            LIMIT 50;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("search", NpgsqlDbType.Text).Value =
            string.IsNullOrWhiteSpace(search) ? DBNull.Value : $"%{search.Trim()}%";

        var list = new List<QuotationCustomerRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new QuotationCustomerRecord(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetFieldValue<DateTimeOffset>(5)));
        }

        return list;
    }

    public async Task<QuotationWriteResult<QuotationCustomerRecord>> CreateCustomerAsync(
        string fullName,
        string phoneNumber,
        string? whatsappNumber,
        string? deliveryAddress,
        CancellationToken ct)
    {
        await using var conn = await database.OpenAsync(ct);
        try
        {
            const string sql = """
                INSERT INTO public.customers (full_name, phone_number, whatsapp_number, delivery_address)
                VALUES (@name, @phone, @whatsapp, @address)
                RETURNING customer_id, full_name, phone_number, whatsapp_number, delivery_address, created_at;
                """;

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.Add("name", NpgsqlDbType.Varchar).Value = fullName;
            cmd.Parameters.Add("phone", NpgsqlDbType.Varchar).Value = phoneNumber;
            cmd.Parameters.Add("whatsapp", NpgsqlDbType.Varchar).Value = (object?)whatsappNumber ?? DBNull.Value;
            cmd.Parameters.Add("address", NpgsqlDbType.Text).Value = (object?)deliveryAddress ?? DBNull.Value;

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            return new(new QuotationCustomerRecord(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetFieldValue<DateTimeOffset>(5)));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new(
                Error: QuotationWriteError.DuplicatePhone,
                ErrorCode: "DUPLICATE_PHONE",
                Message: $"A customer with phone number '{phoneNumber}' already exists.");
        }
    }

    private sealed class CustomerPhoneConflictException(string message) : Exception(message);

    private static async Task<int> UpsertCustomerAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        CustomQuotationWriteModel model,
        CancellationToken ct)
    {
        const string findSql = """
            SELECT customer_id, full_name
            FROM public.customers
            WHERE phone_number = @phone
            FOR UPDATE;
            """;

        await using (var findCmd = new NpgsqlCommand(findSql, conn, tx))
        {
            findCmd.Parameters.Add("phone", NpgsqlDbType.Varchar).Value = model.PrimaryPhone;
            await using var r = await findCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var existingId = r.GetInt32(0);
                var existingName = r.GetString(1).Trim();
                await r.CloseAsync();

                if (!string.Equals(existingName, model.CustomerName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new CustomerPhoneConflictException(
                        $"Phone number '{model.PrimaryPhone}' is already registered to customer '{existingName}'. " +
                        $"Please enter a different phone number for '{model.CustomerName.Trim()}' so '{existingName}'s existing orders are not overwritten.");
                }

                const string fillSql = """
                    UPDATE public.customers
                    SET whatsapp_number = COALESCE(NULLIF(BTRIM(@whatsapp), ''), whatsapp_number),
                        delivery_address = COALESCE(NULLIF(BTRIM(@address), ''), delivery_address)
                    WHERE customer_id = @id;
                    """;
                await using var fillCmd = new NpgsqlCommand(fillSql, conn, tx);
                fillCmd.Parameters.Add("whatsapp", NpgsqlDbType.Varchar).Value = (object?)model.WhatsappNumber ?? DBNull.Value;
                fillCmd.Parameters.Add("address", NpgsqlDbType.Text).Value = (object?)model.DeliveryAddress ?? DBNull.Value;
                fillCmd.Parameters.Add("id", NpgsqlDbType.Integer).Value = existingId;
                await fillCmd.ExecuteNonQueryAsync(ct);
                return existingId;
            }
        }

        const string insertSql = """
            INSERT INTO public.customers (full_name, phone_number, whatsapp_number, delivery_address)
            VALUES (@name, @phone, @whatsapp, @address)
            RETURNING customer_id;
            """;

        await using var insertCmd = new NpgsqlCommand(insertSql, conn, tx);
        insertCmd.Parameters.Add("name", NpgsqlDbType.Varchar).Value = model.CustomerName.Trim();
        insertCmd.Parameters.Add("phone", NpgsqlDbType.Varchar).Value = model.PrimaryPhone;
        insertCmd.Parameters.Add("whatsapp", NpgsqlDbType.Varchar).Value = (object?)model.WhatsappNumber ?? DBNull.Value;
        insertCmd.Parameters.Add("address", NpgsqlDbType.Text).Value = (object?)model.DeliveryAddress ?? DBNull.Value;
        return Convert.ToInt32(await insertCmd.ExecuteScalarAsync(ct));
    }

    private static void BindWriteParameters(NpgsqlCommand cmd, int actorId, int customerId, CustomQuotationWriteModel model)
    {
        cmd.Parameters.Add("customerId", NpgsqlDbType.Integer).Value = customerId;
        cmd.Parameters.Add("secondaryPhone", NpgsqlDbType.Varchar).Value = (object?)model.SecondaryPhone ?? DBNull.Value;
        cmd.Parameters.Add("representativeName", NpgsqlDbType.Varchar).Value = (object?)model.RepresentativeName ?? DBNull.Value;
        cmd.Parameters.Add("customerNotes", NpgsqlDbType.Text).Value = (object?)model.CustomerNotes ?? DBNull.Value;
        cmd.Parameters.Add("category", NpgsqlDbType.Varchar).Value = model.FurnitureCategory;
        cmd.Parameters.Add("itemName", NpgsqlDbType.Varchar).Value = model.ItemName;
        cmd.Parameters.Add("timber", NpgsqlDbType.Varchar).Value = model.TimberType;
        cmd.Parameters.Add("description", NpgsqlDbType.Text).Value = model.FurnitureDescription;
        cmd.Parameters.Add("quantity", NpgsqlDbType.Integer).Value = model.Quantity;
        cmd.Parameters.Add("dimensions", NpgsqlDbType.Varchar).Value = (object?)model.DimensionsSpec ?? DBNull.Value;
        cmd.Parameters.Add("designNotes", NpgsqlDbType.Text).Value = (object?)model.DesignNotes ?? DBNull.Value;
        cmd.Parameters.Add("rawCost", NpgsqlDbType.Numeric).Value = model.RawMoratuwaCost;
        cmd.Parameters.Add("deliveryCost", NpgsqlDbType.Numeric).Value = model.DeliveryCost;
        cmd.Parameters.Add("finishingCost", NpgsqlDbType.Numeric).Value = model.FinishingCost;
        cmd.Parameters.Add("otherCosts", NpgsqlDbType.Numeric).Value = model.OtherCosts;
        cmd.Parameters.Add("profitPct", NpgsqlDbType.Numeric).Value = model.ProfitPercent;
        cmd.Parameters.Add("taxPct", NpgsqlDbType.Numeric).Value = model.TaxPercent;
        cmd.Parameters.Add("discountPct", NpgsqlDbType.Numeric).Value = model.DiscountPercent;
        cmd.Parameters.Add("agreedPrice", NpgsqlDbType.Numeric).Value = (object?)model.AgreedPrice ?? DBNull.Value;
        cmd.Parameters.Add("status", NpgsqlDbType.Varchar).Value = model.QuotationStatus;
        cmd.Parameters.Add("actorId", NpgsqlDbType.Integer).Value = actorId;
    }

    private static CustomQuotationRecord MapQuotation(NpgsqlDataReader r) => new(
        QuotationId: r.GetInt32(0),
        QuotationNumber: r.GetString(1),
        CustomerId: r.GetInt32(2),
        CustomerName: r.GetString(3),
        PrimaryPhone: r.GetString(4),
        WhatsappNumber: r.IsDBNull(5) ? null : r.GetString(5),
        DeliveryAddress: r.IsDBNull(6) ? null : r.GetString(6),
        SecondaryPhone: r.IsDBNull(7) ? null : r.GetString(7),
        RepresentativeName: r.IsDBNull(8) ? null : r.GetString(8),
        CustomerNotes: r.IsDBNull(9) ? null : r.GetString(9),
        FurnitureCategory: r.GetString(10),
        ItemName: r.IsDBNull(11) ? string.Empty : r.GetString(11),
        TimberType: r.GetString(12),
        FurnitureDescription: r.GetString(13),
        Quantity: r.GetInt32(14),
        DimensionsSpec: r.IsDBNull(15) ? null : r.GetString(15),
        DesignNotes: r.IsDBNull(16) ? null : r.GetString(16),
        SketchFileName: r.IsDBNull(17) ? null : r.GetString(17),
        SketchContentType: r.IsDBNull(18) ? null : r.GetString(18),
        SketchStorageKey: r.IsDBNull(19) ? null : r.GetString(19),
        RawMoratuwaCost: r.GetDecimal(20),
        DeliveryCost: r.GetDecimal(21),
        FinishingCost: r.GetDecimal(22),
        OtherCosts: r.GetDecimal(23),
        ProfitPercent: r.GetDecimal(24),
        TaxPercent: r.GetDecimal(25),
        DiscountPercent: r.GetDecimal(26),
        TotalEstimatedCost: r.GetDecimal(27),
        PriceAfterProfit: r.GetDecimal(28),
        TaxAmount: r.GetDecimal(29),
        DiscountAmount: r.GetDecimal(30),
        SuggestedSellingPrice: r.GetDecimal(31),
        AgreedPrice: r.IsDBNull(32) ? null : r.GetDecimal(32),
        QuotationStatus: r.GetString(33),
        CreatedBy: r.IsDBNull(34) ? null : r.GetInt32(34),
        CreatedByName: r.IsDBNull(35) ? null : r.GetString(35),
        UpdatedBy: r.IsDBNull(36) ? null : r.GetInt32(36),
        LinkedOrderId: r.IsDBNull(37) ? null : r.GetInt32(37),
        LinkedOrderNumber: r.IsDBNull(38) ? null : r.GetString(38),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(39),
        UpdatedAt: r.GetFieldValue<DateTimeOffset>(40));
}
