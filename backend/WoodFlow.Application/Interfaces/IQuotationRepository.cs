using WoodFlow.Domain;

namespace WoodFlow.Application.Interfaces;

public enum QuotationWriteError
{
    None,
    Validation,
    NotFound,
    Conflict,
    DiscountOutOfRange,
    DuplicatePhone
}

public sealed record QuotationWriteResult<T>(
    T? Data = default,
    QuotationWriteError Error = QuotationWriteError.None,
    string? ErrorCode = null,
    string? Message = null);

public sealed record CustomQuotationWriteModel(
    string CustomerName,
    string PrimaryPhone,
    string? SecondaryPhone,
    string? WhatsappNumber,
    string? DeliveryAddress,
    string? RepresentativeName,
    string? CustomerNotes,
    string FurnitureCategory,
    string ItemName,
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
    decimal TotalEstimatedCost,
    decimal PriceAfterProfit,
    decimal TaxAmount,
    decimal DiscountAmount,
    decimal SuggestedSellingPrice,
    decimal? AgreedPrice,
    string QuotationStatus);

public interface IQuotationRepository
{
    Task<IReadOnlyList<CustomQuotationRecord>> ListAsync(string? status, string? search, CancellationToken ct);
    Task<DTOs.QuotationSummaryCountsDto> GetSummaryCountsAsync(CancellationToken ct);
    Task<CustomQuotationRecord?> GetByIdAsync(int quotationId, CancellationToken ct);
    Task<QuotationWriteResult<CustomQuotationRecord>> CreateAsync(int actorId, CustomQuotationWriteModel model, CancellationToken ct);
    Task<QuotationWriteResult<CustomQuotationRecord>> UpdateAsync(int actorId, int quotationId, CustomQuotationWriteModel model, CancellationToken ct);
    Task<QuotationWriteResult<bool>> DeleteDraftAsync(int actorId, int quotationId, CancellationToken ct);
    Task<QuotationWriteResult<CustomQuotationRecord>> UpdateSketchAsync(
        int actorId,
        int quotationId,
        string fileName,
        string contentType,
        string storageKey,
        CancellationToken ct);
    Task<QuotationDiscountSettings> GetDiscountSettingsAsync(CancellationToken ct);
    Task<QuotationDiscountSettings> UpdateDiscountSettingsAsync(
        int actorId,
        decimal defaultProfitPercent,
        decimal defaultDiscountPercent,
        decimal assistantMaxDeltaPercent,
        CancellationToken ct);
    Task<IReadOnlyList<QuotationCustomerRecord>> SearchCustomersAsync(string? search, CancellationToken ct);
    Task<QuotationWriteResult<QuotationCustomerRecord>> CreateCustomerAsync(
        string fullName,
        string phoneNumber,
        string? whatsappNumber,
        string? deliveryAddress,
        CancellationToken ct);
}
