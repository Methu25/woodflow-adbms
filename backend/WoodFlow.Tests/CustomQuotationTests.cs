using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;
using WoodFlow.Domain;
using Xunit;

namespace WoodFlow.Tests;

public sealed class CustomQuotationTests
{
    [Fact]
    public void PricingFormula_AppliesQuantityThenMarkupThenDiscountThenTax()
    {
        // Unit = 50,000 + 5,000 + 10,000 + 5,000 = 70,000; Qty = 2 -> Total = 140,000
        // Profit (20% markup) = 140,000 * 1.20 = 168,000
        // Discount (5% first) = 8,400 -> 159,600
        // Tax (10% on discounted price) = 15,960 -> 175,560
        var pricing = QuotationService.CalculatePricing(
            rawMoratuwaCost: 50000m,
            deliveryCost: 5000m,
            finishingCost: 10000m,
            otherCosts: 5000m,
            profitPercent: 20m,
            taxPercent: 10m,
            discountPercent: 5m,
            agreedPrice: 170000m,
            quantity: 2);

        Assert.Equal(140000m, pricing.TotalEstimatedCost);
        Assert.Equal(168000m, pricing.PriceAfterProfit);
        Assert.Equal(8400m, pricing.DiscountAmount);
        Assert.Equal(15960m, pricing.TaxAmount);
        Assert.Equal(175560m, pricing.SuggestedSellingPrice);
        Assert.Equal(170000m, pricing.AgreedPrice);
    }

    [Fact]
    public async Task AssistantDiscount_WithinPermittedRange_Succeeds_AndOutsideRange_Fails()
    {
        var repo = new FakeQuotationRepository(defaultDiscount: 8m, maxDelta: 5m); // Assistant range: 3%..13%
        var service = new QuotationService(repo);

        var ok = await service.CreateAsync(actorId: 2, isOwner: false, SampleRequest(discountPercent: 13m), CancellationToken.None);
        Assert.Equal(QuotationWriteError.None, ok.Error);
        Assert.NotNull(ok.Data);

        var tooHigh = await service.CreateAsync(actorId: 2, isOwner: false, SampleRequest(discountPercent: 13.5m), CancellationToken.None);
        Assert.Equal(QuotationWriteError.DiscountOutOfRange, tooHigh.Error);
        Assert.Equal("DISCOUNT_OUT_OF_RANGE", tooHigh.ErrorCode);

        var tooLow = await service.CreateAsync(actorId: 2, isOwner: false, SampleRequest(discountPercent: 2.5m), CancellationToken.None);
        Assert.Equal(QuotationWriteError.DiscountOutOfRange, tooLow.Error);

        // Owner can apply discount outside assistant range (up to 50%)
        var ownerOk = await service.CreateAsync(actorId: 1, isOwner: true, SampleRequest(discountPercent: 25m), CancellationToken.None);
        Assert.Equal(QuotationWriteError.None, ownerOk.Error);
    }

    [Fact]
    public async Task DiscountSettings_EnforcesDeltaBetweenOneAndFive()
    {
        var repo = new FakeQuotationRepository();
        var service = new QuotationService(repo);

        var low = await service.UpdateDiscountSettingsAsync(1, new UpdateQuotationDiscountSettingsRequest(20m, 5m, 0.5m), CancellationToken.None);
        Assert.Equal(QuotationWriteError.Validation, low.Error);

        var high = await service.UpdateDiscountSettingsAsync(1, new UpdateQuotationDiscountSettingsRequest(20m, 5m, 6m), CancellationToken.None);
        Assert.Equal(QuotationWriteError.Validation, high.Error);

        var valid = await service.UpdateDiscountSettingsAsync(1, new UpdateQuotationDiscountSettingsRequest(25m, 2m, 5m), CancellationToken.None);
        Assert.Equal(QuotationWriteError.None, valid.Error);
        Assert.Equal(25m, valid.Data!.DefaultProfitPercent);
        Assert.Equal(0m, valid.Data.AssistantMinDiscountPercent); // clamped at 0%
        Assert.Equal(7m, valid.Data.AssistantMaxDiscountPercent);
    }

