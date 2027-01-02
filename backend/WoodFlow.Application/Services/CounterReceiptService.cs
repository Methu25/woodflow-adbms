using System.Text.Json;
using System.Text.RegularExpressions;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Domain;

namespace WoodFlow.Application.Services;

public sealed class CounterReceiptService(
    IPosCounterRepository repository,
    IInstallmentRepository? installmentRepository = null,
    ICustomOrderPaymentRepository? paymentRepository = null)
{
    private const string DefaultTillNumber = "Till #01";
    private const string DefaultOwnerVerifier = "Wimalasiri (Owner)";
    private static readonly Regex SafeProofKeyRegex = new(@"^pos-proof-[a-f0-9]{32}\.(png|jpg|webp)$", RegexOptions.Compiled);
    private static readonly Regex SafeGuaranteeKeyRegex = new(@"^pos-guar-[a-f0-9]{32}\.(png|jpg|webp)$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static string NormalizeCategoryName(string category) => category switch
    {
        "Bed" or "Wardrobe" => "Bedroom",
        "Dining Set" => "Dining Room",
        "Sofa" => "Living Room",
        "Office & Study" => "Office",
        _ => category
    };

    public static PosProductDto MapProduct(ShowroomPosProduct item, bool includeCost = false)
    {
        var category = NormalizeCategoryName(item.Category);
        var (status, label) = item.CurrentStock <= 0
            ? ("OUT_OF_STOCK", "Out: 0 in stock")
            : item.CurrentStock <= item.MinReorderLevel
                ? ("LOW_STOCK", $"Low: {item.CurrentStock} in stock")
                : ("IN_STOCK", $"Floor: {item.CurrentStock} in stock");

        var imageUrl = ResolveProductImageUrl(item.SkuCode, item.ImageKey, category);

        return new PosProductDto(
            item.ProductId,
            item.SkuCode,
            item.Barcode,
            item.ItemName,
            category,
            item.RetailPrice,
            item.CurrentStock,
            item.MinReorderLevel,
            status,
            label,
            item.ImageKey,
            imageUrl,
            includeCost ? item.CostPrice : null
        );
    }

    public static string ResolveProductImageUrl(string skuCode, string? imageKey, string category)
    {
        var key = (imageKey ?? string.Empty).Trim().ToLowerInvariant();
        if (skuCode.Contains("WAR", StringComparison.OrdinalIgnoreCase) || skuCode.Contains("BED-012", StringComparison.OrdinalIgnoreCase) || key is "wardrobe" or "almirah")
            return "/assets/pos/teak-wardrobe.png";
        if (skuCode.Contains("BED", StringComparison.OrdinalIgnoreCase) || key is "bed" or "queenbed" || category.Equals("Bedroom", StringComparison.OrdinalIgnoreCase))
            return "/assets/pos/king-teak-bed.png";
        if (skuCode.Contains("DIN", StringComparison.OrdinalIgnoreCase) || key is "dining" || category.Equals("Dining Room", StringComparison.OrdinalIgnoreCase))
            return "/assets/pos/dining-table.png";
        return "/assets/pos/lounge-suite.png";
    }

    public static PosCustomerDto MapCustomer(PosCustomerSummary customer)
    {
        var initial = string.IsNullOrWhiteSpace(customer.FullName)
            ? "W"
            : char.ToUpperInvariant(customer.FullName.Trim()[0]).ToString();
        var tag = string.IsNullOrWhiteSpace(customer.DeliveryAddress) ||
                  customer.DeliveryAddress.Contains("Walk-in", StringComparison.OrdinalIgnoreCase)
            ? "Walk-in"
            : "Delivery";
        return new PosCustomerDto(
            customer.CustomerId,
            customer.FullName,
            customer.PhoneNumber,
            customer.WhatsappNumber,
            customer.DeliveryAddress,
            initial,
            $"{customer.PhoneNumber} · {tag}"
        );
    }

    public static PosInvoiceDto MapInvoice(ShowroomInvoiceRecord record)
    {
        var initial = string.IsNullOrWhiteSpace(record.CustomerName)
            ? "W"
            : char.ToUpperInvariant(record.CustomerName.Trim()[0]).ToString();
        var modeLabel = record.PaymentMode.ToUpperInvariant() switch
        {
            PosPaymentModes.Card => "Card",
            PosPaymentModes.BankTransfer => "Bank Slip",
            _ => "Cash"
        };

        var digits = Regex.Replace(record.CustomerPhone ?? string.Empty, "[^0-9]", "");
        if (digits.StartsWith("0") && digits.Length == 10)
            digits = "94" + digits[1..];
        if (string.IsNullOrWhiteSpace(digits))
            digits = "94771234567";

        var message = Uri.EscapeDataString(
            $"Thank you from Wimalasiri Furniture, Kottawa! Receipt #{record.InvoiceNumber} · Paid Rs. {record.TotalAmount:N2} ({modeLabel}).");
        var whatsappUrl = $"https://wa.me/{digits}?text={message}";

        var netBillRaw = Math.Max(0m, record.SubtotalAmount - record.DiscountAmount);
        var effectiveNetBill = netBillRaw > 0m ? netBillRaw : record.TotalAmount;
        var remainingBalance = record.IsCustomOrderDeposit && record.InvoiceStatus is not (PosInvoiceStatuses.Voided or PosInvoiceStatuses.Refunded)
            ? Math.Max(0m, effectiveNetBill - record.TotalAmount)
            : 0m;

        return new PosInvoiceDto(
            record.InvoiceId,
            record.InvoiceNumber,
            record.CustomerId,
            record.CustomerName,
            record.CustomerPhone ?? string.Empty,
            record.CustomerAddress,
            initial,
            record.SubtotalAmount,
            record.DiscountCode,
            record.DiscountPercent,
            record.DiscountAmount,
            record.TotalAmount,
            record.PaymentMode,
            modeLabel,
            record.PaymentReference,
            record.CashReceived,
            record.ChangeDue,
            record.InvoiceStatus,
            record.IsCustomOrderDeposit,
            record.TillNumber,
            record.BilledBy,
            record.BilledByName,
            record.InvoiceDate,
            record.VoidReason,
            record.VoidedAt,
            record.Items.Select(i => new PosInvoiceItemDto(
                i.ItemId, i.ProductId, i.SkuCode, i.ItemName, i.Quantity, i.UnitPrice, i.Subtotal, i.IsRefunded)).ToList(),
            whatsappUrl,
            effectiveNetBill,
            remainingBalance,
            record.DeliveryConfirmed,
            !string.IsNullOrWhiteSpace(record.ProofStorageKey),
            record.ProofFileName,
            !string.IsNullOrWhiteSpace(record.ProofStorageKey) ? $"/api/pos/invoices/{record.InvoiceId}/proof" : null,
            record.PaymentPlan,
            record.ExtraDepositCount,
            record.ExtraDepositsPaid,
            record.LinkedInstallmentAgreementNumber
        );
    }

    public static PosTillSummaryDto MapTillSession(PosTillSessionRecord s)
    {
        var varianceStatus = s.VarianceAmount == 0m
            ? "BALANCED"
            : s.VarianceAmount > 0m
                ? "OVERAGE"
                : "SHORTAGE";

        var zReport = string.IsNullOrWhiteSpace(s.ZReportNumber)
            ? $"ZR-{s.SessionDate:yyyy-MMdd}-01"
            : s.ZReportNumber!;

        return new PosTillSummaryDto(
            s.SessionId,
            s.SessionDate.ToString("yyyy-MM-dd"),
            s.SessionDate.ToString("ddd, dd MMM yyyy"),
            s.TillNumber,
            s.OpeningFloat,
            s.OpenedAt,
            s.CashInvoiceCount,
            s.CashSalesAmount,
            s.CardSlipCount,
            s.CardSalesAmount,
            s.BankSlipCount,
            s.BankSlipAmount,
            s.Notes5000Count,
            s.Notes1000Count,
            s.Notes500Count,
            s.Notes100Count,
            s.Coins50Count,
            s.CountedCashAmount,
            s.ExpectedCashAmount,
            s.VarianceAmount,
            varianceStatus,
            s.GrossDayRevenue,
            s.SafeDepositCash,
            s.SessionStatus,
            zReport,
            s.ClosedByName ?? "Yohan Methusael E J",
            s.VerifiedByName ?? DefaultOwnerVerifier,
            s.ClosedAt,
            s.CoinsAmount
        );
    }

    public static decimal ComputeCountedCash(int notes5000, int notes1000, int notes500, int notes100, int coins50, decimal coinsAmount = 0m) =>
        (notes5000 * 5000m) + (notes1000 * 1000m) + (notes500 * 500m) + (notes100 * 100m) + (coins50 * 50m) +
        Math.Round(coinsAmount, 2, MidpointRounding.AwayFromZero);

    public Task<PosCounterContextResponseDto> GetCounterContextAsync(string? category, string? search, CancellationToken ct) =>
        GetCounterContextAsync(category, search, isOwner: false, canEditSales: false, ct);

    public async Task<PosCounterContextResponseDto> GetCounterContextAsync(
        string? category,
        string? search,
        bool isOwner,
        bool canEditSales,
        CancellationToken ct)
    {
        var canViewCost = isOwner || canEditSales;
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var allProducts = await repository.ListProductsAsync(null, null, ct);
        var mappedAll = allProducts.Select(p => MapProduct(p, includeCost: canViewCost)).ToList();

        var filtered = mappedAll.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(category) && !category.Equals("All", StringComparison.OrdinalIgnoreCase) && !category.Equals("All Items", StringComparison.OrdinalIgnoreCase))
        {
            var norm = NormalizeCategoryName(category.Trim());
            filtered = filtered.Where(p => p.Category.Equals(norm, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            filtered = filtered.Where(p =>
                p.ItemName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                p.SkuCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                p.Barcode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                p.Category.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var customers = (await repository.ListCustomersAsync(null, ct)).Select(MapCustomer).ToList();
        var activeOrders = (await repository.ListActiveOrdersAsync(ct))
            .Select(o => new PosActiveOrderDto(o.OrderNumber, o.CustomerName, o.ItemSummary, o.AgreedPrice, o.DepositPaid, o.Status))
            .ToList();
        var till = await repository.GetTillSessionAsync(today, ct);
        var lowStockCount = mappedAll.Count(p => p.CurrentStock <= p.MinReorderLevel);
        var (defDisc, deltaDisc, safeMax) = await repository.GetDiscountPolicyAsync(ct);
        var drafts = await repository.ListDraftsAsync(ct);

        var discountPolicy = new PosDiscountPolicyDto(
            SafeAssistantMaxDiscountPercent: safeMax,
            DefaultDiscountPercent: defDisc,
            AssistantMaxDeltaPercent: deltaDisc,
            CanViewCost: canViewCost,
            CanApproveDiscounts: canViewCost,
            CanApproveInstallments: isOwner);

        return new PosCounterContextResponseDto(
            filtered.ToList(),
            customers,
            activeOrders,
            till.TillNumber,
            till.SessionStatus,
            till.OpeningFloat,
            lowStockCount,
            discountPolicy,
            drafts.Count(d => d.DraftStatus == "PENDING_APPROVAL")
        );
    }

    public async Task<IReadOnlyList<PosCustomerDto>> SearchCustomersAsync(string? search, CancellationToken ct) =>
        (await repository.ListCustomersAsync(search, ct)).Select(MapCustomer).ToList();

    public async Task<PosWriteResult<PosCustomerDto>> CreateCustomerAsync(CreatePosCustomerRequest request, CancellationToken ct)
    {
        var fullName = (request.FullName ?? string.Empty).Trim();
        var phone = (request.PhoneNumber ?? string.Empty).Trim();
        if (fullName.Length < 2 || fullName.Length > 100)
            return new(Error: PosWriteError.Validation, Message: "Customer full name must be between 2 and 100 characters.");
        if (phone.Length < 7 || phone.Length > 20)
            return new(Error: PosWriteError.Validation, Message: "Enter a valid customer phone number.");

        var normalized = new CreatePosCustomerRequest(
            fullName,
            phone,
            string.IsNullOrWhiteSpace(request.WhatsappNumber) ? phone : request.WhatsappNumber.Trim(),
            string.IsNullOrWhiteSpace(request.DeliveryAddress) ? "Walk-in · Kottawa Showroom" : request.DeliveryAddress.Trim()
        );

        var saved = await repository.CreateCustomerAsync(normalized, ct);
        return saved.Error == PosWriteError.None && saved.Data is not null
            ? new(MapCustomer(saved.Data))
            : new(Error: saved.Error, Message: saved.Message);
    }

    public Task<PosWriteResult<PosInvoiceDto>> CreateInvoiceAsync(
        int actorId,
        string actorName,
        bool isOwner,
        CreatePosInvoiceRequest request,
        CancellationToken ct) =>
        CreateInvoiceAsync(actorId, actorName, isOwner, canEditSales: isOwner, request, ct);

    public async Task<PosWriteResult<PosInvoiceDto>> CreateInvoiceAsync(
        int actorId,
        string actorName,
        bool isOwner,
        bool canEditSales,
        CreatePosInvoiceRequest request,
        CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var till = await repository.GetTillSessionAsync(today, ct);
        if (string.Equals(till.SessionStatus, "CLOSED", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                Error: PosWriteError.TillClosed,
                Message: $"Register {till.TillNumber} is closed and locked for today. All POS checkouts are blocked until the next opening float is verified.");
        }

        if (request.Items is null || request.Items.Count == 0)
            return new(Error: PosWriteError.Validation, Message: "Add at least one furniture item to the current bill before checkout.");

        var mode = (request.PaymentMode ?? string.Empty).Trim().ToUpperInvariant();
        if (!PosPaymentModes.All.Contains(mode))
            return new(Error: PosWriteError.Validation, Message: "Payment mode must be CASH, CARD, or BANK_TRANSFER.");

        var groupedItems = request.Items
            .GroupBy(i => i.ProductId)
            .Select(g => (ProductId: g.Key, Quantity: g.Sum(x => x.Quantity)))
            .ToList();

        if (groupedItems.Any(i => i.ProductId <= 0 || i.Quantity <= 0 || i.Quantity > 100))
            return new(Error: PosWriteError.Validation, Message: "Each line item must specify a valid product and positive quantity.");

        var computedLines = new List<PosComputedLine>(groupedItems.Count);
        decimal totalCost = 0m;
        var hasAllCosts = true;
        foreach (var (productId, qty) in groupedItems)
        {
            var product = await repository.GetProductByIdAsync(productId, ct);
            if (product is null || !product.IsActive)
                return new(Error: PosWriteError.NotFound, Message: $"Furniture product #{productId} was not found in the active showroom catalog.");

            if (product.CurrentStock < qty)
            {
                return new(
                    Error: PosWriteError.InsufficientStock,
                    Message: $"Database trigger trg_pos_stock_deduct aborted checkout: {product.ItemName} ({product.SkuCode}) only has {product.CurrentStock} unit(s) available.");
            }

            if (product.CostPrice.HasValue)
                totalCost += Math.Round(product.CostPrice.Value * qty, 2, MidpointRounding.AwayFromZero);
            else
                hasAllCosts = false;

            var lineSubtotal = Math.Round(product.RetailPrice * qty, 2, MidpointRounding.AwayFromZero);
            computedLines.Add(new PosComputedLine(
                product.ProductId,
                product.SkuCode,
                product.ItemName,
                qty,
                product.RetailPrice,
                lineSubtotal));
        }

        if (request.CustomerId is > 0)
        {
            var customer = await repository.GetCustomerByIdAsync(request.CustomerId.Value, ct);
            if (customer is null)
                return new(Error: PosWriteError.NotFound, Message: "Selected customer record was not found.");
        }

        var subtotal = computedLines.Sum(l => l.Subtotal);

        // Enforce 3-tier profit-protected discount rules (Safe cap -> sales.edit above cost -> Owner override)
        var requestedDiscountPct = Math.Max(0m, request.DiscountPercent);
        var requestedDiscountAmt = Math.Max(0m, request.DiscountAmount);
        if (requestedDiscountPct > 50m)
            return new(Error: PosWriteError.Validation, Message: "Counter discount percentage cannot exceed 50%.");

        var discountAmount = requestedDiscountPct > 0m
            ? Math.Round(subtotal * (requestedDiscountPct / 100m), 2, MidpointRounding.AwayFromZero)
            : Math.Round(requestedDiscountAmt, 2, MidpointRounding.AwayFromZero);

        if (discountAmount > subtotal)
            return new(Error: PosWriteError.Validation, Message: "Discount amount cannot exceed bill subtotal.");

        var effectiveDiscountPct = subtotal > 0m ? Math.Round((discountAmount / subtotal) * 100m, 2, MidpointRounding.AwayFromZero) : 0m;
        if (effectiveDiscountPct > 50m)
            return new(Error: PosWriteError.Validation, Message: "Counter discount cannot exceed 50% of the bill subtotal.");

        var matchedApprovedDraft = false;
        if (request.DraftId is > 0)
        {
            var draft = await repository.GetDraftByIdAsync(request.DraftId.Value, ct);
            if (draft is not null && draft.DraftStatus == "APPROVED" && draft.ApprovalType == "DISCOUNT")
            {
                if (!DraftMatchesCheckout(draft, computedLines, subtotal, discountAmount))
                {
                    return new(
                        Error: PosWriteError.OwnerAuthorizationRequired,
                        Message: "Bill items or discount changed after approval. Request fresh discount approval before checkout.");
                }
                matchedApprovedDraft = true;
            }
        }

        if (discountAmount > 0m && !matchedApprovedDraft)
        {
            var netCheck = subtotal - discountAmount;
            if (isOwner)
            {
                // Owner may approve any discount up to 50% (including clearance below cost).
            }
            else if (canEditSales)
            {
                if (hasAllCosts && totalCost > 0m && netCheck < totalCost)
                {
                    return new(
                        Error: PosWriteError.OwnerAuthorizationRequired,
                        Message: $"Discount drops net sale (Rs. {netCheck:N2}) below actual cost (Rs. {totalCost:N2}). Only the Owner can approve a below-cost clearance sale.");
                }
            }
            else
            {
                var (_, _, safeMax) = await repository.GetDiscountPolicyAsync(ct);
                if (effectiveDiscountPct > safeMax)
                {
                    return new(
                        Error: PosWriteError.OwnerAuthorizationRequired,
                        Message: $"Discounts above your {safeMax:0.##}% safe limit require Senior Manager (sales.edit) or Owner approval. Use Request Discount Approval to hold this bill.");
                }
                if (hasAllCosts && totalCost > 0m && netCheck < totalCost)
                {
                    return new(
                        Error: PosWriteError.OwnerAuthorizationRequired,
                        Message: "This discount drops below product cost. Use Request Discount Approval for Senior Manager or Owner review.");
                }
            }
        }

        var netAfterDiscount = subtotal - discountAmount;
        var minAdvance = Math.Round(netAfterDiscount / 3m, 2, MidpointRounding.AwayFromZero);
        var requestedAdvance = request.AdvanceAmount.HasValue
            ? Math.Round(request.AdvanceAmount.Value, 2, MidpointRounding.AwayFromZero)
            : (request.IsCustomOrderDeposit ? minAdvance : netAfterDiscount);

        if (requestedAdvance > netAfterDiscount)
            return new(Error: PosWriteError.Validation, Message: $"Advance payment (Rs. {requestedAdvance:N2}) cannot exceed the net bill total (Rs. {netAfterDiscount:N2}).");

        var isDeposit = requestedAdvance < netAfterDiscount;
        if (isDeposit)
        {
            if (request.CustomerId is not > 0)
            {
                return new(
                    Error: PosWriteError.Validation,
                    Message: "Select a registered customer for a retail advance payment order.");
            }
            if (requestedAdvance < minAdvance)
            {
                return new(
                    Error: PosWriteError.Validation,
                    Message: $"Retail advance payment (Rs. {requestedAdvance:N2}) must be at least 1/3 of the net bill total (Rs. {minAdvance:N2}).");
            }
        }

        var totalPayable = isDeposit ? requestedAdvance : netAfterDiscount;
        var deliveryConfirmed = !isDeposit;

        string? reference = string.IsNullOrWhiteSpace(request.PaymentReference) ? null : request.PaymentReference.Trim();
        decimal cashReceived = 0m;
        decimal changeDue = 0m;

        if (mode == PosPaymentModes.Cash)
        {
            cashReceived = request.CashReceived > 0m ? Math.Round(request.CashReceived, 2, MidpointRounding.AwayFromZero) : totalPayable;
            if (cashReceived < totalPayable)
            {
                return new(
                    Error: PosWriteError.Validation,
                    Message: $"Cash received (Rs. {cashReceived:N2}) is less than total payable (Rs. {totalPayable:N2}).");
            }
            changeDue = cashReceived - totalPayable;
            reference ??= DefaultTillNumber;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(reference) || reference.Length < 4)
            {
                return new(
                    Error: PosWriteError.Validation,
                    Message: mode == PosPaymentModes.Card
                        ? "Card POS terminal approval reference number is required."
                        : "Bank Slip deposit reference number is required.");
            }
            if (mode == PosPaymentModes.BankTransfer && !IsValidProofKey(request.ProofStorageKey))
            {
                return new(
                    Error: PosWriteError.Validation,
                    Message: "Bank transfer requires an uploaded payment proof image (PNG, JPG, or WEBP).");
            }
            cashReceived = totalPayable;
        }

        var validProofKey = IsValidProofKey(request.ProofStorageKey) ? request.ProofStorageKey!.Trim() : null;
        var discountCode = discountAmount > 0m
            ? (string.IsNullOrWhiteSpace(request.DiscountCode)
                ? (requestedDiscountPct > 0m ? $"DISC-{requestedDiscountPct:0.##}%" : $"DISC-LKR")
                : request.DiscountCode.Trim())
            : null;

        var checkout = new PosComputedCheckout(
            request.CustomerId,
            computedLines,
            subtotal,
            discountCode,
            requestedDiscountPct > 0m ? requestedDiscountPct : effectiveDiscountPct,
            discountAmount,
            totalPayable,
            mode,
            reference,
            cashReceived,
            changeDue,
            PosInvoiceStatuses.Paid,
            isDeposit,
            DefaultTillNumber,
            "FULL",
            string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim(),
            deliveryConfirmed,
            validProofKey is not null ? request.ProofFileName : null,
            validProofKey is not null ? request.ProofContentType : null,
            validProofKey,
            null,
            null,
            null,
            request.DraftId
        );

        var saved = await repository.CreateInvoiceAsync(actorId, actorName, checkout, ct);
        return saved.Error == PosWriteError.None && saved.Data is not null
            ? new(MapInvoice(saved.Data))
            : new(Error: saved.Error, Message: saved.Message);
    }

    public async Task<PosWriteResult<PosInstallmentCheckoutResponseDto>> CreateInstallmentCheckoutAsync(
        int actorId,
        string actorName,
        bool isOwner,
        CreatePosInstallmentCheckoutRequest request,
        CancellationToken ct)
    {
        if (!isOwner)
        {
            return new(
                Error: PosWriteError.OwnerAuthorizationRequired,
                Message: "Only the Owner can approve a trusted customer installment agreement.");
        }

        if (installmentRepository is null || paymentRepository is null)
        {
            return new(
                Error: PosWriteError.Validation,
                Message: "Installment services are not configured.");
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var till = await repository.GetTillSessionAsync(today, ct);
        if (string.Equals(till.SessionStatus, "CLOSED", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                Error: PosWriteError.TillClosed,
                Message: $"Register {till.TillNumber} is closed and locked for today. Installment checkouts are blocked until reopened.");
        }

        if (request.CustomerId <= 0)
            return new(Error: PosWriteError.Validation, Message: "Select a registered customer for an installment agreement.");

        var customer = await repository.GetCustomerByIdAsync(request.CustomerId, ct);
        if (customer is null)
            return new(Error: PosWriteError.NotFound, Message: "Selected customer record was not found.");

        if (!request.IsTrustedCustomer)
            return new(Error: PosWriteError.Validation, Message: "Installment agreements require Owner confirmation that this is a trusted customer.");

        if (string.IsNullOrWhiteSpace(request.GuarantorName) ||
            string.IsNullOrWhiteSpace(request.GuarantorPhone) ||
            string.IsNullOrWhiteSpace(request.GuarantorNic) ||
            string.IsNullOrWhiteSpace(request.GuarantorAddress))
        {
            return new(Error: PosWriteError.Validation, Message: "Guarantor name, phone, NIC, and address are all required.");
        }

        var collectionOption = (request.CollectionOption ?? string.Empty).Trim().ToUpperInvariant();
        if (collectionOption is not (InstallmentPlanCalculator.CollectionKeepInShop or InstallmentPlanCalculator.CollectionEarly))
            return new(Error: PosWriteError.Validation, Message: "Collection option must be KEEP_IN_SHOP or EARLY_COLLECTION.");

        if (!InstallmentPlanCalculator.AllowedInstallmentCounts.Contains(request.InstallmentCount))
            return new(Error: PosWriteError.Validation, Message: "Installment plan must be 3 or 6 scheduled installments.");

        var dueErr = InstallmentPlanCalculator.ValidateCustomDueDates(request.DueDates, request.InstallmentCount);
        if (dueErr is not null)
            return new(Error: PosWriteError.Validation, Message: dueErr);

        if (request.Items is null || request.Items.Count == 0)
            return new(Error: PosWriteError.Validation, Message: "Add at least one furniture item before starting an installment agreement.");

        var mode = (request.InitialPaymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        if (!PosPaymentModes.All.Contains(mode))
            return new(Error: PosWriteError.Validation, Message: "Initial payment method must be CASH, CARD, or BANK_TRANSFER.");

        var groupedItems = request.Items
            .GroupBy(i => i.ProductId)
            .Select(g => (ProductId: g.Key, Quantity: g.Sum(x => x.Quantity)))
            .ToList();

        if (groupedItems.Any(i => i.ProductId <= 0 || i.Quantity <= 0 || i.Quantity > 100))
            return new(Error: PosWriteError.Validation, Message: "Each line item must specify a valid product and positive quantity.");

        var computedLines = new List<PosComputedLine>(groupedItems.Count);
        foreach (var (productId, qty) in groupedItems)
        {
            var product = await repository.GetProductByIdAsync(productId, ct);
            if (product is null || !product.IsActive)
                return new(Error: PosWriteError.NotFound, Message: $"Furniture product #{productId} was not found in the active showroom catalog.");

            if (product.CurrentStock < qty)
            {
                return new(
                    Error: PosWriteError.InsufficientStock,
                    Message: $"Insufficient showroom stock: {product.ItemName} ({product.SkuCode}) only has {product.CurrentStock} unit(s) available.");
            }

            var lineSubtotal = Math.Round(product.RetailPrice * qty, 2, MidpointRounding.AwayFromZero);
            computedLines.Add(new PosComputedLine(product.ProductId, product.SkuCode, product.ItemName, qty, product.RetailPrice, lineSubtotal));
        }

        var subtotal = computedLines.Sum(l => l.Subtotal);
        var requestedDiscountPct = Math.Max(0m, request.DiscountPercent);
        var requestedDiscountAmt = Math.Max(0m, request.DiscountAmount);
        if (requestedDiscountPct > 50m)
            return new(Error: PosWriteError.Validation, Message: "Counter discount percentage cannot exceed 50%.");

        var discountAmount = requestedDiscountPct > 0m
            ? Math.Round(subtotal * (requestedDiscountPct / 100m), 2, MidpointRounding.AwayFromZero)
            : Math.Round(requestedDiscountAmt, 2, MidpointRounding.AwayFromZero);

        if (discountAmount > subtotal)
            return new(Error: PosWriteError.Validation, Message: "Discount amount cannot exceed bill subtotal.");

        var originalBillTotal = Math.Round(subtotal - discountAmount, 2, MidpointRounding.AwayFromZero);
        if (originalBillTotal <= 0m)
            return new(Error: PosWriteError.Validation, Message: "Net bill total must be greater than zero.");

        var policy = await installmentRepository.GetPolicyAsync(ct);
        var chargeType = string.IsNullOrWhiteSpace(request.ChargeType) ? policy.DefaultChargeType : request.ChargeType.Trim().ToUpperInvariant();
        if (chargeType is not (InstallmentPlanCalculator.ChargeTypePercent or InstallmentPlanCalculator.ChargeTypeFixed))
            return new(Error: PosWriteError.Validation, Message: "Charge type must be PERCENT or FIXED.");

        var chargeValue = Math.Max(0m, request.ChargeValue);
        var completionDiscountPct = collectionOption == InstallmentPlanCalculator.CollectionKeepInShop
            ? (request.CompletionDiscountPercent ?? policy.DefaultCompletionDiscountPercent)
            : 0m;

        var breakdown = InstallmentPlanCalculator.Calculate(
            originalBillTotal,
            chargeType,
            chargeValue,
            policy.MinInitialPaymentPercent,
            request.InitialPaymentAmount,
            request.InstallmentCount,
            collectionOption,
            completionDiscountPct);

        if (breakdown.InitialPaymentAmount < breakdown.MinInitialPaymentAmount)
        {
            return new(
                Error: PosWriteError.Validation,
                Message: $"Initial payment Rs. {breakdown.InitialPaymentAmount:N2} is below the mandatory {breakdown.MinInitialPaymentPercent:0.##}% minimum of Rs. {breakdown.MinInitialPaymentAmount:N2}.");
        }

        if (breakdown.InitialPaymentAmount >= breakdown.FinalInstallmentTotal)
        {
            return new(
                Error: PosWriteError.Validation,
                Message: "Initial payment covers 100% of the installment total. Use Full Payment checkout instead.");
        }

        string? reference = string.IsNullOrWhiteSpace(request.PaymentReference) ? null : request.PaymentReference.Trim();
        decimal cashReceived = breakdown.InitialPaymentAmount;
        decimal changeDue = 0m;

        if (mode == PosPaymentModes.Cash)
        {
            cashReceived = request.CashReceived > 0m
                ? Math.Round(request.CashReceived, 2, MidpointRounding.AwayFromZero)
                : breakdown.InitialPaymentAmount;
            if (cashReceived < breakdown.InitialPaymentAmount)
            {
                return new(
                    Error: PosWriteError.Validation,
                    Message: $"Cash received (Rs. {cashReceived:N2}) is below the initial payment (Rs. {breakdown.InitialPaymentAmount:N2}).");
            }
            changeDue = cashReceived - breakdown.InitialPaymentAmount;
            reference ??= DefaultTillNumber;
        }
        else if (string.IsNullOrWhiteSpace(reference) || reference.Length < 4)
        {
            return new(
                Error: PosWriteError.Validation,
                Message: mode == PosPaymentModes.Card
                    ? "Card POS terminal approval reference number is required."
                    : "Bank Slip deposit reference number is required.");
        }
        else if (mode == PosPaymentModes.BankTransfer && !IsValidProofKey(request.ProofStorageKey))
        {
            return new(
                Error: PosWriteError.Validation,
                Message: "Bank transfer requires an uploaded payment proof image (PNG, JPG, or WEBP).");
        }

        var validProofKey = IsValidProofKey(request.ProofStorageKey) ? request.ProofStorageKey!.Trim() : null;
        var validGuaranteeKey = IsValidGuaranteeKey(request.GuaranteeStorageKey) ? request.GuaranteeStorageKey!.Trim() : null;
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        var discountCode = discountAmount > 0m
            ? (string.IsNullOrWhiteSpace(request.DiscountCode) ? $"DISC-{Math.Round(requestedDiscountPct):0}" : request.DiscountCode.Trim())
            : null;

        var checkout = new PosComputedCheckout(
            request.CustomerId,
            computedLines,
            subtotal,
            discountCode,
            requestedDiscountPct,
            discountAmount,
            breakdown.InitialPaymentAmount,
            mode,
            reference,
            cashReceived,
            changeDue,
            PosInvoiceStatuses.Paid,
            false,
            DefaultTillNumber,
            "INSTALLMENTS",
            idempotencyKey,
            false,
            validProofKey is not null ? request.ProofFileName : null,
            validProofKey is not null ? request.ProofContentType : null,
            validProofKey,
            validGuaranteeKey is not null ? request.GuaranteeFileName : null,
            validGuaranteeKey is not null ? request.GuaranteeContentType : null,
            validGuaranteeKey,
            request.DraftId
        );

        var installmentCmd = new RegisterRetailInstallmentCommand(
            RetailInvoiceId: null,
            RetailOrderNumber: null,
            CustomerId: request.CustomerId,
            OriginalBillTotal: originalBillTotal,
            IsTrustedCustomer: true,
            GuarantorName: request.GuarantorName.Trim(),
            GuarantorPhone: request.GuarantorPhone.Trim(),
            GuarantorNic: request.GuarantorNic.Trim(),
            GuarantorAddress: request.GuarantorAddress.Trim(),
            GuaranteeNotes: string.IsNullOrWhiteSpace(request.GuaranteeNotes) ? null : request.GuaranteeNotes.Trim(),
            CollectionOption: collectionOption,
            InstallmentCount: request.InstallmentCount,
            ChargeType: breakdown.ChargeType,
            ChargeValue: breakdown.ChargeValue,
            CompletionDiscountPercent: breakdown.CompletionDiscountPercent,
            DueDates: request.DueDates,
            InitialPaymentAmount: breakdown.InitialPaymentAmount,
            InitialPaymentMethod: mode,
            InitialReceiptReference: reference,
            IdempotencyKey: idempotencyKey
        );

        var saved = await repository.CreateInstallmentInvoiceAsync(actorId, actorName, checkout, installmentCmd, ct);
        if (saved.Error != PosWriteError.None || saved.Data is null)
            return new(Error: saved.Error, Message: saved.Message);

        var receiptWithWa = saved.Data.InitialReceipt;
        try
        {
            var nextItem = saved.Data.Agreement.Schedule.FirstOrDefault(s => s.ItemStatus != "PAID");
            var (waStatus, waUrl, waNotice) = CustomOrderPaymentService.BuildWhatsAppPayload(
                receiptWithWa, nextItem?.DueDate, nextItem?.RemainingAmount);
            await paymentRepository.UpdateWhatsAppBridgeAsync(receiptWithWa.DepositId, waStatus, waUrl, ct);
            receiptWithWa = receiptWithWa with
            {
                WhatsappStatus = waStatus,
                WhatsappShareUrl = waUrl,
                WhatsappNotice = waNotice
            };
        }
        catch
        {
            receiptWithWa = receiptWithWa with
            {
                WhatsappStatus = "FAILED",
                WhatsappShareUrl = null,
                WhatsappNotice = "Installment agreement saved, but WhatsApp receipt preparation failed."
            };
        }

        return new(new PosInstallmentCheckoutResponseDto(
            MapInvoice(saved.Data.Invoice),
            saved.Data.Agreement,
            receiptWithWa,
            saved.Data.Invoice.ChangeDue,
            saved.Data.WasDuplicate));
    }

    public async Task<PosInvoiceHistoryResponseDto> ListInvoicesAsync(
        string? search,
        string? paymentMode,
        DateOnly? date,
        CancellationToken ct)
    {
        var allRecords = await repository.ListInvoicesAsync(null, null, null, ct);
        var filteredRecords = await repository.ListInvoicesAsync(search, paymentMode, date, ct);

        return new PosInvoiceHistoryResponseDto(
            filteredRecords.Select(MapInvoice).ToList(),
            allRecords.Count,
            allRecords.Count(r => r.InvoiceStatus == PosInvoiceStatuses.Paid),
            allRecords.Count(r => r.InvoiceStatus == PosInvoiceStatuses.Pending),
            allRecords.Count(r => r.InvoiceStatus is PosInvoiceStatuses.Voided or PosInvoiceStatuses.Refunded)
        );
    }

    public async Task<PosInvoiceDto?> GetInvoiceByIdAsync(int invoiceId, CancellationToken ct) =>
        await repository.GetInvoiceByIdAsync(invoiceId, ct) is { } record ? MapInvoice(record) : null;

    public async Task<PosWriteResult<PosInvoiceDto>> VoidOrRefundInvoiceAsync(
        int actorId,
        string actorName,
        bool isOwner,
        int invoiceId,
        VoidRefundInvoiceRequest request,
        CancellationToken ct)
    {
        if (!isOwner)
        {
            return new(
                Error: PosWriteError.OwnerAuthorizationRequired,
                Message: "Only an Owner account can authorize invoice voids or refunds.");
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var till = await repository.GetTillSessionAsync(today, ct);
        if (string.Equals(till.SessionStatus, "CLOSED", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                Error: PosWriteError.TillClosed,
                Message: $"Register {till.TillNumber} is closed and locked. Voids and refunds are blocked until tomorrow's opening float.");
        }

        var reason = (request.Reason ?? string.Empty).Trim();
        if (reason.Length < 4 || reason.Length > 300)
            return new(Error: PosWriteError.Validation, Message: "Provide a clear refund or void reason (minimum 4 characters).");

        var pin = (request.OwnerPin ?? string.Empty).Trim();
        if (pin.Length < 4 || pin.Length > 8 || !pin.All(char.IsDigit))
            return new(Error: PosWriteError.InvalidOwnerPin, Message: "Enter a valid 4–8 digit Owner Security PIN to confirm void/refund.");

        var itemIds = request.ItemIds is { Count: > 0 } ? request.ItemIds : null;
        var updated = await repository.VoidOrRefundInvoiceAsync(actorId, actorName, invoiceId, reason, itemIds, ct);
        return updated.Error == PosWriteError.None && updated.Data is not null
            ? new(MapInvoice(updated.Data))
            : new(Error: updated.Error, Message: updated.Message);
    }

    public async Task<PosTillSummaryDto> GetTillSummaryAsync(DateOnly? date, CancellationToken ct)
    {
        var targetDate = date ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        return MapTillSession(await repository.GetTillSessionAsync(targetDate, ct));
    }

    public async Task<PosWriteResult<PosTillSummaryDto>> UpdateTillCountAsync(
        int actorId,
        DateOnly? date,
        TillDenominationRequest request,
        CancellationToken ct)
    {
        if (request.Notes5000Count < 0 || request.Notes1000Count < 0 || request.Notes500Count < 0 ||
            request.Notes100Count < 0 || request.Coins50Count < 0 || request.CoinsAmount < 0m)
        {
            return new(Error: PosWriteError.Validation, Message: "Denomination note/coin counts and coin amount cannot be negative.");
        }

        var targetDate = date ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var current = await repository.GetTillSessionAsync(targetDate, ct);
        if (string.Equals(current.SessionStatus, "CLOSED", StringComparison.OrdinalIgnoreCase))
            return new(Error: PosWriteError.TillClosed, Message: "Till session is already locked for this date.");

        var updated = await repository.SaveTillCountAsync(actorId, targetDate, request, ct);
        return new(MapTillSession(updated));
    }

    public async Task<PosWriteResult<PosTillSummaryDto>> CloseTillDayAsync(
        int actorId,
        string actorName,
        DateOnly? date,
        CloseTillDayRequest request,
        CancellationToken ct)
    {
        if (request.Notes5000Count < 0 || request.Notes1000Count < 0 || request.Notes500Count < 0 ||
            request.Notes100Count < 0 || request.Coins50Count < 0 || request.CoinsAmount < 0m)
        {
            return new(Error: PosWriteError.Validation, Message: "Denomination note/coin counts and coin amount cannot be negative.");
        }

        var targetDate = date ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var closed = await repository.CloseTillDayAsync(actorId, actorName, targetDate, request, ct);
        return closed.Error == PosWriteError.None && closed.Data is not null
            ? new(MapTillSession(closed.Data))
            : new(Error: closed.Error, Message: closed.Message);
    }

    public async Task<PosWriteResult<PosTillSummaryDto>> ReopenTillDayAsync(
        int actorId,
        bool isOwner,
        DateOnly? date,
        CancellationToken ct)
    {
        if (!isOwner)
        {
            return new(
                Error: PosWriteError.OwnerAuthorizationRequired,
                Message: "Only an Owner account can reopen a closed showroom till session.");
        }

        var targetDate = date ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var reopened = await repository.ReopenTillDayAsync(actorId, targetDate, ct);
        return reopened.Error == PosWriteError.None && reopened.Data is not null
            ? new(MapTillSession(reopened.Data))
            : new(Error: reopened.Error, Message: reopened.Message);
    }

    public Task<ProofFileRecord?> GetInvoiceProofAsync(int invoiceId, CancellationToken ct) =>
        repository.GetInvoiceProofAsync(invoiceId, ct);

    public async Task<IReadOnlyList<PosDraftBillDto>> ListDraftsAsync(bool isOwner, bool canEditSales, CancellationToken ct)
    {
        var includeCost = isOwner || canEditSales;
        var products = (await repository.ListProductsAsync(null, null, ct)).ToDictionary(p => p.ProductId);
        var records = await repository.ListDraftsAsync(ct);
        return records.Select(r => MapDraft(r, products, includeCost)).ToList();
    }

    public async Task<PosWriteResult<PosDraftBillDto>> SaveDraftAsync(
        int actorId,
        string actorName,
        bool isOwner,
        bool canEditSales,
        SavePosDraftBillRequest request,
        CancellationToken ct)
    {
        var built = await BuildDraftRecordAsync(0, "", actorId, actorName, isOwner, canEditSales, request, ct);
        if (built.Error != PosWriteError.None || built.Data is null)
            return new(Error: built.Error, Message: built.Message);

        var saved = await repository.SaveDraftAsync(actorId, actorName, built.Data, ct);
        if (saved.Error != PosWriteError.None || saved.Data is null)
            return new(Error: saved.Error, Message: saved.Message);

        var products = (await repository.ListProductsAsync(null, null, ct)).ToDictionary(p => p.ProductId);
        return new(MapDraft(saved.Data, products, isOwner || canEditSales));
    }

    public async Task<PosWriteResult<PosDraftBillDto>> UpdateDraftAsync(
        int draftId,
        int actorId,
        string actorName,
        bool isOwner,
        bool canEditSales,
        SavePosDraftBillRequest request,
        CancellationToken ct)
    {
        var existing = await repository.GetDraftByIdAsync(draftId, ct);
        if (existing is null)
            return new(Error: PosWriteError.NotFound, Message: "Draft bill not found.");

        if (existing.DraftStatus is "CONVERTED" or "CANCELLED")
            return new(Error: PosWriteError.AlreadyVoided, Message: "This draft bill is already closed and cannot be edited.");

        var isElevated = isOwner || canEditSales;
        if (existing.DraftStatus is "PENDING_APPROVAL" or "APPROVED")
        {
            if (existing.ApprovalType == "INSTALLMENT" && !isOwner)
                return new(Error: PosWriteError.OwnerAuthorizationRequired, Message: "Only the Owner can modify a pending installment bill.");
            if (!isElevated)
                return new(Error: PosWriteError.OwnerAuthorizationRequired, Message: "This bill is locked awaiting approval. Ask a Senior Manager or Owner to edit or return it.");
        }
        else if (!isElevated && existing.CreatedBy.HasValue && existing.CreatedBy.Value != actorId)
        {
            return new(Error: PosWriteError.OwnerAuthorizationRequired, Message: "You can only edit your own draft bills.");
        }

        var built = await BuildDraftRecordAsync(draftId, existing.DraftNumber, actorId, actorName, isOwner, canEditSales, request, ct);
        if (built.Error != PosWriteError.None || built.Data is null)
            return new(Error: built.Error, Message: built.Message);

        var updated = await repository.UpdateDraftAsync(actorId, actorName, built.Data, ct);
        if (updated.Error != PosWriteError.None || updated.Data is null)
            return new(Error: updated.Error, Message: updated.Message);

        var products = (await repository.ListProductsAsync(null, null, ct)).ToDictionary(p => p.ProductId);
        return new(MapDraft(updated.Data, products, isElevated));
    }

    public async Task<PosWriteResult<PosDraftBillDto>> ApproveDraftDiscountAsync(
        int draftId,
        int actorId,
        string actorName,
        bool isOwner,
        bool canEditSales,
        ApprovePosDraftDiscountRequest request,
        CancellationToken ct)
    {
        if (!isOwner && !canEditSales)
            return new(Error: PosWriteError.OwnerAuthorizationRequired, Message: "Discount approval requires Senior Manager (sales.edit) or Owner permission.");

        var existing = await repository.GetDraftByIdAsync(draftId, ct);
        if (existing is null)
            return new(Error: PosWriteError.NotFound, Message: "Draft bill not found.");

        if (existing.DraftStatus is "CONVERTED" or "CANCELLED")
            return new(Error: PosWriteError.AlreadyVoided, Message: "Draft bill is already closed.");

        var discType = (request.DiscountType ?? "PERCENT").Trim().ToUpperInvariant();
        if (discType is not ("PERCENT" or "FIXED"))
            return new(Error: PosWriteError.Validation, Message: "Discount type must be PERCENT or FIXED.");

        var discVal = Math.Round(Math.Max(0m, request.DiscountValue), 2, MidpointRounding.AwayFromZero);
        var items = DeserializeDraftItems(existing.ItemsJson);
        var subtotal = items.Sum(i => i.UnitPrice * i.Quantity);
        var discAmt = discType == "PERCENT"
            ? Math.Round(subtotal * (discVal / 100m), 2, MidpointRounding.AwayFromZero)
            : discVal;

        if (discAmt > subtotal || (subtotal > 0m && (discAmt / subtotal) * 100m > 50m))
            return new(Error: PosWriteError.Validation, Message: "Approved discount cannot exceed 50% of the bill subtotal.");

        var products = (await repository.ListProductsAsync(null, null, ct)).ToDictionary(p => p.ProductId);
        var (totalCost, hasAllCosts) = ComputeDraftCost(items, products);
        var netAfter = subtotal - discAmt;

        if (!isOwner && hasAllCosts && totalCost > 0m && netAfter < totalCost)
        {
            return new(
                Error: PosWriteError.OwnerAuthorizationRequired,
                Message: $"Cannot approve below-cost discount: net sale (Rs. {netAfter:N2}) is below actual cost (Rs. {totalCost:N2}). Only the Owner can approve below-cost sales.");
        }

        var approved = await repository.ApproveDraftDiscountAsync(draftId, actorId, actorName, discType, discVal, request.ApprovalNotes?.Trim(), ct);
        return approved.Error == PosWriteError.None && approved.Data is not null
            ? new(MapDraft(approved.Data, products, includeCost: true))
            : new(Error: approved.Error, Message: approved.Message);
    }

    public async Task<PosWriteResult<PosDraftBillDto>> ReturnDraftAsync(
        int draftId,
        int actorId,
        string actorName,
        bool isOwner,
        bool canEditSales,
        string? notes,
        CancellationToken ct)
    {
        if (!isOwner && !canEditSales)
            return new(Error: PosWriteError.OwnerAuthorizationRequired, Message: "Returning a pending bill requires Senior Manager (sales.edit) or Owner permission.");

        var existing = await repository.GetDraftByIdAsync(draftId, ct);
        if (existing is null)
            return new(Error: PosWriteError.NotFound, Message: "Draft bill not found.");

        var returned = await repository.ReturnDraftAsync(draftId, actorId, actorName, notes?.Trim(), ct);
        if (returned.Error != PosWriteError.None || returned.Data is null)
            return new(Error: returned.Error, Message: returned.Message);

        var products = (await repository.ListProductsAsync(null, null, ct)).ToDictionary(p => p.ProductId);
        return new(MapDraft(returned.Data, products, isOwner || canEditSales));
    }

    public async Task<PosWriteResult<bool>> CancelDraftAsync(
        int draftId,
        int actorId,
        string actorName,
        bool isOwner,
        bool canEditSales,
        CancellationToken ct)
    {
        var existing = await repository.GetDraftByIdAsync(draftId, ct);
        if (existing is null)
            return new(Error: PosWriteError.NotFound, Message: "Draft bill not found.");

        if (!isOwner && !canEditSales && existing.CreatedBy.HasValue && existing.CreatedBy.Value != actorId)
            return new(Error: PosWriteError.OwnerAuthorizationRequired, Message: "You can only discard your own draft bills.");

        return await repository.CancelDraftAsync(draftId, actorId, actorName, ct);
    }

    private async Task<PosWriteResult<PosDraftBillRecord>> BuildDraftRecordAsync(
        int draftId,
        string draftNumber,
        int actorId,
        string actorName,
        bool isOwner,
        bool canEditSales,
        SavePosDraftBillRequest request,
        CancellationToken ct)
    {
        if (request.Items is null || request.Items.Count == 0)
            return new(Error: PosWriteError.Validation, Message: "Add at least one furniture item before saving a draft bill.");

        var draftItems = new List<PosDraftItemRecord>();
        foreach (var g in request.Items.GroupBy(i => i.ProductId))
        {
            var qty = g.Sum(x => x.Quantity);
            if (g.Key <= 0 || qty <= 0 || qty > 100)
                return new(Error: PosWriteError.Validation, Message: "Invalid draft item quantity.");
            var product = await repository.GetProductByIdAsync(g.Key, ct);
            if (product is null || !product.IsActive)
                return new(Error: PosWriteError.NotFound, Message: $"Product #{g.Key} was not found.");
            draftItems.Add(new PosDraftItemRecord(product.ProductId, product.SkuCode, product.ItemName, qty, product.RetailPrice));
        }

        var planType = (request.PlanType ?? "FULL").Trim().ToUpperInvariant() == "INSTALLMENTS" ? "INSTALLMENTS" : "FULL";
        var fullMode = (request.FullPaymentMode ?? "FULL").Trim().ToUpperInvariant();
        if (fullMode is not ("FULL" or "ADVANCE_THIRD" or "CUSTOM_ADVANCE")) fullMode = "FULL";
        var discType = (request.DiscountType ?? "PERCENT").Trim().ToUpperInvariant() == "FIXED" ? "FIXED" : "PERCENT";
        var discVal = Math.Round(Math.Max(0m, request.DiscountValue), 2, MidpointRounding.AwayFromZero);
        var payMode = PosPaymentModes.All.Contains(request.PaymentMode ?? "") ? request.PaymentMode!.Trim().ToUpperInvariant() : "CASH";

        var subtotal = draftItems.Sum(i => i.UnitPrice * i.Quantity);
        var discAmt = discType == "PERCENT" ? Math.Round(subtotal * (discVal / 100m), 2, MidpointRounding.AwayFromZero) : discVal;
        if (discAmt > subtotal || (subtotal > 0m && (discAmt / subtotal) * 100m > 50m))
            return new(Error: PosWriteError.Validation, Message: "Requested discount cannot exceed 50% of the bill subtotal.");

        var approvalType = "NONE";
        var status = "DRAFT";
        if (request.SubmitForApproval)
        {
            status = "PENDING_APPROVAL";
            approvalType = planType == "INSTALLMENTS" || string.Equals(request.ApprovalType, "INSTALLMENT", StringComparison.OrdinalIgnoreCase)
                ? "INSTALLMENT"
                : "DISCOUNT";
            if (approvalType == "DISCOUNT" && discAmt <= 0m)
                return new(Error: PosWriteError.Validation, Message: "Enter a discount amount or percentage to request approval.");
        }

        var itemsJson = JsonSerializer.Serialize(draftItems, JsonOpts);
        var instJson = request.InstallmentPayload is not null ? JsonSerializer.Serialize(request.InstallmentPayload, JsonOpts) : null;

        return new(new PosDraftBillRecord(
            DraftId: draftId,
            DraftNumber: draftNumber,
            DraftStatus: status,
            ApprovalType: approvalType,
            CustomerId: request.CustomerId,
            CustomerName: null,
            CustomerPhone: null,
            PlanType: planType,
            FullPaymentMode: fullMode,
            CustomAdvanceAmount: request.CustomAdvanceAmount,
            DiscountType: discType,
            DiscountValue: discVal,
            PaymentMode: payMode,
            ItemsJson: itemsJson,
            InstallmentJson: instJson,
            Notes: string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            CreatedBy: actorId,
            CreatedByName: actorName,
            UpdatedBy: actorId,
            UpdatedByName: actorName,
            ApprovedBy: null,
            ApprovedByName: null,
            ApprovedAt: null,
            ApprovalNotes: null,
            ConvertedInvoiceId: null,
            CreatedAt: DateTimeOffset.UtcNow,
            UpdatedAt: DateTimeOffset.UtcNow));
    }

    private static bool IsValidProofKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && SafeProofKeyRegex.IsMatch(key.Trim());

    private static bool IsValidGuaranteeKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && SafeGuaranteeKeyRegex.IsMatch(key.Trim());

    private static List<PosDraftItemRecord> DeserializeDraftItems(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<PosDraftItemRecord>>(json, JsonOpts) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static PosDraftInstallmentPayloadDto? DeserializeInstallment(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<PosDraftInstallmentPayloadDto>(json, JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    private static (decimal TotalCost, bool HasAllCosts) ComputeDraftCost(
        IReadOnlyList<PosDraftItemRecord> items,
        IReadOnlyDictionary<int, ShowroomPosProduct> products)
    {
        decimal total = 0m;
        var hasAll = items.Count > 0;
        foreach (var item in items)
        {
            if (products.TryGetValue(item.ProductId, out var p) && p.CostPrice.HasValue)
                total += Math.Round(p.CostPrice.Value * item.Quantity, 2, MidpointRounding.AwayFromZero);
            else
                hasAll = false;
        }
        return (total, hasAll);
    }

    private static bool DraftMatchesCheckout(
        PosDraftBillRecord draft,
        IReadOnlyList<PosComputedLine> lines,
        decimal subtotal,
        decimal discountAmount)
    {
        var draftItems = DeserializeDraftItems(draft.ItemsJson);
        if (draftItems.Count != lines.Count) return false;
        var draftMap = draftItems.ToDictionary(i => i.ProductId, i => i.Quantity);
        if (lines.Any(l => !draftMap.TryGetValue(l.ProductId, out var q) || q != l.Quantity)) return false;

        var approvedDiscount = draft.DiscountType == "PERCENT"
            ? Math.Round(subtotal * (draft.DiscountValue / 100m), 2, MidpointRounding.AwayFromZero)
            : Math.Round(draft.DiscountValue, 2, MidpointRounding.AwayFromZero);
        return Math.Abs(approvedDiscount - discountAmount) <= 0.05m;
    }

    public async Task<(byte[] PdfBytes, string FileName)?> GenerateInvoiceReceiptPdfAsync(int invoiceId, CancellationToken ct)
    {
        var invoice = await GetInvoiceByIdAsync(invoiceId, ct);
        if (invoice is null) return null;
        return (PosPdfDocumentGenerator.BuildPosInvoiceReceiptPdf(invoice), $"{invoice.InvoiceNumber}-receipt.pdf");
    }

    public async Task<(byte[] PdfBytes, string FileName)> GenerateTillZReportPdfAsync(DateOnly? date, CancellationToken ct)
    {
        var till = await GetTillSummaryAsync(date, ct);
        return (PosPdfDocumentGenerator.BuildTillZReportPdf(till), $"{till.ZReportNumber}.pdf");
    }

    private static PosDraftBillDto MapDraft(
        PosDraftBillRecord r,
        IReadOnlyDictionary<int, ShowroomPosProduct> products,
        bool includeCost)
    {
        var rawItems = DeserializeDraftItems(r.ItemsJson);
        var items = rawItems.Select(i => new PosDraftItemDto(
            i.ProductId, i.SkuCode, i.ItemName, i.Quantity, i.UnitPrice,
            includeCost && products.TryGetValue(i.ProductId, out var p) ? p.CostPrice : null)).ToList();
        var subtotal = items.Sum(i => i.UnitPrice * i.Quantity);
        var discAmt = r.DiscountType == "PERCENT"
            ? Math.Round(subtotal * (r.DiscountValue / 100m), 2, MidpointRounding.AwayFromZero)
            : Math.Min(subtotal, r.DiscountValue);
        var net = Math.Max(0m, subtotal - discAmt);

        decimal? totalCost = null;
        decimal? estProfit = null;
        decimal? marginPct = null;
        if (includeCost)
        {
            var (cost, hasAll) = ComputeDraftCost(rawItems, products);
            if (hasAll)
            {
                totalCost = cost;
                estProfit = Math.Round(net - cost, 2, MidpointRounding.AwayFromZero);
                marginPct = net > 0m ? Math.Round(((net - cost) / net) * 100m, 2, MidpointRounding.AwayFromZero) : 0m;
            }
        }

        return new PosDraftBillDto(
            r.DraftId,
            r.DraftNumber,
            r.DraftStatus,
            r.ApprovalType,
            r.CustomerId,
            r.CustomerName ?? "Walk-in Customer",
            r.CustomerPhone,
            r.PlanType,
            r.FullPaymentMode,
            r.CustomAdvanceAmount,
            r.DiscountType,
            r.DiscountValue,
            r.PaymentMode,
            items,
            DeserializeInstallment(r.InstallmentJson),
            subtotal,
            discAmt,
            net,
            totalCost,
            estProfit,
            marginPct,
            r.Notes,
            r.CreatedBy,
            r.CreatedByName,
            r.ApprovedBy,
            r.ApprovedByName,
            r.ApprovedAt,
            r.ApprovalNotes,
            r.CreatedAt,
            r.UpdatedAt);
    }
}
