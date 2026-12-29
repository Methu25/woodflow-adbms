using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;
using WoodFlow.Domain;
using Xunit;

namespace WoodFlow.Tests;

public sealed class CustomOrderPaymentTests
{
    [Fact]
    public async Task CashPayment_WithoutUpload_Succeeds_AndRecordsAssistantAndZeroBalance()
    {
        var (qRepo, pRepo, service) = CreateHarness(agreedPrice: 120000m, whatsapp: "0774581290");

        var result = await service.RecordFullPaymentAsync(
            actorId: 7,
            actorName: "Kasun Perera",
            new RecordFullPaymentCommand(
                QuotationId: 1,
                AmountPaid: 120000m,
                PaymentMethod: "CASH",
                ReferenceNumber: null,
                PaymentReceivedConfirmed: true,
                IdempotencyKey: "key-cash-1",
                ProofFileName: null,
                ProofContentType: null,
                ProofStorageKey: null),
            CancellationToken.None);

        Assert.Equal(CustomOrderPaymentError.None, result.Error);
        Assert.NotNull(result.Data);
        Assert.Equal(120000m, result.Data!.AmountPaid);
        Assert.Equal(0m, result.Data.RemainingBalance);
        Assert.Equal("CASH", result.Data.PaymentMethod);
        Assert.Equal("Kasun Perera", result.Data.RecordedByName);
        Assert.Equal(7, result.Data.RecordedByUserId);
        Assert.False(result.Data.HasProofImage);
        Assert.Equal("JOB-2612-0001", result.Data.LinkedJobTicketNo);
        Assert.Equal("READY", result.Data.WhatsappStatus);
        Assert.Contains("https://wa.me/94774581290?text=", result.Data.WhatsappShareUrl);
        Assert.Equal(1, pRepo.ConfirmCalls);
        Assert.Equal(QuotationStatuses.Converted, (await qRepo.GetByIdAsync(1, CancellationToken.None))!.QuotationStatus);
    }

