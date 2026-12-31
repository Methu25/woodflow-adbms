using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Application.Services;

public sealed class CustomOrderInstallmentService(
    IQuotationRepository quotationRepository,
    IInstallmentRepository installmentRepository,
    ICustomOrderPaymentRepository paymentRepository)
{
    public Task<InstallmentPolicyDto> GetPolicyAsync(CancellationToken ct) =>
        installmentRepository.GetPolicyAsync(ct);

    public async Task<CustomOrderPaymentResult<InstallmentPolicyDto>> UpdatePolicyAsync(
        int actorId,
        string actorRole,
        UpdateInstallmentPolicyCommand command,
        CancellationToken ct)
    {
        if (!string.Equals(actorRole, "OWNER", StringComparison.OrdinalIgnoreCase))
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "OWNER_ONLY", Message: "Only the Owner can update the installment policy.");

        var chargeType = (command.DefaultChargeType ?? string.Empty).Trim().ToUpperInvariant();
        if (chargeType is not (InstallmentPlanCalculator.ChargeTypePercent or InstallmentPlanCalculator.ChargeTypeFixed))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_CHARGE_TYPE", Message: "Default charge type must be PERCENT or FIXED.");

        if (command.DefaultChargeValue < 0m)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_CHARGE_VALUE", Message: "Default additional charge cannot be negative.");

        if (chargeType == InstallmentPlanCalculator.ChargeTypePercent && command.DefaultChargeValue > 100m)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_CHARGE_VALUE", Message: "Default percentage charge must be between 0% and 100%.");

        if (command.DefaultCompletionDiscountPercent < 0m || command.DefaultCompletionDiscountPercent > 50m)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_DISCOUNT_PERCENT", Message: "Completion discount percentage must be between 0% and 50%.");

        if (command.MinInitialPaymentPercent < 50m || command.MinInitialPaymentPercent > 100m)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_MIN_INITIAL", Message: "Minimum initial payment percentage must be between 50% and 100%.");

        var updated = await installmentRepository.UpdatePolicyAsync(
            actorId,
            new UpdateInstallmentPolicyCommand(
                chargeType,
                Math.Round(command.DefaultChargeValue, 2, MidpointRounding.AwayFromZero),
                Math.Round(command.DefaultCompletionDiscountPercent, 2, MidpointRounding.AwayFromZero),
                Math.Round(command.MinInitialPaymentPercent, 2, MidpointRounding.AwayFromZero)),
            ct);

        return new(updated);
    }

    public async Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> CreateAgreementAsync(
        int actorId,
        string actorName,
        string actorRole,
        CreateCustomOrderInstallmentCommand command,
        CancellationToken ct)
    {
        if (actorId <= 0 || string.IsNullOrWhiteSpace(actorName))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "ACTOR_REQUIRED", Message: "Authenticated user session is required.");

        if (!string.Equals(actorRole, "OWNER", StringComparison.OrdinalIgnoreCase))
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "OWNER_APPROVAL_REQUIRED", Message: "Only the Owner can approve a trusted customer installment agreement.");

        if (!command.IsTrustedCustomer)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "TRUSTED_CUSTOMER_REQUIRED", Message: "Installment plans are available only to Owner-approved trusted customers.");

        if (string.IsNullOrWhiteSpace(command.GuarantorName)
            || string.IsNullOrWhiteSpace(command.GuarantorPhone)
            || string.IsNullOrWhiteSpace(command.GuarantorNic)
            || string.IsNullOrWhiteSpace(command.GuarantorAddress))
        {
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "GUARANTOR_REQUIRED", Message: "Guarantor name, phone number, NIC/ID, and address are required.");
        }

        if (!command.PaymentReceivedConfirmed)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "PAYMENT_CONFIRMATION_REQUIRED", Message: "Please confirm that the initial installment payment has been received.");

        var method = (command.PaymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        if (!CustomOrderPaymentService.AllowedMethods.Contains(method))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_PAYMENT_METHOD", Message: "Payment method must be CASH, CARD, or BANK_TRANSFER.");

        if (method == "BANK_TRANSFER" && string.IsNullOrWhiteSpace(command.ProofStorageKey))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "BANK_RECEIPT_REQUIRED", Message: "Bank transfer requires an uploaded bank payment receipt image (PNG, JPG, or WEBP).");

        var collection = (command.CollectionOption ?? string.Empty).Trim().ToUpperInvariant();
        if (collection is not (InstallmentPlanCalculator.CollectionKeepInShop or InstallmentPlanCalculator.CollectionEarly))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_COLLECTION_OPTION", Message: "Collection option must be KEEP_IN_SHOP or EARLY_COLLECTION.");

        if (!InstallmentPlanCalculator.AllowedInstallmentCounts.Contains(command.InstallmentCount))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_INSTALLMENT_COUNT", Message: "Installment plan must be 3 or 6 installments.");

        var chargeType = (command.ChargeType ?? string.Empty).Trim().ToUpperInvariant();
        if (chargeType is not (InstallmentPlanCalculator.ChargeTypePercent or InstallmentPlanCalculator.ChargeTypeFixed))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_CHARGE_TYPE", Message: "Additional charge type must be PERCENT or FIXED.");

        if (command.ChargeValue < 0m)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_CHARGE_VALUE", Message: "Additional installment charge cannot be negative.");

        var dueDatesError = InstallmentPlanCalculator.ValidateCustomDueDates(command.DueDates, command.InstallmentCount);
        if (dueDatesError is not null)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_DUE_DATES", Message: dueDatesError);

        var quotation = await quotationRepository.GetByIdAsync(command.QuotationId, ct);
        if (quotation is null)
            return new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Custom order quotation not found.");

        if (quotation.QuotationStatus == "CONVERTED")
        {
            var existing = await installmentRepository.GetByQuotationIdAsync(command.QuotationId, ct);
            if (existing is not null && existing.Payments.Count > 0)
            {
                return new(new InstallmentPaymentConfirmationDto(
                    existing.Payments[0] with { WasDuplicate = true },
                    existing,
                    0m,
                    WasDuplicate: true));
            }

            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "QUOTATION_ALREADY_CONVERTED", Message: "This custom order has already been confirmed.");
        }

        if (quotation.QuotationStatus != "PRICE_AGREED")
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "QUOTATION_NOT_AGREED", Message: "Only Price Agreed custom orders can create an installment agreement.");

        if (!quotation.AgreedPrice.HasValue || quotation.AgreedPrice.Value <= 0m)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "AGREED_PRICE_MISSING", Message: "Final agreed price must be set before creating an installment agreement.");

        var policy = await installmentRepository.GetPolicyAsync(ct);
        var discountPct = collection == InstallmentPlanCalculator.CollectionKeepInShop
            ? Math.Clamp(command.CompletionDiscountPercent ?? policy.DefaultCompletionDiscountPercent, 0m, 50m)
            : 0m;

        var breakdown = InstallmentPlanCalculator.Calculate(
            quotation.AgreedPrice.Value,
            chargeType,
            command.ChargeValue,
            policy.MinInitialPaymentPercent,
            command.InitialPaymentAmount,
            command.InstallmentCount,
            collection,
            discountPct);

        if (breakdown.InitialPaymentAmount < breakdown.MinInitialPaymentAmount)
        {
            return new(
                Error: CustomOrderPaymentError.Validation,
                ErrorCode: "INITIAL_PAYMENT_BELOW_50_PERCENT",
                Message: $"Initial payment Rs. {breakdown.InitialPaymentAmount:N2} is below the mandatory {breakdown.MinInitialPaymentPercent:0.##}% minimum of Rs. {breakdown.MinInitialPaymentAmount:N2}.");
        }

        if (breakdown.InitialPaymentAmount >= breakdown.FinalInstallmentTotal)
        {
            return new(
                Error: CustomOrderPaymentError.Validation,
                ErrorCode: "USE_FULL_PAYMENT",
                Message: "Initial payment covers 100% of the total. Please use Pay in Full instead.");
        }

        var normalized = command with
        {
            GuarantorName = command.GuarantorName.Trim(),
            GuarantorPhone = command.GuarantorPhone.Trim(),
            GuarantorNic = command.GuarantorNic.Trim(),
            GuarantorAddress = command.GuarantorAddress.Trim(),
            GuaranteeNotes = string.IsNullOrWhiteSpace(command.GuaranteeNotes) ? null : command.GuaranteeNotes.Trim(),
            CollectionOption = collection,
            ChargeType = chargeType,
            ChargeValue = Math.Round(command.ChargeValue, 2, MidpointRounding.AwayFromZero),
            CompletionDiscountPercent = Math.Round(discountPct, 2, MidpointRounding.AwayFromZero),
            InitialPaymentAmount = breakdown.InitialPaymentAmount,
            PaymentMethod = method,
            ReferenceNumber = string.IsNullOrWhiteSpace(command.ReferenceNumber) ? null : command.ReferenceNumber.Trim(),
            IdempotencyKey = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim()
        };

        var created = await installmentRepository.CreateCustomOrderAgreementAsync(actorId, actorName.Trim(), normalized, ct);
        if (created.Error != CustomOrderPaymentError.None || created.Data is null)
            return created;

        var receiptWithWhatsApp = await AttachWhatsAppSafeAsync(created.Data.Receipt, ct);
        var refreshedAgreement = await installmentRepository.GetByAgreementIdAsync(created.Data.Agreement.AgreementId, ct)
                                 ?? created.Data.Agreement;

        return new(created.Data with
        {
            Receipt = receiptWithWhatsApp,
            Agreement = refreshedAgreement
        });
    }

    public async Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> RecordPaymentAsync(
        int actorId,
        string actorName,
        RecordInstallmentPaymentCommand command,
        CancellationToken ct)
    {
        if (actorId <= 0 || string.IsNullOrWhiteSpace(actorName))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "ACTOR_REQUIRED", Message: "Authenticated user session is required.");

        if (!command.PaymentReceivedConfirmed)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "PAYMENT_CONFIRMATION_REQUIRED", Message: "Please confirm that the installment payment has been received.");

        var method = (command.PaymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        if (!CustomOrderPaymentService.AllowedMethods.Contains(method))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_PAYMENT_METHOD", Message: "Payment method must be CASH, CARD, or BANK_TRANSFER.");

        if (method == "BANK_TRANSFER" && string.IsNullOrWhiteSpace(command.ProofStorageKey))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "BANK_RECEIPT_REQUIRED", Message: "Bank transfer requires an uploaded bank payment receipt image (PNG, JPG, or WEBP).");

        var amount = Math.Round(command.AmountPaid, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0m)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_PAYMENT_AMOUNT", Message: "Installment payment amount must be greater than zero.");

        var agreement = await installmentRepository.GetByAgreementIdAsync(command.AgreementId, ct);
        if (agreement is null)
            return new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "AGREEMENT_NOT_FOUND", Message: "Installment agreement not found.");

        if (agreement.AgreementStatus != "ACTIVE" || agreement.RemainingBalance <= 0m)
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "AGREEMENT_ALREADY_COMPLETED", Message: "This installment agreement is already fully settled.");

        var (_, finalDue) = InstallmentPlanCalculator.CalculateFinalSettlement(
            agreement.RemainingBalance,
            agreement.CollectionOption,
            agreement.CompletionDiscountAmount,
            agreement.CompletionDiscountApplied);

        if (amount > finalDue)
        {
            return new(
                Error: CustomOrderPaymentError.Validation,
                ErrorCode: "OVERPAYMENT_NOT_ALLOWED",
                Message: $"Payment Rs. {amount:N2} exceeds the remaining amount due of Rs. {finalDue:N2}.");
        }

        var normalized = command with
        {
            AmountPaid = amount,
            PaymentMethod = method,
            ReferenceNumber = string.IsNullOrWhiteSpace(command.ReferenceNumber) ? null : command.ReferenceNumber.Trim(),
            IdempotencyKey = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim()
        };

        var recorded = await installmentRepository.RecordInstallmentPaymentAsync(actorId, actorName.Trim(), normalized, ct);
        if (recorded.Error != CustomOrderPaymentError.None || recorded.Data is null)
            return recorded;

        var receiptWithWhatsApp = await AttachWhatsAppSafeAsync(recorded.Data.Receipt, ct);
        var refreshedAgreement = await installmentRepository.GetByAgreementIdAsync(command.AgreementId, ct)
                                 ?? recorded.Data.Agreement;

        return new(recorded.Data with
        {
            Receipt = receiptWithWhatsApp,
            Agreement = refreshedAgreement
        });
    }

    public Task<InstallmentAgreementDetailsDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct) =>
        installmentRepository.GetByQuotationIdAsync(quotationId, ct);

    public Task<GuaranteeDocumentRecord?> GetGuaranteeDocumentAsync(int agreementId, CancellationToken ct) =>
        installmentRepository.GetGuaranteeDocumentAsync(agreementId, ct);

    private async Task<CustomOrderPaymentReceiptDto> AttachWhatsAppSafeAsync(
        CustomOrderPaymentReceiptDto receipt,
        CancellationToken ct)
    {
        try
        {
            var (status, shareUrl, notice) = CustomOrderPaymentService.BuildWhatsAppPayload(receipt);
            await paymentRepository.UpdateWhatsAppBridgeAsync(receipt.DepositId, status, shareUrl, ct);
            return receipt with
            {
                WhatsappStatus = status,
                WhatsappShareUrl = shareUrl,
                WhatsappNotice = notice
            };
        }
        catch
        {
            return receipt with
            {
                WhatsappStatus = "FAILED",
                WhatsappShareUrl = null,
                WhatsappNotice = "Payment succeeded, but WhatsApp receipt preparation failed. Use Retry WhatsApp without re-recording payment."
            };
        }
    }
}
