using System;
using System.Collections.Generic;

namespace WoodFlow.Domain;

public static class TrackingOrderTypes
{
    public const string Custom = "CUSTOM";
}

public static class TrackingStages
{
    // Member 3 active stages (Custom Orders — Stages 1 & 2)
    public const string AwaitingRawFurniture = "AWAITING_RAW_FURNITURE";
    public const string Carpentry = "CARPENTRY";

    // Handed over to Member 4 (Finishing, QC & Delivery — read-only in Member 3)
    public const string SprayFinishing = "SPRAY_FINISHING";
    public const string ReadyForDelivery = "READY_FOR_DELIVERY";
    public const string Delivered = "DELIVERED";
    public const string Cancelled = "CANCELLED";

    public static readonly IReadOnlyList<string> Member3ActiveStages =
    [
        AwaitingRawFurniture,
        Carpentry
    ];

    public static bool IsMember3ActiveStage(string stage) =>
        stage is AwaitingRawFurniture or Carpentry;

    public static bool IsHandedOverOrHistoryStage(string stage) =>
        stage is SprayFinishing or ReadyForDelivery or Delivered or Cancelled;

    /// <summary>
    /// Member 3 only transitions Custom Orders through Stages 1 & 2 and hands over to Member 4 (Finishing).
    /// </summary>
    public static IReadOnlyList<string> GetAllowedNextStages(string currentStage) => currentStage switch
    {
        AwaitingRawFurniture => [Carpentry],
        Carpentry => [SprayFinishing], // Handover to Member 4 (Finishing)
        _ => []
    };

    public static string GetDefaultLocation(string stage) => stage switch
    {
        AwaitingRawFurniture => TrackingLocations.Supplier,
        Carpentry or SprayFinishing => TrackingLocations.Workshop,
        ReadyForDelivery => TrackingLocations.Showroom,
        Delivered => TrackingLocations.Delivered,
        _ => TrackingLocations.Workshop
    };

    /// <summary>
    /// Maps Member 3 custom tracking stages to production_jobs.current_stage.
    /// Handover from Carpentry moves the job to CUSHIONING_UPHOLSTERY (Stage 3, Member 4).
    /// </summary>
    public static string? MapToProductionJobStage(string customTrackingStage) => customTrackingStage switch
    {
        AwaitingRawFurniture => "DESIGN_APPROVAL",
        Carpentry => "TIMBER_CUTTING_FRAMEWORK",
        SprayFinishing => "CUSHIONING_UPHOLSTERY",
        _ => null
    };

    public static string? MapToCustomOrderStatus(string customTrackingStage) => customTrackingStage switch
    {
        AwaitingRawFurniture => "CONFIRMED",
        Carpentry or SprayFinishing => "IN_PRODUCTION",
        Cancelled => "CANCELLED",
        _ => null
    };
}

public static class TrackingLocations
{
    public const string Supplier = "SUPPLIER";
    public const string Workshop = "WORKSHOP";
    public const string Showroom = "SHOWROOM";
    public const string Delivered = "DELIVERED";
}

public sealed record CancellationCalculation(
    bool IsEligible,
    int DaysElapsed,
    bool WithinSevenDays,
    decimal AdvanceAmount,
    decimal DeductionAmount,
    decimal RefundAmount,
    string PolicySummary
);

public static class TrackingCancellationPolicy
{
    public const int RefundWindowDays = 7;
    public const decimal DeductionRate = 0.05m;

    public static bool IsOrderEligible(string currentStage) =>
        TrackingStages.IsMember3ActiveStage(currentStage);

    public static CancellationCalculation Evaluate(
        string currentStage,
        DateTimeOffset orderDate,
        decimal advancePaid,
        DateTimeOffset nowUtc)
    {
        var daysElapsed = Math.Max(0, (int)Math.Floor((nowUtc - orderDate).TotalDays));
        var eligible = IsOrderEligible(currentStage);

        if (!eligible)
        {
            return new CancellationCalculation(
                false,
                daysElapsed,
                daysElapsed <= RefundWindowDays,
                advancePaid,
                0m,
                0m,
                "Only active Custom Orders in Member 3 stages (Awaiting Raw Furniture / Carpentry) can be cancelled here.");
        }

        if (daysElapsed <= RefundWindowDays)
        {
            var deduction = Math.Round(advancePaid * DeductionRate, 2, MidpointRounding.AwayFromZero);
            var refund = Math.Max(0m, advancePaid - deduction);
            return new CancellationCalculation(
                true,
                daysElapsed,
                true,
                advancePaid,
                deduction,
                refund,
                $"Within {RefundWindowDays} days of order date: 5% advance deduction (Rs. {deduction:N2}), refund Rs. {refund:N2}.");
        }

        return new CancellationCalculation(
            true,
            daysElapsed,
            false,
            advancePaid,
            advancePaid,
            0m,
            $"After {RefundWindowDays} days from order date: advance is non-refundable (Rs. 0.00 refund).");
    }
}
