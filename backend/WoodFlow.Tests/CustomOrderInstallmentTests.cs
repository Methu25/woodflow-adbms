using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;
using WoodFlow.Domain;
using Xunit;

namespace WoodFlow.Tests;

public sealed class CustomOrderInstallmentTests
{
    [Fact]
    public void Calculator_PercentageCharge_ThreeInstallments_KeepInShop_ComputesExactTotals()
    {
        var result = InstallmentPlanCalculator.Calculate(
            originalAgreedPrice: 100_000m,
            chargeType: "PERCENT",
            chargeValue: 10m,
            minInitialPaymentPercent: 50m,
            initialPaymentAmount: 55_000m,
            installmentCount: 3,
            collectionOption: "KEEP_IN_SHOP",
            completionDiscountPercent: 5m);

        Assert.Equal(10_000m, result.AdditionalChargeAmount);
        Assert.Equal(110_000m, result.FinalInstallmentTotal);
        Assert.Equal(55_000m, result.MinInitialPaymentAmount);
        Assert.Equal(55_000m, result.RemainingAfterInitial);
        Assert.Equal(5_500m, result.EligibleCompletionDiscountAmount);
        Assert.Equal(3, result.ScheduledInstallmentAmounts.Count);
        Assert.Equal(55_000m, result.ScheduledInstallmentAmounts.Sum());
    }

    [Fact]
    public void Calculator_FixedCharge_SixInstallments_EarlyCollection_HasZeroCompletionDiscount()
    {
        var result = InstallmentPlanCalculator.Calculate(
            originalAgreedPrice: 100_000m,
            chargeType: "FIXED",
            chargeValue: 5_000m,
            minInitialPaymentPercent: 50m,
            initialPaymentAmount: 52_500m,
            installmentCount: 6,
            collectionOption: "EARLY_COLLECTION",
            completionDiscountPercent: 5m);

        Assert.Equal(5_000m, result.AdditionalChargeAmount);
        Assert.Equal(105_000m, result.FinalInstallmentTotal);
        Assert.Equal(52_500m, result.MinInitialPaymentAmount);
        Assert.Equal(0m, result.CompletionDiscountPercent);
        Assert.Equal(0m, result.EligibleCompletionDiscountAmount);
        Assert.Equal(6, result.ScheduledInstallmentAmounts.Count);
        Assert.Equal(52_500m, result.ScheduledInstallmentAmounts.Sum());
    }

    [Fact]
    public void Calculator_FinalSettlement_AppliesOptionADiscount_OnlyWhenNotYetApplied()
    {
        var (discA, finalA) = InstallmentPlanCalculator.CalculateFinalSettlement(
            remainingBalance: 20_000m,
            collectionOption: "KEEP_IN_SHOP",
            completionDiscountAmount: 5_500m,
            completionDiscountAlreadyApplied: false);
        Assert.Equal(5_500m, discA);
        Assert.Equal(14_500m, finalA);

        var (discB, finalB) = InstallmentPlanCalculator.CalculateFinalSettlement(
            remainingBalance: 20_000m,
            collectionOption: "EARLY_COLLECTION",
            completionDiscountAmount: 5_500m,
            completionDiscountAlreadyApplied: false);
        Assert.Equal(0m, discB);
        Assert.Equal(20_000m, finalB);
    }

    [Fact]
    public void Calculator_ValidateCustomDueDates_RequiresExactAscendingDates()
    {
        var valid = new[] { new DateOnly(2027, 1, 15), new DateOnly(2027, 2, 15), new DateOnly(2027, 3, 15) };
        Assert.Null(InstallmentPlanCalculator.ValidateCustomDueDates(valid, 3));

        var wrongOrder = new[] { new DateOnly(2027, 2, 15), new DateOnly(2027, 1, 15), new DateOnly(2027, 3, 15) };
        Assert.NotNull(InstallmentPlanCalculator.ValidateCustomDueDates(wrongOrder, 3));

        var wrongCount = new[] { new DateOnly(2027, 1, 15), new DateOnly(2027, 2, 15) };
        Assert.NotNull(InstallmentPlanCalculator.ValidateCustomDueDates(wrongCount, 3));
    }

