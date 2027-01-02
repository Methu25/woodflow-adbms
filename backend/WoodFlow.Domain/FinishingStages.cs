namespace WoodFlow.Domain;

public static class FinishingStages
{
    public const string DesignApproval = "DESIGN_APPROVAL";
    public const string TimberCuttingFramework = "TIMBER_CUTTING_FRAMEWORK";
    public const string CushioningUpholstery = "CUSHIONING_UPHOLSTERY";
    public const string SandingSprayPolishing = "SANDING_SPRAY_POLISHING";
    public const string QualityInspection = "QUALITY_INSPECTION";
    public const string Delivery = "DELIVERY";

    public static readonly IReadOnlySet<string> TargetStages = new HashSet<string>(StringComparer.Ordinal)
    {
        CushioningUpholstery,
        SandingSprayPolishing,
        QualityInspection,
        Delivery
    };

    public static readonly IReadOnlySet<string> ReworkStages = new HashSet<string>(StringComparer.Ordinal)
    {
        CushioningUpholstery,
        SandingSprayPolishing
    };

    public static readonly IReadOnlySet<string> Statuses = new HashSet<string>(StringComparer.Ordinal)
    {
        "IN_PROGRESS",
        "PASSED",
        "FAILED",
        "REWORK"
    };

    public static bool IsValidTargetStage(string stage) => TargetStages.Contains(stage);

    public static bool IsValidStatus(string status) => Statuses.Contains(status);

    public static bool IsValidReworkStage(string stage) => ReworkStages.Contains(stage);

    public static bool IsValidForwardTransition(string currentStage, string targetStage) =>
        (currentStage, targetStage) switch
        {
            (TimberCuttingFramework, CushioningUpholstery) => true,
            (CushioningUpholstery, SandingSprayPolishing) => true,
            (SandingSprayPolishing, QualityInspection) => true,
            (QualityInspection, Delivery) => true,
            _ when currentStage == targetStage && TargetStages.Contains(targetStage) => true,
            _ => false
        };
}
