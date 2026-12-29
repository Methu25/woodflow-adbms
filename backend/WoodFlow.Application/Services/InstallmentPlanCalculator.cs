using WoodFlow.Application.DTOs;

namespace WoodFlow.Application.Services;

/// <summary>
/// Pure, order-type-agnostic installment plan calculation engine.
/// Shared contract: Member 2 uses this for Custom Orders, and Member 1 can reuse it
/// directly for Non-Custom (Retail POS) installment agreements with the exact same rules.
/// </summary>
public static class InstallmentPlanCalculator
{
    public const string ChargeTypePercent = "PERCENT";
    public const string ChargeTypeFixed = "FIXED";
    public const string CollectionKeepInShop = "KEEP_IN_SHOP";
    public const string CollectionEarly = "EARLY_COLLECTION";

    public static readonly IReadOnlySet<int> AllowedInstallmentCounts = new HashSet<int> { 3, 6 };

    public static InstallmentPlanBreakdown Calculate(
        decimal originalAgreedPrice,
        string chargeType,
        decimal chargeValue,
        decimal minInitialPaymentPercent,
        decimal initialPaymentAmount,
        int installmentCount,
        string collectionOption,
        decimal completionDiscountPercent)
    {
        var orig = Round2(Math.Max(0m, originalAgreedPrice));
        var normalizedChargeType = NormalizeChargeType(chargeType);
        var cval = Round2(Math.Max(0m, chargeValue));
        var minPct = Math.Clamp(Round2(minInitialPaymentPercent), 50m, 100m);
        var normalizedCollection = NormalizeCollectionOption(collectionOption);
        var count = AllowedInstallmentCounts.Contains(installmentCount) ? installmentCount : 3;

        var additionalCharge = normalizedChargeType == ChargeTypeFixed
            ? cval
            : Round2(orig * cval / 100m);

        var finalTotal = Round2(orig + additionalCharge);
        var minInitial = Round2(finalTotal * minPct / 100m);
        var initial = Round2(Math.Max(0m, initialPaymentAmount));
        var remaining = Round2(Math.Max(0m, finalTotal - initial));

        var effectiveDiscountPct = normalizedCollection == CollectionKeepInShop
            ? Math.Clamp(Round2(completionDiscountPercent), 0m, 50m)
            : 0m;
        var eligibleDiscount = Round2(finalTotal * effectiveDiscountPct / 100m);

        var scheduleAmounts = SplitInstallments(remaining, count);

        return new InstallmentPlanBreakdown(
            OriginalAgreedPrice: orig,
            ChargeType: normalizedChargeType,
            ChargeValue: cval,
            AdditionalChargeAmount: additionalCharge,
            FinalInstallmentTotal: finalTotal,
            MinInitialPaymentPercent: minPct,
            MinInitialPaymentAmount: minInitial,
            InitialPaymentAmount: initial,
            RemainingAfterInitial: remaining,
            InstallmentCount: count,
            CollectionOption: normalizedCollection,
            CompletionDiscountPercent: effectiveDiscountPct,
            EligibleCompletionDiscountAmount: eligibleDiscount,
            ScheduledInstallmentAmounts: scheduleAmounts);
    }

    public static (decimal EligibleDiscount, decimal FinalDueAfterDiscount) CalculateFinalSettlement(
        decimal remainingBalance,
        string collectionOption,
        decimal completionDiscountAmount,
        bool completionDiscountAlreadyApplied)
    {
        var rem = Round2(Math.Max(0m, remainingBalance));
        if (rem <= 0m) return (0m, 0m);

        var eligible = NormalizeCollectionOption(collectionOption) == CollectionKeepInShop
                       && !completionDiscountAlreadyApplied
                       && completionDiscountAmount > 0m
            ? Math.Min(rem, Round2(completionDiscountAmount))
            : 0m;

        var finalDue = Round2(Math.Max(0m, rem - eligible));
        return (eligible, finalDue);
    }

    public static string? ValidateCustomDueDates(IReadOnlyList<DateOnly>? dueDates, int expectedCount)
    {
        if (dueDates is null || dueDates.Count != expectedCount)
            return $"Exactly {expectedCount} custom installment due dates are required.";

        for (var i = 0; i < dueDates.Count; i++)
        {
            if (dueDates[i] == default)
                return "All installment due dates must be valid dates.";
            if (i > 0 && dueDates[i] <= dueDates[i - 1])
                return "Installment due dates must be in strictly ascending order.";
        }

        return null;
    }