    [Fact]
    public async Task CreateAgreement_RejectsNonOwnerAndBelow50PercentAndMissingBankProof()
    {
        var (service, _, _, _) = BuildFixture(agreedPrice: 100_000m);
        var dates = new[] { new DateOnly(2027, 1, 15), new DateOnly(2027, 2, 15), new DateOnly(2027, 3, 15) };

        // Assistant cannot approve trusted-customer installment agreement
        var nonOwner = await service.CreateAgreementAsync(2, "Assistant", "SALES_ASSISTANT",
            ValidCreateCommand(dates, initialAmount: 55_000m, method: "CASH"), CancellationToken.None);
        Assert.Equal("OWNER_APPROVAL_REQUIRED", nonOwner.ErrorCode);

        // Initial payment below 50% (e.g., 1/3 = 36,666.67 on 110,000 total) must be rejected
        var below50 = await service.CreateAgreementAsync(1, "Owner", "OWNER",
            ValidCreateCommand(dates, initialAmount: 40_000m, method: "CASH"), CancellationToken.None);
        Assert.Equal("INITIAL_PAYMENT_BELOW_50_PERCENT", below50.ErrorCode);

        // Bank transfer without receipt proof image must be rejected
        var noBankProof = await service.CreateAgreementAsync(1, "Owner", "OWNER",
            ValidCreateCommand(dates, initialAmount: 55_000m, method: "BANK_TRANSFER", proofKey: null), CancellationToken.None);
        Assert.Equal("BANK_RECEIPT_REQUIRED", noBankProof.ErrorCode);
    }

    [Fact]
    public async Task CreateAgreement_ValidOwnerRequest_CreatesOnce_AndDuplicateReturnsExistingIdempotently()
    {
        var (service, quotes, instRepo, _) = BuildFixture(agreedPrice: 100_000m);
        var dates = new[] { new DateOnly(2027, 1, 15), new DateOnly(2027, 2, 15), new DateOnly(2027, 3, 15) };

        var first = await service.CreateAgreementAsync(1, "Owner", "OWNER",
            ValidCreateCommand(dates, initialAmount: 55_000m, method: "CASH"), CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.None, first.Error);
        Assert.NotNull(first.Data);
        Assert.False(first.Data!.WasDuplicate);
        Assert.Equal(1, instRepo.CreateCalls);
        Assert.Equal("READY", first.Data.Receipt.WhatsappStatus);
        var decodedWa = Uri.UnescapeDataString(first.Data.Receipt.WhatsappShareUrl ?? string.Empty);
        Assert.Contains("Payment Plan: Installment Plan", decodedWa);
        Assert.Contains("Payment Type: Installment Initial Payment", decodedWa);
        Assert.Contains("Payment Method: Cash", decodedWa);

        // Simulate quotation now CONVERTED and retried
        quotes.Status = "CONVERTED";
        var retry = await service.CreateAgreementAsync(1, "Owner", "OWNER",
            ValidCreateCommand(dates, initialAmount: 55_000m, method: "CASH"), CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.None, retry.Error);
        Assert.True(retry.Data!.WasDuplicate);
        Assert.Equal(1, instRepo.CreateCalls);
    }

    [Fact]
    public async Task RecordInstallmentPayment_RejectsOverpayment_AndSurvivesWhatsAppFailure()
    {
        var (service, _, instRepo, payRepo) = BuildFixture(agreedPrice: 100_000m);
        var dates = new[] { new DateOnly(2027, 1, 15), new DateOnly(2027, 2, 15), new DateOnly(2027, 3, 15) };
        var created = await service.CreateAgreementAsync(1, "Owner", "OWNER",
            ValidCreateCommand(dates, initialAmount: 55_000m, method: "CASH"), CancellationToken.None);
        var agId = created.Data!.Agreement.AgreementId;

        // Final due after Option A 3% discount on 110,000 = 3,300 -> 55,000 - 3,300 = 51,700
        var overpay = await service.RecordPaymentAsync(2, "Assistant",
            new RecordInstallmentPaymentCommand(agId, 55_000m, "CASH", null, true, "k-over", null, null, null),
            CancellationToken.None);
        Assert.Equal("OVERPAYMENT_NOT_ALLOWED", overpay.ErrorCode);

        // WhatsApp failure must NOT reverse payment
        payRepo.FailWhatsApp = true;
        var settled = await service.RecordPaymentAsync(2, "Assistant",
            new RecordInstallmentPaymentCommand(agId, 51_700m, "CARD", "TERM-1", true, "k-final", null, null, null),
            CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.None, settled.Error);
        Assert.NotNull(settled.Data);
        Assert.Equal("FAILED", settled.Data!.Receipt.WhatsappStatus);
        Assert.Equal(1, instRepo.PaymentCalls);
    }

