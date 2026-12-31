using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Domain;

namespace WoodFlow.Application.Services;

public sealed class QuotationService(IQuotationRepository repository)
{
    public const decimal OwnerMaxDiscountPercent = 50m;
    public const decimal MinAssistantDeltaPercent = 1m;
    public const decimal MaxAssistantDeltaPercent = 5m;

    public static QuotationPricingBreakdownDto CalculatePricing(
        decimal rawMoratuwaCost,
        decimal deliveryCost,
        decimal finishingCost,
        decimal otherCosts,
        decimal profitPercent,
        decimal taxPercent,
        decimal discountPercent,
        decimal? agreedPrice,
        int quantity = 1)
    {
        var qty = Math.Max(1, quantity);
        var unitCost = Math.Round(rawMoratuwaCost + deliveryCost + finishingCost + otherCosts, 2, MidpointRounding.AwayFromZero);
        var totalCost = Math.Round(unitCost * qty, 2, MidpointRounding.AwayFromZero);
        var priceAfterProfit = Math.Round(totalCost * (1m + (profitPercent / 100m)), 2, MidpointRounding.AwayFromZero);
        var discountAmount = Math.Round(priceAfterProfit * (discountPercent / 100m), 2, MidpointRounding.AwayFromZero);
        var priceAfterDiscount = priceAfterProfit - discountAmount;
        var taxAmount = Math.Round(priceAfterDiscount * (taxPercent / 100m), 2, MidpointRounding.AwayFromZero);
        var suggested = Math.Round(priceAfterDiscount + taxAmount, 2, MidpointRounding.AwayFromZero);

        return new QuotationPricingBreakdownDto(
            rawMoratuwaCost,
            deliveryCost,
            finishingCost,
            otherCosts,
            totalCost,
            profitPercent,
            priceAfterProfit,
            taxPercent,
            taxAmount,
            discountPercent,
            discountAmount,
            suggested,
            agreedPrice);
    }

    public static QuotationDiscountSettingsDto MapSettings(QuotationDiscountSettings settings)
    {
        var min = Math.Max(0m, Math.Round(settings.DefaultDiscountPercent - settings.AssistantMaxDeltaPercent, 2, MidpointRounding.AwayFromZero));
        var max = Math.Min(OwnerMaxDiscountPercent, Math.Round(settings.DefaultDiscountPercent + settings.AssistantMaxDeltaPercent, 2, MidpointRounding.AwayFromZero));
        return new QuotationDiscountSettingsDto(
            settings.DefaultProfitPercent,
            settings.DefaultDiscountPercent,
            settings.AssistantMaxDeltaPercent,
            min,
            max,
            settings.UpdatedAt);
    }

    public static CustomQuotationDto MapQuotation(CustomQuotationRecord record) => new(
        record.QuotationId,
        record.QuotationNumber,
        record.CustomerId,
        record.CustomerName,
        record.PrimaryPhone,
        record.WhatsappNumber,
        record.DeliveryAddress,
        record.SecondaryPhone,
        record.RepresentativeName,
        record.CustomerNotes,
        record.FurnitureCategory,
        record.ItemName,
        record.TimberType,
        record.FurnitureDescription,
        record.Quantity,
        record.DimensionsSpec,
        record.DesignNotes,
        !string.IsNullOrWhiteSpace(record.SketchStorageKey),
        record.SketchFileName,
        !string.IsNullOrWhiteSpace(record.SketchStorageKey) ? $"/api/quotations/{record.QuotationId}/sketch" : null,
        new QuotationPricingBreakdownDto(
            record.RawMoratuwaCost,
            record.DeliveryCost,
            record.FinishingCost,
            record.OtherCosts,
            record.TotalEstimatedCost,
            record.ProfitPercent,
            record.PriceAfterProfit,
            record.TaxPercent,
            record.TaxAmount,
            record.DiscountPercent,
            record.DiscountAmount,
            record.SuggestedSellingPrice,
            record.AgreedPrice),
        record.QuotationStatus,
        record.CreatedByName,
        record.LinkedOrderId,
        record.LinkedOrderNumber,
        record.CreatedAt,
        record.UpdatedAt);

    public async Task<QuotationWorkspaceContextDto> GetWorkspaceAsync(string? status, string? search, CancellationToken ct)
    {
        var items = await repository.ListAsync(status, search, ct);
        var summary = await repository.GetSummaryCountsAsync(ct);
        var settings = await repository.GetDiscountSettingsAsync(ct);
        return new QuotationWorkspaceContextDto(
            items.Select(MapQuotation).ToList(),
            summary,
            MapSettings(settings),
            QuotationCategories.All,
            QuotationTimberTypes.All);
    }