    public static IReadOnlyList<decimal> SplitInstallments(decimal remainingBalance, int count)
    {
        var rem = Round2(Math.Max(0m, remainingBalance));
        if (count <= 0) return Array.Empty<decimal>();
        if (rem <= 0m) return Enumerable.Repeat(0m, count).ToArray();

        var baseAmount = Math.Truncate((rem / count) * 100m) / 100m;
        var list = new decimal[count];
        var allocated = 0m;
        for (var i = 0; i < count; i++)
        {
            if (i < count - 1)
            {
                list[i] = baseAmount;
                allocated += baseAmount;
            }
            else
            {
                list[i] = Round2(rem - allocated);
            }
        }

        return list;
    }

    public static string NormalizeChargeType(string? value) =>
        string.Equals(value?.Trim(), ChargeTypeFixed, StringComparison.OrdinalIgnoreCase)
            ? ChargeTypeFixed
            : ChargeTypePercent;

    public static string NormalizeCollectionOption(string? value) =>
        string.Equals(value?.Trim(), CollectionEarly, StringComparison.OrdinalIgnoreCase)
            ? CollectionEarly
            : CollectionKeepInShop;

    public static string ComputeScheduleDisplayStatus(string itemStatus, DateOnly dueDate, DateOnly today)
    {
        if (string.Equals(itemStatus, "PAID", StringComparison.OrdinalIgnoreCase))
            return "PAID";
        if (dueDate < today)
            return string.Equals(itemStatus, "PARTIAL", StringComparison.OrdinalIgnoreCase)
                ? "OVERDUE_PARTIAL"
                : "OVERDUE";
        if (string.Equals(itemStatus, "PARTIAL", StringComparison.OrdinalIgnoreCase))
            return "PARTIALLY_PAID";
        return dueDate == today ? "DUE" : "UPCOMING";
    }

    public static PaymentAllocationPreviewDto PreviewPaymentAllocation(
        decimal amountPaid,
        decimal remainingBalance,
        string collectionOption,
        decimal completionDiscountAmount,
        bool completionDiscountAlreadyApplied,
        IReadOnlyList<InstallmentScheduleItemDto> schedule,
        DateOnly today)
    {
        var amount = Round2(Math.Max(0m, amountPaid));
        var rem = Round2(Math.Max(0m, remainingBalance));
        var (eligibleDiscount, finalDue) = CalculateFinalSettlement(
            rem, collectionOption, completionDiscountAmount, completionDiscountAlreadyApplied);

        var isFinal = amount > 0m && amount == finalDue;
        var appliedDiscount = isFinal ? eligibleDiscount : 0m;
        var newRem = isFinal ? 0m : Round2(Math.Max(0m, rem - amount));

        var toAllocate = amount;
        var discToAllocate = appliedDiscount;
        var steps = new List<PaymentAllocationStepDto>();

        foreach (var item in schedule.OrderBy(s => s.InstallmentNumber))
        {
            if (string.Equals(item.ItemStatus, "PAID", StringComparison.OrdinalIgnoreCase))
                continue;
            if (toAllocate <= 0m && discToAllocate <= 0m)
                break;

            var itemRem = Round2(Math.Max(0m, item.ScheduledAmount - item.PaidAmount - item.DiscountAppliedAmount));
            if (itemRem <= 0m) continue;

            var applyCash = Math.Min(itemRem, toAllocate);
            toAllocate = Round2(toAllocate - applyCash);
            itemRem = Round2(itemRem - applyCash);

            var applyDisc = 0m;
            if (itemRem > 0m && discToAllocate > 0m)
            {
                applyDisc = Math.Min(itemRem, discToAllocate);
                discToAllocate = Round2(discToAllocate - applyDisc);
                itemRem = Round2(itemRem - applyDisc);
            }

            var rawStatus = itemRem <= 0m ? "PAID" : "PARTIAL";
            steps.Add(new PaymentAllocationStepDto(
                InstallmentNumber: item.InstallmentNumber,
                DueDate: item.DueDate,
                ScheduledAmount: item.ScheduledAmount,
                PreviouslyPaid: item.PaidAmount,
                AppliedAmount: applyCash,
                DiscountApplied: applyDisc,
                RemainingAfter: itemRem,
                ResultingStatus: ComputeScheduleDisplayStatus(rawStatus, item.DueDate, today)));
        }

        return new PaymentAllocationPreviewDto(
            AmountPaid: amount,
            CompletionDiscountApplied: appliedDiscount,
            CurrentRemainingBalance: rem,
            NewRemainingBalance: newRem,
            WillCompleteAgreement: isFinal,
            Allocations: steps);
    }

    private static decimal Round2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