    [Fact]
    public void PreviewAllocation_CustomerPaysMore_SpillsExcessForwardPreservingDueDates()
    {
        var schedule = new[]
        {
            new InstallmentScheduleItemDto(1, 1, new DateOnly(2027, 1, 10), 75_000m, 0m, 0m, 75_000m, "PENDING", null, null),
            new InstallmentScheduleItemDto(2, 2, new DateOnly(2027, 2, 10), 75_000m, 0m, 0m, 75_000m, "PENDING", null, null),
            new InstallmentScheduleItemDto(3, 3, new DateOnly(2027, 3, 10), 75_000m, 0m, 0m, 75_000m, "PENDING", null, null)
        };

        var preview = InstallmentPlanCalculator.PreviewPaymentAllocation(
            amountPaid: 85_000m,
            remainingBalance: 225_000m,
            collectionOption: "EARLY_COLLECTION",
            completionDiscountAmount: 0m,
            completionDiscountAlreadyApplied: false,
            schedule: schedule,
            today: new DateOnly(2027, 1, 10));

        Assert.Equal(140_000m, preview.NewRemainingBalance);
        Assert.False(preview.WillCompleteAgreement);
        Assert.Equal(2, preview.Allocations.Count);
        Assert.Equal(75_000m, preview.Allocations[0].AppliedAmount);
        Assert.Equal("PAID", preview.Allocations[0].ResultingStatus);
        Assert.Equal(10_000m, preview.Allocations[1].AppliedAmount);
        Assert.Equal(65_000m, preview.Allocations[1].RemainingAfter);
        Assert.Equal("PARTIALLY_PAID", preview.Allocations[1].ResultingStatus);
    }

    [Fact]
    public void PreviewAllocation_CustomerPaysLessOnOverdue_PreservesOverduePartialStatus()
    {
        var schedule = new[]
        {
            new InstallmentScheduleItemDto(1, 1, new DateOnly(2026, 12, 1), 75_000m, 0m, 0m, 75_000m, "PENDING", null, null),
            new InstallmentScheduleItemDto(2, 2, new DateOnly(2027, 1, 1), 75_000m, 0m, 0m, 75_000m, "PENDING", null, null)
        };

        var preview = InstallmentPlanCalculator.PreviewPaymentAllocation(
            amountPaid: 60_000m,
            remainingBalance: 150_000m,
            collectionOption: "EARLY_COLLECTION",
            completionDiscountAmount: 0m,
            completionDiscountAlreadyApplied: false,
            schedule: schedule,
            today: new DateOnly(2026, 12, 29));

        Assert.Equal(90_000m, preview.NewRemainingBalance);
        Assert.Single(preview.Allocations);
        Assert.Equal(60_000m, preview.Allocations[0].AppliedAmount);
        Assert.Equal(15_000m, preview.Allocations[0].RemainingAfter);
        Assert.Equal("OVERDUE_PARTIAL", preview.Allocations[0].ResultingStatus);
    }

    [Fact]
    public async Task CancelAgreement_OwnerOnly_RequiresReason_AndPreservesRecord()
    {
        var (service, _, _, _) = BuildFixture(agreedPrice: 100_000m);
        var dates = new[] { new DateOnly(2027, 1, 15), new DateOnly(2027, 2, 15), new DateOnly(2027, 3, 15) };
        var created = await service.CreateAgreementAsync(1, "Owner", "OWNER",
            ValidCreateCommand(dates, initialAmount: 55_000m, method: "CASH"), CancellationToken.None);
        var agId = created.Data!.Agreement.AgreementId;

        // Assistant cannot cancel an installment agreement
        var assistantDenied = await service.CancelAgreementAsync(agId, 2, "Assistant", "SALES_ASSISTANT",
            new CancelInstallmentAgreementCommand("Customer requested cancellation"), CancellationToken.None);
        Assert.Equal("OWNER_ONLY", assistantDenied.ErrorCode);

        var missingReason = await service.CancelAgreementAsync(agId, 1, "Owner", "OWNER",
            new CancelInstallmentAgreementCommand("   "), CancellationToken.None);
        Assert.Equal("CANCELLATION_REASON_REQUIRED", missingReason.ErrorCode);

        var ok = await service.CancelAgreementAsync(agId, 1, "Owner", "OWNER",
            new CancelInstallmentAgreementCommand("Customer requested cancellation"), CancellationToken.None);
        Assert.Equal(CustomOrderPaymentError.None, ok.Error);
        Assert.Equal("CANCELLED", ok.Data!.AgreementStatus);
        Assert.True(ok.Data.RequiresRefundReview);
    }