    [Fact]
    public async Task CardPayment_Succeeds_WithoutAndWithOptionalTerminalReceipt()
    {
        var (_, _, serviceNoFile) = CreateHarness(agreedPrice: 85000m);
        var r1 = await serviceNoFile.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 85000m, "CARD", "TERM-901", true, "card-1", null, null, null),
            CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.None, r1.Error);
        Assert.False(r1.Data!.HasProofImage);

        var (_, _, serviceWithFile) = CreateHarness(agreedPrice: 85000m);
        var r2 = await serviceWithFile.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 85000m, "CARD", "TERM-902", true, "card-2", "slip.jpg", "image/jpeg", "pay-qt-1-abc.jpg"),
            CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.None, r2.Error);
        Assert.True(r2.Data!.HasProofImage);
        Assert.Equal("/api/custom-orders/receipts/1/proof", r2.Data.ProofUrl);
    }

    [Fact]
    public async Task BankTransfer_RequiresReceiptUpload_AndSucceedsWithValidImage()
    {
        var (_, pRepo, service) = CreateHarness(agreedPrice: 95000m);

        var missing = await service.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 95000m, "BANK_TRANSFER", "BOC-7721", true, "bank-1", null, null, null),
            CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.Validation, missing.Error);
        Assert.Equal("BANK_RECEIPT_REQUIRED", missing.ErrorCode);
        Assert.Equal(0, pRepo.ConfirmCalls);

        var ok = await service.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 95000m, "BANK_TRANSFER", "BOC-7721", true, "bank-2", "bank-slip.png", "image/png", "pay-qt-1-bank.png"),
            CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.None, ok.Error);
        Assert.True(ok.Data!.HasProofImage);
        Assert.Equal(1, pRepo.ConfirmCalls);
    }

    [Fact]
    public async Task BelowOneThirdAdvance_Overpayment_AndUnconfirmedPayment_AreRejected()
    {
        var (_, pRepo, service) = CreateHarness(agreedPrice: 100000m);

        var belowAdvance = await service.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 30000m, "CASH", null, true, "part-1", null, null, null),
            CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.Validation, belowAdvance.Error);
        Assert.Equal("DEPOSIT_BELOW_THRESHOLD", belowAdvance.ErrorCode);

        var over = await service.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 105000m, "CASH", null, true, "over-1", null, null, null),
            CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.Validation, over.Error);
        Assert.Equal("OVERPAYMENT_NOT_ALLOWED", over.ErrorCode);

        var unconfirmed = await service.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 40000m, "CASH", null, false, "unconf-1", null, null, null),
            CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.Validation, unconfirmed.Error);
        Assert.Equal("PAYMENT_CONFIRMATION_REQUIRED", unconfirmed.ErrorCode);
        Assert.Equal(0, pRepo.ConfirmCalls);
    }

    [Fact]
    public async Task MandatoryAdvanceOrHigher_DeductsRemainingBalance_AndCreatesSingleWorkshopJob()
    {
        var (_, pRepo, service) = CreateHarness(agreedPrice: 120000m);

        // Customer pays Rs. 50,000 (>= Rs. 40,000 mandatory 1/3 advance)
        var result = await service.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 50000m, "CASH", null, true, "adv-1", null, null, null),
            CancellationToken.None);

        Assert.Equal(CustomOrderPaymentError.None, result.Error);
        Assert.Equal(50000m, result.Data!.AmountPaid);
        Assert.Equal(70000m, result.Data.RemainingBalance);
        Assert.Equal("ADVANCE_DEPOSIT", result.Data.PaymentType);
        Assert.Equal("JOB-2612-0001", result.Data.LinkedJobTicketNo);
        Assert.Equal(1, pRepo.ConfirmCalls);
    }

    [Fact]
    public async Task RepeatedSubmission_DoesNotCreateDuplicatePaymentOrOrder()
    {
        var (_, pRepo, service) = CreateHarness(agreedPrice: 110000m);

        var first = await service.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 110000m, "CASH", null, true, "idem-1", null, null, null),
            CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.None, first.Error);
        Assert.False(first.Data!.WasDuplicate);

        var second = await service.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 110000m, "CASH", null, true, "idem-1", null, null, null),
            CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.None, second.Error);
        Assert.True(second.Data!.WasDuplicate);
        Assert.Equal(first.Data.ReceiptNumber, second.Data.ReceiptNumber);
        Assert.Equal(first.Data.OrderNumber, second.Data.OrderNumber);
        Assert.Equal(1, pRepo.ConfirmCalls);
    }

    [Fact]
    public async Task WhatsAppFailure_DoesNotReversePaymentOrDuplicateOrder()
    {
        var (_, pRepo, service) = CreateHarness(agreedPrice: 75000m, whatsapp: "0771234567", throwOnWhatsAppUpdate: true);

        var result = await service.RecordFullPaymentAsync(
            2, "Nimali",
            new RecordFullPaymentCommand(1, 75000m, "CASH", null, true, "wa-fail-1", null, null, null),
            CancellationToken.None);

        Assert.Equal(CustomOrderPaymentError.None, result.Error);
        Assert.Equal("SUCCEEDED", result.Data!.PaymentStatus);
        Assert.Equal("CONFIRMED", result.Data.OrderStatus);
        Assert.Equal("FAILED", result.Data.WhatsappStatus);
        Assert.Equal(1, pRepo.ConfirmCalls);
    }

    private static (StubQuotationRepo, StubPaymentRepo, CustomOrderPaymentService) CreateHarness(
        decimal agreedPrice,
        string? whatsapp = "0771234567",
        bool throwOnWhatsAppUpdate = false)
    {
        var qRepo = new StubQuotationRepo(agreedPrice, whatsapp);
        var pRepo = new StubPaymentRepo(qRepo, throwOnWhatsAppUpdate);
        return (qRepo, pRepo, new CustomOrderPaymentService(qRepo, pRepo));
    }

    private sealed class StubQuotationRepo(decimal agreedPrice, string? whatsapp) : IQuotationRepository
    {
        public CustomQuotationRecord Record { get; set; } = new(
            1, "QT-20261229-0001", 1, "Sunil Jayakody", whatsapp ?? "", whatsapp, "Kottawa",
            null, null, null, "Almari", "3-Door Teak Almari", "Teak", "3-Door Teak Almari", 1, null, null, null, null, null,
            50000m, 5000m, 10000m, 0m, 20m, 0m, 5m, 65000m, 78000m, 0m, 3900m, 74100m,
            agreedPrice, QuotationStatuses.PriceAgreed, 1, "Owner", 1, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        public Task<CustomQuotationRecord?> GetByIdAsync(int quotationId, CancellationToken ct) =>
            Task.FromResult(quotationId == 1 ? Record : null);

        public Task<IReadOnlyList<CustomQuotationRecord>> ListAsync(string? status, string? search, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CustomQuotationRecord>>([Record]);
        public Task<QuotationSummaryCountsDto> GetSummaryCountsAsync(CancellationToken ct) =>
            Task.FromResult(new QuotationSummaryCountsDto(0, 0, 1, 0, 0));
        public Task<QuotationWriteResult<CustomQuotationRecord>> CreateAsync(int actorId, CustomQuotationWriteModel model, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<QuotationWriteResult<CustomQuotationRecord>> UpdateAsync(int actorId, int quotationId, CustomQuotationWriteModel model, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<QuotationWriteResult<bool>> DeleteDraftAsync(int actorId, int quotationId, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<QuotationWriteResult<CustomQuotationRecord>> UpdateSketchAsync(int actorId, int quotationId, string fileName, string contentType, string storageKey, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<QuotationDiscountSettings> GetDiscountSettingsAsync(CancellationToken ct) =>
            Task.FromResult(new QuotationDiscountSettings(20m, 5m, 3m, 1, DateTimeOffset.UtcNow));
        public Task<QuotationDiscountSettings> UpdateDiscountSettingsAsync(int actorId, decimal defaultProfitPercent, decimal defaultDiscountPercent, decimal assistantMaxDeltaPercent, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<QuotationCustomerRecord>> SearchCustomersAsync(string? search, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<QuotationCustomerRecord>>([]);
        public Task<QuotationWriteResult<QuotationCustomerRecord>> CreateCustomerAsync(string fullName, string phoneNumber, string? whatsappNumber, string? deliveryAddress, CancellationToken ct) =>
            throw new NotImplementedException();
    }

    private sealed class StubPaymentRepo(StubQuotationRepo qRepo, bool throwOnWhatsAppUpdate) : ICustomOrderPaymentRepository
    {
        public int ConfirmCalls { get; private set; }
        private CustomOrderPaymentReceiptDto? _saved;

        public Task<CustomOrderPaymentResult<CustomOrderPaymentReceiptDto>> ConfirmFullPaymentAsync(
            int actorId,
            string actorName,
            RecordFullPaymentCommand command,
            CancellationToken ct)
        {
            ConfirmCalls++;
            var hasProof = !string.IsNullOrWhiteSpace(command.ProofStorageKey);
            _saved = new CustomOrderPaymentReceiptDto(
                DepositId: 1,
                ReceiptNumber: "RCP-20261229-0001",
                OrderId: 1,
                OrderNumber: "ORD-20261229-0001",
                QuotationId: command.QuotationId,
                QuotationNumber: qRepo.Record.QuotationNumber,
                CustomerName: qRepo.Record.CustomerName,
                CustomerPhone: qRepo.Record.PrimaryPhone,
                CustomerWhatsapp: qRepo.Record.WhatsappNumber,
                FinalOrderTotal: qRepo.Record.AgreedPrice ?? command.AmountPaid,
                AmountPaid: command.AmountPaid,
                RemainingBalance: Math.Max(0m, (qRepo.Record.AgreedPrice ?? command.AmountPaid) - command.AmountPaid),
                PaymentMethod: command.PaymentMethod,
                PaymentType: command.AmountPaid >= (qRepo.Record.AgreedPrice ?? command.AmountPaid) ? "FULL_PAYMENT" : "ADVANCE_DEPOSIT",
                PaymentStatus: "SUCCEEDED",
                OrderStatus: "CONFIRMED",
                ReferenceNumber: command.ReferenceNumber,
                PaymentDate: DateTimeOffset.UtcNow,
                RecordedByUserId: actorId,
                RecordedByName: actorName,
                HasProofImage: hasProof,
                ProofFileName: command.ProofFileName,
                ProofUrl: hasProof ? "/api/custom-orders/receipts/1/proof" : null,
                LinkedJobId: 1,
                LinkedJobTicketNo: "JOB-2612-0001",
                LinkedJobStage: "DESIGN_APPROVAL",
                WhatsappStatus: "READY",
                WhatsappShareUrl: null,
                WhatsappNotice: null,
                WasDuplicate: false);

            qRepo.Record = qRepo.Record with
            {
                QuotationStatus = QuotationStatuses.Converted,
                LinkedOrderId = 1,
                LinkedOrderNumber = "ORD-20261229-0001"
            };
            return Task.FromResult(new CustomOrderPaymentResult<CustomOrderPaymentReceiptDto>(_saved));
        }

        public Task<CustomOrderPaymentReceiptDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct) =>
            Task.FromResult(_saved);

        public Task<CustomOrderPaymentReceiptDto?> GetByDepositIdAsync(int depositId, CancellationToken ct) =>
            Task.FromResult(_saved);

        public Task<ProofFileRecord?> GetProofMetadataAsync(int depositId, CancellationToken ct) =>
            Task.FromResult<ProofFileRecord?>(null);

        public Task UpdateWhatsAppBridgeAsync(int depositId, string status, string? shareUrl, CancellationToken ct)
        {
            if (throwOnWhatsAppUpdate) throw new InvalidOperationException("Simulated WhatsApp bridge outage");
            if (_saved is not null) _saved = _saved with { WhatsappStatus = status, WhatsappShareUrl = shareUrl };
            return Task.CompletedTask;
        }
    }
}
