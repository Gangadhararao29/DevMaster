namespace DevMaster.Core.Models;

public sealed record ProfileToolRule(
    string ToolId,
    bool Required,
    string CompatibleRange,
    string RecommendedVersion,
    string? ValidationRule = null);

public sealed record DevelopmentProfile(
    string Id,
    string Name,
    string Description,
    bool IsBuiltIn,
    IReadOnlyList<ProfileToolRule> Rules);

public sealed record ProfileCheckItem(
    ProfileToolRule Rule,
    string DisplayName,
    DetectionStatus ToolStatus,
    string? InstalledVersion,
    string Status,
    bool MeetsRecommended,
    string Summary);

public sealed record ProfileValidationReport(
    DevelopmentProfile Profile,
    string CheckedAt,
    bool Ready,
    int RequiredSatisfied,
    int RequiredTotal,
    int OptionalSatisfied,
    int OptionalTotal,
    IReadOnlyList<ProfileCheckItem> Checks);