    [Fact]
    public async Task DeleteDraft_AllowsDraftOnly_AndBlocksPriceAgreedOrConverted()
    {
        var repo = new FakeQuotationRepository();
        var service = new QuotationService(repo);

        var draft = await service.CreateAsync(1, true, SampleRequest(status: QuotationStatuses.Draft), CancellationToken.None);
        var agreed = await service.CreateAsync(1, true, SampleRequest(status: QuotationStatuses.PriceAgreed, agreedPrice: 90000m), CancellationToken.None);

        var deleteAgreed = await service.DeleteDraftAsync(1, agreed.Data!.QuotationId, CancellationToken.None);
        Assert.Equal(QuotationWriteError.Conflict, deleteAgreed.Error);
        Assert.Equal("ONLY_DRAFTS_DELETABLE", deleteAgreed.ErrorCode);

        var deleteDraft = await service.DeleteDraftAsync(1, draft.Data!.QuotationId, CancellationToken.None);
        Assert.Equal(QuotationWriteError.None, deleteDraft.Error);
    }

    [Fact]
    public async Task PriceAgreedStatus_RequiresPositiveAgreedPrice()
    {
        var repo = new FakeQuotationRepository();
        var service = new QuotationService(repo);

        var missing = await service.CreateAsync(1, true, SampleRequest(status: QuotationStatuses.PriceAgreed, agreedPrice: null), CancellationToken.None);
        Assert.Equal(QuotationWriteError.Validation, missing.Error);
        Assert.Equal("AGREED_PRICE_REQUIRED", missing.ErrorCode);
    }

    [Fact]
    public async Task AssistantProfitMargin_AlwaysUsesOwnerDefault()
    {
        var repo = new FakeQuotationRepository(defaultProfit: 22m, defaultDiscount: 5m, maxDelta: 3m);
        var service = new QuotationService(repo);

        // Even if assistant submits 5%, backend enforces Owner's 22% default profit margin
        var saved = await service.CreateAsync(actorId: 2, isOwner: false, SampleRequest(profitPercent: 5m), CancellationToken.None);
        Assert.Equal(QuotationWriteError.None, saved.Error);
        Assert.Equal(22m, saved.Data!.Pricing.ProfitPercent);
    }

    private static SaveCustomQuotationRequest SampleRequest(
        decimal discountPercent = 5m,
        string status = QuotationStatuses.Draft,
        decimal? agreedPrice = null,
        decimal profitPercent = 20m) => new(
            CustomerName: "Sunil Jayakody",
            PrimaryPhone: "0774581290",
            SecondaryPhone: "0711111111",
            WhatsappNumber: "0774581290",
            DeliveryAddress: "No 45, Pannipitiya Road, Kottawa",
            RepresentativeName: "Ruwan (Broker)",
            CustomerNotes: "Call before delivery",
            FurnitureCategory: "Almari",
            ItemName: "3-Door Teak Almari",
            TimberType: "Teak",
            FurnitureDescription: "3-Door Teak Almari with fitted mirror",
            Quantity: 1,
            DimensionsSpec: "78x60x24 in",
            DesignNotes: "Matte polish",
            RawMoratuwaCost: 60000m,
            DeliveryCost: 5000m,
            FinishingCost: 12000m,
            OtherCosts: 3000m,
            ProfitPercent: profitPercent,
            TaxPercent: 0m,
            DiscountPercent: discountPercent,
            AgreedPrice: agreedPrice,
            QuotationStatus: status);

    private sealed class FakeQuotationRepository(decimal defaultProfit = 20m, decimal defaultDiscount = 5m, decimal maxDelta = 3m) : IQuotationRepository
    {
        private readonly List<CustomQuotationRecord> _items = [];
        private QuotationDiscountSettings _settings = new(defaultProfit, defaultDiscount, maxDelta, 1, DateTimeOffset.UtcNow);
        private int _nextId = 1;

