using System.Text.RegularExpressions;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;

namespace WoodFlow.Application.Services;

public sealed class CustomOrderPaymentService(
    IQuotationRepository quotationRepository,
    ICustomOrderPaymentRepository paymentRepository)
{
    public static readonly IReadOnlySet<string> AllowedMethods = new HashSet<string>(
        new[] { "CASH", "CARD", "BANK_TRANSFER" },
        StringComparer.Ordinal);

    public async Task<CustomOrderPaymentResult<CustomOrderPaymentReceiptDto>> RecordFullPaymentAsync(
        int actorId,
        string actorName,
        RecordFullPaymentCommand command,
        CancellationToken ct)
    {
        if (actorId <= 0 || string.IsNullOrWhiteSpace(actorName))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "ACTOR_REQUIRED", Message: "Authenticated user session is required.");

        if (!command.PaymentReceivedConfirmed)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "PAYMENT_CONFIRMATION_REQUIRED", Message: "Please confirm that the payment has been received before submitting.");

        var method = (command.PaymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        if (!AllowedMethods.Contains(method))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "INVALID_PAYMENT_METHOD", Message: "Payment method must be CASH, CARD, or BANK_TRANSFER.");

        if (method == "BANK_TRANSFER" && string.IsNullOrWhiteSpace(command.ProofStorageKey))
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "BANK_RECEIPT_REQUIRED", Message: "Bank transfer requires an uploaded bank payment receipt image (PNG, JPG, or WEBP).");

        var quotation = await quotationRepository.GetByIdAsync(command.QuotationId, ct);
        if (quotation is null)
            return new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "QUOTATION_NOT_FOUND", Message: "Custom order quotation not found.");

        // If already converted, return existing persisted receipt idempotently (no duplicate payment or order)
        if (quotation.QuotationStatus == "CONVERTED")
        {
            var existing = await paymentRepository.GetByQuotationIdAsync(command.QuotationId, ct);
            if (existing is not null)
                return new(existing with { WasDuplicate = true });
        }

        if (quotation.QuotationStatus != "PRICE_AGREED")
            return new(Error: CustomOrderPaymentError.Conflict, ErrorCode: "QUOTATION_NOT_AGREED", Message: "Only Price Agreed custom orders can proceed to full payment.");

        if (!quotation.AgreedPrice.HasValue || quotation.AgreedPrice.Value <= 0m)
            return new(Error: CustomOrderPaymentError.Validation, ErrorCode: "AGREED_PRICE_MISSING", Message: "Final agreed price must be set before recording payment.");

        var agreed = Math.Round(quotation.AgreedPrice.Value, 2, MidpointRounding.AwayFromZero);
        var minAdvance = Math.Round(agreed / 3m, 2, MidpointRounding.AwayFromZero);
        var amount = Math.Round(command.AmountPaid, 2, MidpointRounding.AwayFromZero);

        if (amount < minAdvance)
        {
            return new(
                Error: CustomOrderPaymentError.Validation,
                ErrorCode: "DEPOSIT_BELOW_THRESHOLD",
                Message: $"Payment amount Rs. {amount:N2} is below the mandatory 1/3 advance of Rs. {minAdvance:N2}.");
        }

        if (amount > agreed)
        {
            return new(
                Error: CustomOrderPaymentError.Validation,
                ErrorCode: "OVERPAYMENT_NOT_ALLOWED",
                Message: $"Payment amount Rs. {amount:N2} cannot exceed the agreed order total of Rs. {agreed:N2}.");
        }

        var normalizedCommand = command with
        {
            AmountPaid = amount,
            PaymentMethod = method,
            ReferenceNumber = string.IsNullOrWhiteSpace(command.ReferenceNumber) ? null : command.ReferenceNumber.Trim(),
            IdempotencyKey = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim()
        };

        var confirmed = await paymentRepository.ConfirmFullPaymentAsync(actorId, actorName.Trim(), normalizedCommand, ct);
        if (confirmed.Error != CustomOrderPaymentError.None || confirmed.Data is null)
            return confirmed;

        // Non-blocking Member 10 WhatsApp bridge: failure NEVER reverses a successful payment
        var withWhatsApp = await AttachWhatsAppBridgeSafeAsync(confirmed.Data, ct);
        return new(withWhatsApp);
    }

    public async Task<CustomOrderPaymentReceiptDto?> GetPaymentByQuotationIdAsync(int quotationId, CancellationToken ct) =>
        await paymentRepository.GetByQuotationIdAsync(quotationId, ct);

    public async Task<ProofFileRecord?> GetProofMetadataAsync(int depositId, CancellationToken ct) =>
        await paymentRepository.GetProofMetadataAsync(depositId, ct);

    public async Task<CustomOrderPaymentResult<CustomOrderPaymentReceiptDto>> RetryWhatsAppAsync(
        int depositId,
        bool markSent,
        CancellationToken ct)
    {
        var existing = await paymentRepository.GetByDepositIdAsync(depositId, ct);
        if (existing is null)
            return new(Error: CustomOrderPaymentError.NotFound, ErrorCode: "RECEIPT_NOT_FOUND", Message: "Payment receipt not found.");

        var (status, shareUrl, notice) = BuildWhatsAppPayload(existing);
        if (markSent && !string.IsNullOrWhiteSpace(shareUrl))
        {
            status = "SENT";
            notice = "WhatsApp receipt link opened for customer delivery.";
        }

        try
        {
            await paymentRepository.UpdateWhatsAppBridgeAsync(depositId, status, shareUrl, ct);
        }
        catch
        {
            status = "FAILED";
            notice = "Payment is saved, but updating WhatsApp status failed. You can retry safely.";
        }

        return new(existing with
        {
            WhatsappStatus = status,
            WhatsappShareUrl = shareUrl,
            WhatsappNotice = notice
        });
    }

    private async Task<CustomOrderPaymentReceiptDto> AttachWhatsAppBridgeSafeAsync(
        CustomOrderPaymentReceiptDto receipt,
        CancellationToken ct)
    {
        try
        {
            var (status, shareUrl, notice) = BuildWhatsAppPayload(receipt);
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
                WhatsappNotice = "Payment succeeded and order is confirmed, but WhatsApp receipt preparation failed. Use Retry WhatsApp without re-recording payment."
            };
        }
    }

    public static (string Status, string? ShareUrl, string Notice) BuildWhatsAppPayload(
        CustomOrderPaymentReceiptDto receipt,
        DateOnly? nextDueDate = null,
        decimal? nextDueAmount = null)
    {
        var rawNumber = !string.IsNullOrWhiteSpace(receipt.CustomerWhatsapp)
            ? receipt.CustomerWhatsapp
            : receipt.CustomerPhone;

        var digits = Regex.Replace(rawNumber ?? string.Empty, "[^0-9]", "");
        if (digits.StartsWith("0", StringComparison.Ordinal) && digits.Length == 10)
            digits = "94" + digits[1..];

        if (digits.Length < 9)
        {
            return (
                "UNAVAILABLE",
                null,
                "Customer WhatsApp number is missing or invalid. Payment is confirmed; update contact details or print the receipt.");
        }

        var methodLabel = receipt.PaymentMethod switch
        {
            "BANK_TRANSFER" => "Bank Transfer",
            "CARD" => "Card",
            _ => "Cash"
        };

        var isInstallmentPlan = string.Equals(receipt.PaymentPlan, "INSTALLMENTS", StringComparison.OrdinalIgnoreCase)
            || receipt.PaymentType is "INSTALLMENT" or "FINAL_SETTLEMENT";

        var payKind = receipt.PaymentType switch
        {
            "FULL_PAYMENT" => "Full Payment",
            "FINAL_SETTLEMENT" => "Installment Final Settlement",
            "INSTALLMENT" => "Installment Payment",
            _ when isInstallmentPlan => "Installment Initial Payment",
            _ => receipt.RemainingBalance <= 0m ? "Full Payment" : "Advance Payment"
        };

        var planLabel = isInstallmentPlan ? "Installment Plan" : "Standard Custom Order";
        var nextLine = nextDueDate.HasValue && nextDueAmount.HasValue && nextDueAmount.Value > 0m && receipt.RemainingBalance > 0m
            ? $"\nNext Installment Due: Rs. {nextDueAmount.Value:N2} on {nextDueDate.Value:yyyy-MM-dd}"
            : string.Empty;
        var workshopLine = !string.IsNullOrWhiteSpace(receipt.LinkedJobTicketNo)
            ? $"\nWorkshop Ticket: {receipt.LinkedJobTicketNo}"
            : string.Empty;

        var text =
            $"Wimalasiri Furniture — WoodFlow Payment Receipt\n" +
            $"Hi {receipt.CustomerName}, we received your {payKind.ToLowerInvariant()} of Rs. {receipt.AmountPaid:N2} ({methodLabel}) for order {receipt.OrderNumber}.\n\n" +
            $"Receipt No: {receipt.ReceiptNumber}\n" +
            $"Payment Plan: {planLabel}\n" +
            $"Payment Type: {payKind}\n" +
            $"Payment Method: {methodLabel}\n" +
            $"Payment Date: {receipt.PaymentDate:yyyy-MM-dd HH:mm}\n" +
            $"Amount Received: Rs. {receipt.AmountPaid:N2}\n" +
            $"Order Total: Rs. {receipt.FinalOrderTotal:N2}\n" +
            $"Remaining Balance: Rs. {receipt.RemainingBalance:N2}" +
            nextLine +
            workshopLine +
            "\nThank you!";

        var url = $"https://wa.me/{digits}?text={Uri.EscapeDataString(text)}";
        return ("READY", url, "WhatsApp receipt prepared via Member 10 compatible link format.");
    }
}