    private static CreateCustomOrderInstallmentCommand ValidCreateCommand(
        DateOnly[] dates,
        decimal initialAmount,
        string method,
        string? proofKey = "proof.png") =>
        new(
            QuotationId: 10,
            IsTrustedCustomer: true,
            GuarantorName: "Nimal Perera",
            GuarantorPhone: "0771234567",
            GuarantorNic: "901234567V",
            GuarantorAddress: "12 Temple Rd, Kottawa",
            GuaranteeNotes: "Family guarantor",
            GuaranteeFileName: null,
            GuaranteeContentType: null,
            GuaranteeStorageKey: null,
            CollectionOption: "KEEP_IN_SHOP",
            InstallmentCount: 3,
            ChargeType: "PERCENT",
            ChargeValue: 10m,
            CompletionDiscountPercent: 3m,
            DueDates: dates,
            InitialPaymentAmount: initialAmount,
            PaymentMethod: method,
            ReferenceNumber: "REF-1",
            PaymentReceivedConfirmed: true,
            IdempotencyKey: "idem-1",
            ProofFileName: proofKey is null ? null : "receipt.png",
            ProofContentType: proofKey is null ? null : "image/png",
            ProofStorageKey: proofKey);

    private static (CustomOrderInstallmentService Service, FakeQuotationRepo Quotes, FakeInstallmentRepo InstRepo, FakePaymentRepo PayRepo)
        BuildFixture(decimal agreedPrice)
    {
        var quotes = new FakeQuotationRepo(agreedPrice);
        var instRepo = new FakeInstallmentRepo();
        var payRepo = new FakePaymentRepo();
        return (new CustomOrderInstallmentService(quotes, instRepo, payRepo), quotes, instRepo, payRepo);
    }

