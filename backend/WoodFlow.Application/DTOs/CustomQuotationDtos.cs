namespace WoodFlow.Application.DTOs;

public sealed record QuotationDiscountSettingsDto(
    decimal DefaultProfitPercent,
    decimal DefaultDiscountPercent,
    decimal AssistantMaxDeltaPercent,
    decimal AssistantMinDiscountPercent,
    decimal AssistantMaxDiscountPercent,
    DateTimeOffset UpdatedAt);

public sealed record UpdateQuotationDiscountSettingsRequest(
    decimal DefaultProfitPercent,
    decimal DefaultDiscountPercent,
    decimal AssistantMaxDeltaPercent);

public sealed record QuotationCustomerDto(
    int CustomerId,
    string FullName,
    string PhoneNumber,
    string? WhatsappNumber,
    string? DeliveryAddress);

public sealed record CreateQuotationCustomerRequest(
    string FullName,
    string PhoneNumber,
    string? WhatsappNumber,
    string? DeliveryAddress);

public sealed record QuotationPricingBreakdownDto(
    decimal RawMoratuwaCost,
    decimal DeliveryCost,
    decimal FinishingCost,
    decimal OtherCosts,
    decimal TotalEstimatedCost,
    decimal ProfitPercent,
    decimal PriceAfterProfit,
    decimal TaxPercent,
    decimal TaxAmount,
    decimal DiscountPercent,
    decimal DiscountAmount,
    decimal SuggestedSellingPrice,
    decimal? AgreedPrice);

public sealed record CustomQuotationDto(
    int QuotationId,
    string QuotationNumber,
    int CustomerId,
    string CustomerName,
    string PrimaryPhone,
    string? WhatsappNumber,
    string? DeliveryAddress,
    string? SecondaryPhone,
    string? RepresentativeName,
    string? CustomerNotes,
    string FurnitureCategory,
    string ItemName,
    string TimberType,
    string FurnitureDescription,
    int Quantity,
    string? DimensionsSpec,
    string? DesignNotes,
    bool HasSketch,
    string? SketchFileName,
    string? SketchUrl,
    QuotationPricingBreakdownDto Pricing,
    string QuotationStatus,
    string? CreatedByName,
    int? LinkedOrderId,
    string? LinkedOrderNumber,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveCustomQuotationRequest(
    string CustomerName,
    string PrimaryPhone,
    string? SecondaryPhone,
    string? WhatsappNumber,
    string? DeliveryAddress,
    string? RepresentativeName,
    string? CustomerNotes,
    string FurnitureCategory,
    string? ItemName,
    string TimberType,
    string FurnitureDescription,
    int Quantity,
    string? DimensionsSpec,
    string? DesignNotes,
    decimal RawMoratuwaCost,
    decimal DeliveryCost,
    decimal FinishingCost,
    decimal OtherCosts,
    decimal ProfitPercent,
    decimal TaxPercent,
    decimal DiscountPercent,
    decimal? AgreedPrice,
    string? QuotationStatus);

public sealed record QuotationSummaryCountsDto(
    int MonthlyConfirmedOrdersCount,
    int DraftCount,
    int PriceAgreedCount,
    int ConvertedCount,
    int CancelledCount);

public sealed record QuotationWorkspaceContextDto(
    IReadOnlyList<CustomQuotationDto> Quotations,
    QuotationSummaryCountsDto Summary,
    QuotationDiscountSettingsDto DiscountSettings,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> TimberTypes);
