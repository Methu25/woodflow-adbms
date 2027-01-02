using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Application.Services;

public sealed class FullPaymentsService(
    IFullPaymentsRepository repository,
    ICustomOrderPaymentRepository paymentRepository,
    CustomOrderPaymentService customOrderPaymentService)
{
    public Task<UniversalFullPaymentsWorkspaceDto> GetWorkspaceAsync(FullPaymentFilterQuery query, CancellationToken ct) =>
        repository.GetWorkspaceAsync(query, ct);

    public Task<UniversalFullPaymentOrderDetailDto?> GetOrderDetailAsync(string sourceType, int sourceId, CancellationToken ct) =>
        repository.GetOrderDetailAsync(sourceType, sourceId, ct);

    public async Task<(byte[] PdfBytes, string FileName)?> GenerateOrderReceiptPdfAsync(
        string sourceType,
        int sourceId,
        int? depositId,
        CancellationToken ct)
    {
        var detail = await repository.GetOrderDetailAsync(sourceType, sourceId, ct);
        if (detail is null) return null;

        var specific = depositId.HasValue
            ? detail.Payments.FirstOrDefault(p => p.DepositId == depositId.Value)
            : null;
        var filePrefix = specific?.ReceiptNumber ?? detail.OrderNumber;
        return (PosPdfDocumentGenerator.BuildFullPaymentReceiptPdf(detail, specific), $"{filePrefix}-receipt.pdf");
    }

    public async Task<CustomOrderPaymentResult<FullPaymentConfirmationDto>> RecordCustomOrderRemainingPaymentAsync(
        int actorId,
        string actorName,
        RecordCustomOrderRemainingPaymentCommand command,
        CancellationToken ct)
    {
        var validation = ValidateRemainingPayment(actorId, actorName, command.AmountPaid, command.PaymentMethod,
            command.ReferenceNumber, command.CashReceived, command.PaymentReceivedConfirmed, command.ProofStorageKey);
        if (validation.Error is not null)
            return new(Error: validation.Error.Value, ErrorCode: validation.ErrorCode, Message: validation.Message);

        var normalized = command with
        {
            AmountPaid = validation.Amount,
            PaymentMethod = validation.Method,
            ReferenceNumber = validation.Reference,
            CashReceived = validation.CashReceived,
            IdempotencyKey = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim()
        };

        var result = await repository.RecordCustomOrderRemainingPaymentAsync(actorId, actorName.Trim(), normalized, ct);
        if (result.Error != CustomOrderPaymentError.None || result.Data is null)
            return result;

        var receiptWithWa = await AttachWhatsAppSafeAsync(result.Data.Receipt, ct);
        var refreshedDetail = await repository.GetOrderDetailAsync("CUSTOM_ORDER", command.OrderId, ct)
                              ?? result.Data.OrderDetail;

        return new(result.Data with
        {
            Receipt = receiptWithWa,
            OrderDetail = refreshedDetail
        });
    }

    public async Task<CustomOrderPaymentResult<FullPaymentConfirmationDto>> RecordRetailOrderRemainingPaymentAsync(
        int actorId,
        string actorName,
        RecordRetailOrderRemainingPaymentCommand command,
        CancellationToken ct)
    {
        var validation = ValidateRemainingPayment(actorId, actorName, command.AmountPaid, command.PaymentMethod,
            command.ReferenceNumber, command.CashReceived, command.PaymentReceivedConfirmed, command.ProofStorageKey);
        if (validation.Error is not null)
            return new(Error: validation.Error.Value, ErrorCode: validation.ErrorCode, Message: validation.Message);

        var normalized = command with
        {
            AmountPaid = validation.Amount,
            PaymentMethod = validation.Method,
            ReferenceNumber = validation.Reference,
            CashReceived = validation.CashReceived,
            IdempotencyKey = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim()
        };

        var result = await repository.RecordRetailOrderRemainingPaymentAsync(actorId, actorName.Trim(), normalized, ct);
        if (result.Error != CustomOrderPaymentError.None || result.Data is null)
            return result;

        var receiptWithWa = await AttachWhatsAppSafeAsync(result.Data.Receipt, ct);
        var refreshedDetail = await repository.GetOrderDetailAsync("RETAIL_ORDER", command.InvoiceId, ct)
                              ?? result.Data.OrderDetail;

        return new(result.Data with
        {
            Receipt = receiptWithWa,
            OrderDetail = refreshedDetail
        });
    }

    public Task<CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>> ConfirmDeliveryAsync(
        string sourceType,
        int sourceId,
        int actorId,
        string actorName,
        CancellationToken ct) =>
        repository.ConfirmDeliveryAsync(sourceType, sourceId, actorId, actorName.Trim(), ct);

    public Task<ProofFileRecord?> GetProofMetadataAsync(int depositId, CancellationToken ct) =>
        customOrderPaymentService.GetProofMetadataAsync(depositId, ct);

    public async Task<CustomOrderPaymentResult<CustomOrderPaymentReceiptDto>> RetryWhatsAppAsync(int depositId, bool markSent, CancellationToken ct)
    {
        var receipt = await repository.GetReceiptByDepositIdAsync(depositId, ct);
        if (receipt is not null)
        {
            var (status, shareUrl, notice) = CustomOrderPaymentService.BuildWhatsAppPayload(receipt);
            var finalStatus = markSent && status == "READY" ? "SENT" : status;
            await paymentRepository.UpdateWhatsAppBridgeAsync(depositId, finalStatus, shareUrl, ct);
            return new(receipt with
            {
                WhatsappStatus = finalStatus,
                WhatsappShareUrl = shareUrl,
                WhatsappNotice = notice
            });
        }
        return await customOrderPaymentService.RetryWhatsAppAsync(depositId, markSent, ct);
    }

    private static (CustomOrderPaymentError? Error, string? ErrorCode, string? Message, decimal Amount, string Method, string? Reference, decimal CashReceived)
        ValidateRemainingPayment(
            int actorId,
            string actorName,
            decimal rawAmount,
            string? rawMethod,
            string? rawReference,
            decimal rawCashReceived,
            bool confirmed,
            string? proofStorageKey)
    {
        if (actorId <= 0 || string.IsNullOrWhiteSpace(actorName))
            return (CustomOrderPaymentError.Validation, "ACTOR_REQUIRED", "Authenticated user session is required.", 0m, "", null, 0m);

        if (!confirmed)
            return (CustomOrderPaymentError.Validation, "PAYMENT_CONFIRMATION_REQUIRED", "Confirm that payment has been received before submitting.", 0m, "", null, 0m);

        var method = (rawMethod ?? string.Empty).Trim().ToUpperInvariant();
        if (!CustomOrderPaymentService.AllowedMethods.Contains(method))
            return (CustomOrderPaymentError.Validation, "INVALID_PAYMENT_METHOD", "Payment method must be CASH, CARD, or BANK_TRANSFER.", 0m, "", null, 0m);

        var amount = Math.Round(rawAmount, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0m)
            return (CustomOrderPaymentError.Validation, "INVALID_AMOUNT", "Payment amount must be greater than zero.", 0m, method, null, 0m);

        var reference = string.IsNullOrWhiteSpace(rawReference) ? null : rawReference.Trim();
        var cashReceived = amount;
        if (method == "CASH")
        {
            cashReceived = rawCashReceived > 0m
                ? Math.Round(rawCashReceived, 2, MidpointRounding.AwayFromZero)
                : amount;
            if (cashReceived < amount)
                return (CustomOrderPaymentError.Validation, "INSUFFICIENT_CASH", $"Cash received (Rs. {cashReceived:N2}) is below the payment amount (Rs. {amount:N2}).", amount, method, reference, cashReceived);
        }
        else if (method == "CARD")
        {
            if (string.IsNullOrWhiteSpace(reference) || reference.Length < 4)
                return (CustomOrderPaymentError.Validation, "CARD_REFERENCE_REQUIRED", "Card transaction reference (minimum 4 characters) is required.", amount, method, reference, cashReceived);
        }
        else if (method == "BANK_TRANSFER")
        {
            if (string.IsNullOrWhiteSpace(reference) || reference.Length < 4)
                return (CustomOrderPaymentError.Validation, "BANK_REFERENCE_REQUIRED", "Bank transfer reference number (minimum 4 characters) is required.", amount, method, reference, cashReceived);
            if (string.IsNullOrWhiteSpace(proofStorageKey))
                return (CustomOrderPaymentError.Validation, "BANK_RECEIPT_REQUIRED", "Bank transfer requires an uploaded payment proof image (PNG, JPG, or WEBP).", amount, method, reference, cashReceived);
        }

        return (null, null, null, amount, method, reference, cashReceived);
    }

    private async Task<CustomOrderPaymentReceiptDto> AttachWhatsAppSafeAsync(CustomOrderPaymentReceiptDto receipt, CancellationToken ct)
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