    public async Task<CustomQuotationDto?> GetByIdAsync(int quotationId, CancellationToken ct) =>
        await repository.GetByIdAsync(quotationId, ct) is { } rec ? MapQuotation(rec) : null;

    public async Task<CustomQuotationRecord?> GetRawRecordAsync(int quotationId, CancellationToken ct) =>
        await repository.GetByIdAsync(quotationId, ct);

    public async Task<QuotationWriteResult<CustomQuotationDto>> CreateAsync(
        int actorId,
        bool isOwner,
        SaveCustomQuotationRequest request,
        CancellationToken ct)
    {
        var validated = await ValidateAndBuildModelAsync(isOwner, request, ct);
        if (validated.Error != QuotationWriteError.None || validated.Data is null)
            return new(Error: validated.Error, ErrorCode: validated.ErrorCode, Message: validated.Message);

        var saved = await repository.CreateAsync(actorId, validated.Data, ct);
        return saved.Error == QuotationWriteError.None && saved.Data is not null
            ? new(MapQuotation(saved.Data))
            : new(Error: saved.Error, ErrorCode: saved.ErrorCode, Message: saved.Message);
    }

    public async Task<QuotationWriteResult<CustomQuotationDto>> UpdateAsync(
        int actorId,
        bool isOwner,
        int quotationId,
        SaveCustomQuotationRequest request,
        CancellationToken ct)
    {
        var existing = await repository.GetByIdAsync(quotationId, ct);
        if (existing is null)
            return new(Error: QuotationWriteError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Quotation not found.");

        if (existing.QuotationStatus == QuotationStatuses.Converted)
            return new(Error: QuotationWriteError.Conflict, ErrorCode: "QUOTATION_CONVERTED", Message: "Converted quotations cannot be edited.");

        var validated = await ValidateAndBuildModelAsync(isOwner, request, ct);
        if (validated.Error != QuotationWriteError.None || validated.Data is null)
            return new(Error: validated.Error, ErrorCode: validated.ErrorCode, Message: validated.Message);

        var saved = await repository.UpdateAsync(actorId, quotationId, validated.Data, ct);
        return saved.Error == QuotationWriteError.None && saved.Data is not null
            ? new(MapQuotation(saved.Data))
            : new(Error: saved.Error, ErrorCode: saved.ErrorCode, Message: saved.Message);
    }

    public async Task<QuotationWriteResult<bool>> DeleteDraftAsync(int actorId, int quotationId, CancellationToken ct)
    {
        var existing = await repository.GetByIdAsync(quotationId, ct);
        if (existing is null)
            return new(Error: QuotationWriteError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Quotation not found.");

        if (existing.QuotationStatus != QuotationStatuses.Draft)
            return new(Error: QuotationWriteError.Conflict, ErrorCode: "ONLY_DRAFTS_DELETABLE", Message: "Only DRAFT quotations can be deleted.");

        return await repository.DeleteDraftAsync(actorId, quotationId, ct);
    }

    public async Task<QuotationWriteResult<CustomQuotationDto>> SaveSketchMetadataAsync(
        int actorId,
        int quotationId,
        string fileName,
        string contentType,
        string storageKey,
        CancellationToken ct)
    {
        var existing = await repository.GetByIdAsync(quotationId, ct);
        if (existing is null)
            return new(Error: QuotationWriteError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Quotation not found.");

        if (existing.QuotationStatus == QuotationStatuses.Converted)
            return new(Error: QuotationWriteError.Conflict, ErrorCode: "QUOTATION_CONVERTED", Message: "Cannot modify sketch on a converted quotation.");

        var saved = await repository.UpdateSketchAsync(actorId, quotationId, fileName, contentType, storageKey, ct);
        return saved.Error == QuotationWriteError.None && saved.Data is not null
            ? new(MapQuotation(saved.Data))
            : new(Error: saved.Error, ErrorCode: saved.ErrorCode, Message: saved.Message);
    }

    public async Task<QuotationDiscountSettingsDto> GetDiscountSettingsAsync(CancellationToken ct) =>
        MapSettings(await repository.GetDiscountSettingsAsync(ct));

    public async Task<QuotationWriteResult<QuotationDiscountSettingsDto>> UpdateDiscountSettingsAsync(
        int actorId,
        UpdateQuotationDiscountSettingsRequest request,
        CancellationToken ct)
    {
        if (request.DefaultProfitPercent < 0m || request.DefaultProfitPercent > 500m)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_DEFAULT_PROFIT", Message: "Default profit margin must be between 0% and 500%.");

        if (request.DefaultDiscountPercent < 0m || request.DefaultDiscountPercent > OwnerMaxDiscountPercent)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_DEFAULT_DISCOUNT", Message: "Default discount must be between 0% and 50%.");

        if (request.AssistantMaxDeltaPercent < MinAssistantDeltaPercent || request.AssistantMaxDeltaPercent > MaxAssistantDeltaPercent)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_ASSISTANT_DELTA", Message: "Assistant permitted adjustment range must be between 1 and 5 percentage points.");

        var updated = await repository.UpdateDiscountSettingsAsync(
            actorId,
            Math.Round(request.DefaultProfitPercent, 2, MidpointRounding.AwayFromZero),
            Math.Round(request.DefaultDiscountPercent, 2, MidpointRounding.AwayFromZero),
            Math.Round(request.AssistantMaxDeltaPercent, 2, MidpointRounding.AwayFromZero),
            ct);

        return new(MapSettings(updated));
    }

    public async Task<IReadOnlyList<QuotationCustomerDto>> SearchCustomersAsync(string? search, CancellationToken ct) =>
        (await repository.SearchCustomersAsync(search, ct))
            .Select(c => new QuotationCustomerDto(c.CustomerId, c.FullName, c.PhoneNumber, c.WhatsappNumber, c.DeliveryAddress))
            .ToList();

    public async Task<QuotationWriteResult<QuotationCustomerDto>> CreateCustomerAsync(
        CreateQuotationCustomerRequest request,
        CancellationToken ct)
    {
        var name = request.FullName?.Trim() ?? string.Empty;
        var phone = request.PhoneNumber?.Trim() ?? string.Empty;
        if (name.Length < 2 || name.Length > 100)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_CUSTOMER_NAME", Message: "Customer name must be 2 to 100 characters.");
        if (phone.Length < 7 || phone.Length > 20)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_PHONE", Message: "Primary phone number must be 7 to 20 characters.");

        var whatsapp = string.IsNullOrWhiteSpace(request.WhatsappNumber) ? phone : request.WhatsappNumber.Trim();
        var address = string.IsNullOrWhiteSpace(request.DeliveryAddress) ? null : request.DeliveryAddress.Trim();

        var saved = await repository.CreateCustomerAsync(name, phone, whatsapp, address, ct);
        return saved.Error == QuotationWriteError.None && saved.Data is not null
            ? new(new QuotationCustomerDto(saved.Data.CustomerId, saved.Data.FullName, saved.Data.PhoneNumber, saved.Data.WhatsappNumber, saved.Data.DeliveryAddress))
            : new(Error: saved.Error, ErrorCode: saved.ErrorCode, Message: saved.Message);
    }

    private async Task<QuotationWriteResult<CustomQuotationWriteModel>> ValidateAndBuildModelAsync(
        bool isOwner,
        SaveCustomQuotationRequest request,
        CancellationToken ct)
    {
        var customerName = request.CustomerName?.Trim() ?? string.Empty;
        if (customerName.Length < 2 || customerName.Length > 100)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "CUSTOMER_NAME_REQUIRED", Message: "Please enter the customer's full name (2 to 100 characters).");

        var primaryPhone = request.PrimaryPhone?.Trim() ?? string.Empty;
        if (primaryPhone.Length < 7 || primaryPhone.Length > 20)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "PRIMARY_PHONE_REQUIRED", Message: "Please enter a valid primary phone number (7 to 20 characters).");

        if (!QuotationCategories.All.Contains(request.FurnitureCategory, StringComparer.Ordinal))
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_CATEGORY", Message: "Selected furniture category is not supported.");

        var itemName = request.ItemName?.Trim() ?? string.Empty;
        if (itemName.Length > 120)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "ITEM_NAME_TOO_LONG", Message: "Item name must be 120 characters or fewer.");

        var representativeName = string.IsNullOrWhiteSpace(request.RepresentativeName) ? null : request.RepresentativeName.Trim();
        if (representativeName is not null && representativeName.Length > 100)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "REPRESENTATIVE_NAME_TOO_LONG", Message: "Representative name must be 100 characters or fewer.");