    private sealed class FakeQuotationRepo(decimal agreedPrice) : IQuotationRepository
    {
        public string Status { get; set; } = "PRICE_AGREED";
        public Task<CustomQuotationRecord?> GetByIdAsync(int quotationId, CancellationToken ct) =>
            Task.FromResult<CustomQuotationRecord?>(new CustomQuotationRecord(
                quotationId, "QT-20261229-0010", 5, "Kamal", "0771112222", "0771112222", "Kottawa",
                null, null, null, "Almari", "Wardrobe", "Teak", "Desc", 1, null, null, null, null, null,
                50000m, 5000m, 15000m, 0m, 20m, 0m, 0m, 70000m, 84000m, 0m, 0m, agreedPrice, agreedPrice,
                Status, 1, "Owner", 1, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

        public Task<IReadOnlyList<CustomQuotationRecord>> ListAsync(string? status, string? search, CancellationToken ct) => throw new NotImplementedException();
        public Task<QuotationSummaryCountsDto> GetSummaryCountsAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<QuotationWriteResult<CustomQuotationRecord>> CreateAsync(int actorId, CustomQuotationWriteModel model, CancellationToken ct) => throw new NotImplementedException();
        public Task<QuotationWriteResult<CustomQuotationRecord>> UpdateAsync(int actorId, int quotationId, CustomQuotationWriteModel model, CancellationToken ct) => throw new NotImplementedException();
        public Task<QuotationWriteResult<bool>> DeleteDraftAsync(int actorId, int quotationId, CancellationToken ct) => throw new NotImplementedException();
        public Task<QuotationWriteResult<CustomQuotationRecord>> UpdateSketchAsync(int actorId, int quotationId, string fileName, string contentType, string storageKey, CancellationToken ct) => throw new NotImplementedException();
        public Task<QuotationDiscountSettings> GetDiscountSettingsAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<QuotationDiscountSettings> UpdateDiscountSettingsAsync(int actorId, decimal defaultProfitPercent, decimal defaultDiscountPercent, decimal assistantMaxDeltaPercent, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<QuotationCustomerRecord>> SearchCustomersAsync(string? search, CancellationToken ct) => throw new NotImplementedException();
        public Task<QuotationWriteResult<QuotationCustomerRecord>> CreateCustomerAsync(string fullName, string phoneNumber, string? whatsappNumber, string? deliveryAddress, CancellationToken ct) => throw new NotImplementedException();
    }

    private sealed class FakeInstallmentRepo : IInstallmentRepository
    {
        public int CreateCalls { get; private set; }
        public int PaymentCalls { get; private set; }
        private InstallmentAgreementDetailsDto? _stored;

        public Task<InstallmentPolicyDto> GetPolicyAsync(CancellationToken ct) =>
            Task.FromResult(new InstallmentPolicyDto("PERCENT", 5m, 3m, 50m, DateTimeOffset.UtcNow));

        public Task<InstallmentPolicyDto> UpdatePolicyAsync(int actorId, UpdateInstallmentPolicyCommand command, CancellationToken ct) =>
            Task.FromResult(new InstallmentPolicyDto(command.DefaultChargeType, command.DefaultChargeValue, command.DefaultCompletionDiscountPercent, command.MinInitialPaymentPercent, DateTimeOffset.UtcNow));

        public Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> CreateCustomOrderAgreementAsync(
            int actorId, string actorName, CreateCustomOrderInstallmentCommand command, CancellationToken ct)
        {
            CreateCalls++;
            var breakdown = InstallmentPlanCalculator.Calculate(
                100_000m, command.ChargeType, command.ChargeValue, 50m,
                command.InitialPaymentAmount, command.InstallmentCount,
                command.CollectionOption, command.CompletionDiscountPercent ?? 3m);

            var receipt = new CustomOrderPaymentReceiptDto(
                101, "RCP-20261229-0101", 50, "ORD-20261229-0050", command.QuotationId, "QT-20261229-0010",
                "Kamal", "0771112222", "0771112222", breakdown.FinalInstallmentTotal, command.InitialPaymentAmount,
                breakdown.RemainingAfterInitial, command.PaymentMethod, "ADVANCE_DEPOSIT", "SUCCEEDED", "CONFIRMED",
                command.ReferenceNumber, DateTimeOffset.UtcNow, actorId, actorName, false, null, null,
                77, "JOB-2612-0050", "DESIGN_APPROVAL", "READY", null, null, false, "INSTALLMENTS");

            var (nextDisc, finalDue) = InstallmentPlanCalculator.CalculateFinalSettlement(
                breakdown.RemainingAfterInitial, command.CollectionOption, breakdown.EligibleCompletionDiscountAmount, false);

            _stored = new InstallmentAgreementDetailsDto(
                1, "INST-20261229-0001", "CUSTOM_ORDER", 50, "ORD-20261229-0050", command.QuotationId, "QT-20261229-0010",
                5, "Kamal", "0771112222", "0771112222", true,
                command.GuarantorName, command.GuarantorPhone, command.GuarantorNic, command.GuarantorAddress,
                command.GuaranteeNotes, false, null, null, actorId, actorName, DateTimeOffset.UtcNow,
                command.CollectionOption, command.InstallmentCount, command.CollectionOption == "EARLY_COLLECTION",
                100_000m, command.ChargeType, command.ChargeValue, breakdown.AdditionalChargeAmount,
                breakdown.FinalInstallmentTotal, breakdown.MinInitialPaymentAmount, command.InitialPaymentAmount,
                breakdown.CompletionDiscountPercent, breakdown.EligibleCompletionDiscountAmount, false,
                nextDisc, finalDue, "ACTIVE", command.InitialPaymentAmount, breakdown.RemainingAfterInitial,
                "CONFIRMED", "PARTIALLY_PAID", 77, "JOB-2612-0050", "DESIGN_APPROVAL", DateTimeOffset.UtcNow,
                Array.Empty<InstallmentScheduleItemDto>(), new[] { receipt });

            return Task.FromResult(new CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>(
                new InstallmentPaymentConfirmationDto(receipt, _stored, 0m, false)));
        }

        public Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> RecordInstallmentPaymentAsync(
            int actorId, string actorName, RecordInstallmentPaymentCommand command, CancellationToken ct)
        {
            PaymentCalls++;
            var ag = _stored!;
            var (disc, finalDue) = InstallmentPlanCalculator.CalculateFinalSettlement(
                ag.RemainingBalance, ag.CollectionOption, ag.CompletionDiscountAmount, ag.CompletionDiscountApplied);
            var isFinal = command.AmountPaid == finalDue;
            var appliedDisc = isFinal ? disc : 0m;
            var newRem = isFinal ? 0m : ag.RemainingBalance - command.AmountPaid;
            var receipt = new CustomOrderPaymentReceiptDto(
                102, "RCP-20261229-0102", ag.OrderId, ag.OrderNumber, ag.QuotationId, ag.QuotationNumber,
                ag.CustomerName, ag.CustomerPhone, ag.CustomerWhatsapp, ag.FinalInstallmentTotal, command.AmountPaid,
                newRem, command.PaymentMethod, isFinal ? "FINAL_SETTLEMENT" : "INSTALLMENT", "SUCCEEDED", "CONFIRMED",
                command.ReferenceNumber, DateTimeOffset.UtcNow, actorId, actorName, false, null, null,
                ag.LinkedJobId, ag.LinkedJobTicketNo, ag.LinkedJobStage, "READY", null, null, false);

            _stored = ag with
            {
                RemainingBalance = newRem,
                TotalPaid = ag.TotalPaid + command.AmountPaid,
                AgreementStatus = isFinal ? "COMPLETED" : "ACTIVE",
                DeliveryEligible = isFinal || ag.DeliveryEligible,
                CompletionDiscountApplied = isFinal && appliedDisc > 0,
                Payments = ag.Payments.Concat(new[] { receipt }).ToArray()
            };

            return Task.FromResult(new CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>(
                new InstallmentPaymentConfirmationDto(receipt, _stored, appliedDisc, false)));
        }

        public Task<InstallmentAgreementDetailsDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct) => Task.FromResult(_stored);
        public Task<InstallmentAgreementDetailsDto?> GetByAgreementIdAsync(int agreementId, CancellationToken ct) => Task.FromResult(_stored);
        public Task<GuaranteeDocumentRecord?> GetGuaranteeDocumentAsync(int agreementId, CancellationToken ct) => Task.FromResult<GuaranteeDocumentRecord?>(null);
        public Task<UniversalInstallmentWorkspaceDto> GetUniversalWorkspaceAsync(bool includeCustom, bool includeRetail, string? sourceType, string? status, int? planCount, string? search, CancellationToken ct) =>
            Task.FromResult(new UniversalInstallmentWorkspaceDto(new UniversalInstallmentSummaryDto(0, 0, 0m, 0, 0m, 0, 0m, 0, 0), Array.Empty<UniversalInstallmentCardDto>()));
        public Task<CustomOrderPaymentResult<InstallmentAgreementDetailsDto>> EditAgreementAsync(int agreementId, int actorId, bool isOwner, EditInstallmentAgreementCommand command, CancellationToken ct) =>
            Task.FromResult(new CustomOrderPaymentResult<InstallmentAgreementDetailsDto>(_stored!));
        public Task<CustomOrderPaymentResult<InstallmentAgreementDetailsDto>> CancelAgreementAsync(int agreementId, int actorId, string actorName, string cancellationReason, CancellationToken ct)
        {
            _stored = _stored! with { AgreementStatus = "CANCELLED", CancellationReason = cancellationReason, CancelledByName = actorName, RequiresRefundReview = _stored.TotalPaid > 0m };
            return Task.FromResult(new CustomOrderPaymentResult<InstallmentAgreementDetailsDto>(_stored));
        }
        public Task<CustomOrderPaymentResult<InstallmentAgreementDetailsDto>> ConfirmDeliveryAsync(int agreementId, int actorId, CancellationToken ct) =>
            Task.FromResult(new CustomOrderPaymentResult<InstallmentAgreementDetailsDto>(_stored! with { DeliveryConfirmed = true }));
        public Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> RegisterRetailAgreementAsync(int actorId, string actorName, RegisterRetailInstallmentCommand command, CancellationToken ct) =>
            throw new NotImplementedException();
    }

    private sealed class FakePaymentRepo : ICustomOrderPaymentRepository
    {
        public bool FailWhatsApp { get; set; }
        public Task<CustomOrderPaymentResult<CustomOrderPaymentReceiptDto>> ConfirmFullPaymentAsync(int actorId, string actorName, RecordFullPaymentCommand command, CancellationToken ct) => throw new NotImplementedException();
        public Task<CustomOrderPaymentReceiptDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct) => throw new NotImplementedException();
        public Task<CustomOrderPaymentReceiptDto?> GetByDepositIdAsync(int depositId, CancellationToken ct) => throw new NotImplementedException();
        public Task<ProofFileRecord?> GetProofMetadataAsync(int depositId, CancellationToken ct) => throw new NotImplementedException();
        public Task UpdateWhatsAppBridgeAsync(int depositId, string status, string? shareUrl, CancellationToken ct)
        {
            if (FailWhatsApp) throw new InvalidOperationException("WhatsApp bridge unavailable");
            return Task.CompletedTask;
        }
    }
}
