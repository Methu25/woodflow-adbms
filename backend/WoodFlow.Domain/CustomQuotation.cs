namespace WoodFlow.Domain;

public static class QuotationCategories
{
    public static readonly IReadOnlyList<string> All = Array.AsReadOnly(new[]
    {
        "Almari",
        "Dining Table and Chairs",
        "Wooden Chair Settee",
        "Chairs",
        "Other"
    });
}

public static class QuotationTimberTypes
{
    public static readonly IReadOnlyList<string> All = Array.AsReadOnly(new[]
    {
        "Teak",
        "Mahogany",
        "Nadun",
        "Buruta",
        "Other"
    });
}

public static class QuotationStatuses
{
    public const string Draft = "DRAFT";
    public const string PriceAgreed = "PRICE_AGREED";
    public const string Converted = "CONVERTED";
    public const string Cancelled = "CANCELLED";

    public static readonly IReadOnlySet<string> EditableTargetStatuses = new HashSet<string>(
        new[] { Draft, PriceAgreed, Cancelled },
        StringComparer.Ordinal);
}

public sealed record QuotationDiscountSettings(
    decimal DefaultProfitPercent,
    decimal DefaultDiscountPercent,
    decimal AssistantMaxDeltaPercent,
    int? UpdatedBy,
    DateTimeOffset UpdatedAt);

public sealed record QuotationCustomerRecord(
    int CustomerId,
    string FullName,
    string PhoneNumber,
    string? WhatsappNumber,
    string? DeliveryAddress,
    DateTimeOffset CreatedAt);

public sealed record CustomQuotationRecord(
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
    string? SketchFileName,
    string? SketchContentType,
    string? SketchStorageKey,
    decimal RawMoratuwaCost,
    decimal DeliveryCost,
    decimal FinishingCost,
    decimal OtherCosts,
    decimal ProfitPercent,
    decimal TaxPercent,
    decimal DiscountPercent,
    decimal TotalEstimatedCost,
    decimal PriceAfterProfit,
    decimal TaxAmount,
    decimal DiscountAmount,
    decimal SuggestedSellingPrice,
    decimal? AgreedPrice,
    string QuotationStatus,
    int? CreatedBy,
    string? CreatedByName,
    int? UpdatedBy,
    int? LinkedOrderId,
    string? LinkedOrderNumber,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