        if (!QuotationTimberTypes.All.Contains(request.TimberType, StringComparer.Ordinal))
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_TIMBER", Message: "Selected timber type is not supported.");

        var description = request.FurnitureDescription?.Trim() ?? string.Empty;
        if (description.Length < 3)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "DESCRIPTION_REQUIRED", Message: "Furniture description is required (at least 3 characters).");

        if (request.Quantity <= 0 || request.Quantity > 500)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_QUANTITY", Message: "Quantity must be between 1 and 500.");

        if (request.RawMoratuwaCost < 0m || request.DeliveryCost < 0m || request.FinishingCost < 0m || request.OtherCosts < 0m)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "NEGATIVE_COST", Message: "Estimated costs cannot be negative.");

        if (request.TaxPercent < 0m || request.TaxPercent > 100m)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_TAX", Message: "Tax percentage must be between 0% and 100%.");

        if (request.DiscountPercent < 0m || request.DiscountPercent > OwnerMaxDiscountPercent)
            return new(Error: QuotationWriteError.DiscountOutOfRange, ErrorCode: "DISCOUNT_OUT_OF_RANGE", Message: "Discount percentage must be between 0% and 50%.");

        var settings = MapSettings(await repository.GetDiscountSettingsAsync(ct));

        // Profit margin is Owner-controlled; Assistants always use the Owner's default profit margin.
        var effectiveProfit = isOwner ? request.ProfitPercent : settings.DefaultProfitPercent;
        if (effectiveProfit < 0m || effectiveProfit > 500m)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_PROFIT", Message: "Profit percentage must be between 0% and 500%.");

        if (!isOwner && (request.DiscountPercent < settings.AssistantMinDiscountPercent || request.DiscountPercent > settings.AssistantMaxDiscountPercent))
        {
            return new(
                Error: QuotationWriteError.DiscountOutOfRange,
                ErrorCode: "DISCOUNT_OUT_OF_RANGE",
                Message: $"Sales Assistant discount must be between {settings.AssistantMinDiscountPercent:0.##}% and {settings.AssistantMaxDiscountPercent:0.##}% (Owner default {settings.DefaultDiscountPercent:0.##}% ± {settings.AssistantMaxDeltaPercent:0.##}%).");
        }

        var status = string.IsNullOrWhiteSpace(request.QuotationStatus)
            ? QuotationStatuses.Draft
            : request.QuotationStatus.Trim().ToUpperInvariant();

        if (!QuotationStatuses.EditableTargetStatuses.Contains(status))
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_STATUS", Message: "Quotation status must be DRAFT, PRICE_AGREED, or CANCELLED.");

        decimal? agreedPrice = request.AgreedPrice.HasValue
            ? Math.Round(request.AgreedPrice.Value, 2, MidpointRounding.AwayFromZero)
            : null;

        if (agreedPrice.HasValue && agreedPrice.Value <= 0m)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "INVALID_AGREED_PRICE", Message: "Final agreed price must be greater than zero.");

        if (status == QuotationStatuses.PriceAgreed && !agreedPrice.HasValue)
            return new(Error: QuotationWriteError.Validation, ErrorCode: "AGREED_PRICE_REQUIRED", Message: "Enter the final agreed price before marking a quotation as Price Agreed.");

        var raw = Math.Round(request.RawMoratuwaCost, 2, MidpointRounding.AwayFromZero);
        var delivery = Math.Round(request.DeliveryCost, 2, MidpointRounding.AwayFromZero);
        var finishing = Math.Round(request.FinishingCost, 2, MidpointRounding.AwayFromZero);
        var other = Math.Round(request.OtherCosts, 2, MidpointRounding.AwayFromZero);
        var profit = Math.Round(effectiveProfit, 2, MidpointRounding.AwayFromZero);
        var tax = Math.Round(request.TaxPercent, 2, MidpointRounding.AwayFromZero);
        var discount = Math.Round(request.DiscountPercent, 2, MidpointRounding.AwayFromZero);

        var calc = CalculatePricing(raw, delivery, finishing, other, profit, tax, discount, agreedPrice, request.Quantity);

        var whatsapp = string.IsNullOrWhiteSpace(request.WhatsappNumber) ? primaryPhone : request.WhatsappNumber.Trim();

        return new(new CustomQuotationWriteModel(
            customerName,
            primaryPhone,
            string.IsNullOrWhiteSpace(request.SecondaryPhone) ? null : request.SecondaryPhone.Trim(),
            whatsapp,
            string.IsNullOrWhiteSpace(request.DeliveryAddress) ? null : request.DeliveryAddress.Trim(),
            representativeName,
            string.IsNullOrWhiteSpace(request.CustomerNotes) ? null : request.CustomerNotes.Trim(),
            request.FurnitureCategory,
            itemName,
            request.TimberType,
            description,
            request.Quantity,
            string.IsNullOrWhiteSpace(request.DimensionsSpec) ? null : request.DimensionsSpec.Trim(),
            string.IsNullOrWhiteSpace(request.DesignNotes) ? null : request.DesignNotes.Trim(),
            raw,
            delivery,
            finishing,
            other,
            profit,
            tax,
            discount,
            calc.TotalEstimatedCost,
            calc.PriceAfterProfit,
            calc.TaxAmount,
            calc.DiscountAmount,
            calc.SuggestedSellingPrice,
            agreedPrice,
            status));
    }
}