        public Task<IReadOnlyList<CustomQuotationRecord>> ListAsync(string? status, string? search, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CustomQuotationRecord>>(_items.ToList());

        public Task<QuotationSummaryCountsDto> GetSummaryCountsAsync(CancellationToken ct) =>
            Task.FromResult(new QuotationSummaryCountsDto(
                MonthlyConfirmedOrdersCount: 0,
                DraftCount: _items.Count(x => x.QuotationStatus == QuotationStatuses.Draft),
                PriceAgreedCount: _items.Count(x => x.QuotationStatus == QuotationStatuses.PriceAgreed),
                ConvertedCount: _items.Count(x => x.QuotationStatus == QuotationStatuses.Converted),
                CancelledCount: _items.Count(x => x.QuotationStatus == QuotationStatuses.Cancelled)));

        public Task<CustomQuotationRecord?> GetByIdAsync(int quotationId, CancellationToken ct) =>
            Task.FromResult(_items.FirstOrDefault(x => x.QuotationId == quotationId));

        public Task<QuotationWriteResult<CustomQuotationRecord>> CreateAsync(int actorId, CustomQuotationWriteModel model, CancellationToken ct)
        {
            var id = _nextId++;
            var rec = new CustomQuotationRecord(
                id, $"QT-20261228-{id:D4}", 1, model.CustomerName, model.PrimaryPhone, model.WhatsappNumber, model.DeliveryAddress,
                model.SecondaryPhone, model.RepresentativeName, model.CustomerNotes, model.FurnitureCategory, model.ItemName, model.TimberType, model.FurnitureDescription,
                model.Quantity, model.DimensionsSpec, model.DesignNotes, null, null, null,
                model.RawMoratuwaCost, model.DeliveryCost, model.FinishingCost, model.OtherCosts,
                model.ProfitPercent, model.TaxPercent, model.DiscountPercent,
                model.TotalEstimatedCost, model.PriceAfterProfit, model.TaxAmount, model.DiscountAmount,
                model.SuggestedSellingPrice, model.AgreedPrice, model.QuotationStatus,
                actorId, "Owner", actorId, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            _items.Add(rec);
            return Task.FromResult(new QuotationWriteResult<CustomQuotationRecord>(rec));
        }

        public Task<QuotationWriteResult<CustomQuotationRecord>> UpdateAsync(int actorId, int quotationId, CustomQuotationWriteModel model, CancellationToken ct)
        {
            var idx = _items.FindIndex(x => x.QuotationId == quotationId);
            if (idx < 0) return Task.FromResult(new QuotationWriteResult<CustomQuotationRecord>(Error: QuotationWriteError.NotFound));
            var old = _items[idx];
            var updated = old with
            {
                DiscountPercent = model.DiscountPercent,
                SuggestedSellingPrice = model.SuggestedSellingPrice,
                AgreedPrice = model.AgreedPrice,
                QuotationStatus = model.QuotationStatus,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _items[idx] = updated;
            return Task.FromResult(new QuotationWriteResult<CustomQuotationRecord>(updated));
        }

        public Task<QuotationWriteResult<bool>> DeleteDraftAsync(int actorId, int quotationId, CancellationToken ct)
        {
            var removed = _items.RemoveAll(x => x.QuotationId == quotationId) > 0;
            return Task.FromResult(new QuotationWriteResult<bool>(removed));
        }

        public Task<QuotationWriteResult<CustomQuotationRecord>> UpdateSketchAsync(int actorId, int quotationId, string fileName, string contentType, string storageKey, CancellationToken ct)
        {
            var idx = _items.FindIndex(x => x.QuotationId == quotationId);
            if (idx < 0) return Task.FromResult(new QuotationWriteResult<CustomQuotationRecord>(Error: QuotationWriteError.NotFound));
            _items[idx] = _items[idx] with { SketchFileName = fileName, SketchContentType = contentType, SketchStorageKey = storageKey };
            return Task.FromResult(new QuotationWriteResult<CustomQuotationRecord>(_items[idx]));
        }

        public Task<QuotationDiscountSettings> GetDiscountSettingsAsync(CancellationToken ct) => Task.FromResult(_settings);

        public Task<QuotationDiscountSettings> UpdateDiscountSettingsAsync(int actorId, decimal defaultProfitPercent, decimal defaultDiscountPercent, decimal assistantMaxDeltaPercent, CancellationToken ct)
        {
            _settings = new QuotationDiscountSettings(defaultProfitPercent, defaultDiscountPercent, assistantMaxDeltaPercent, actorId, DateTimeOffset.UtcNow);
            return Task.FromResult(_settings);
        }

        public Task<IReadOnlyList<QuotationCustomerRecord>> SearchCustomersAsync(string? search, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<QuotationCustomerRecord>>([]);

        public Task<QuotationWriteResult<QuotationCustomerRecord>> CreateCustomerAsync(string fullName, string phoneNumber, string? whatsappNumber, string? deliveryAddress, CancellationToken ct) =>
            Task.FromResult(new QuotationWriteResult<QuotationCustomerRecord>(
                new QuotationCustomerRecord(1, fullName, phoneNumber, whatsappNumber, deliveryAddress, DateTimeOffset.UtcNow)));
    }
}
