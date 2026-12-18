using System.Text.Json.Serialization;

namespace DevMaster.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PlanActionStatus
{
    PendingApproval,
    Running,
    Verified,
    Failed,
    Cancelled,
    InvestigationRequired
}

public sealed record PlanCommand(
    string Runner,
    string Executable,
    IReadOnlyList<string> Args);

public sealed class PlanAction
{
    public required string ActionId { get; init; }
    public required string ToolId { get; init; }
    public required string DisplayName { get; init; }
    public required string ActionKind { get; init; }
    public required string WinGetPackageId { get; init; }
    public required string TargetVersion { get; init; }
    public required string InstallSource { get; init; }
    public bool RequiresAdmin { get; init; }
    public IReadOnlyList<string> ExpectedChanges { get; init; } = [];
    public required string VerificationProcedure { get; init; }
    public required string TargetDescription { get; init; }
    public required string Reason { get; init; }
    public required PlanCommand Command { get; init; }
    public PlanActionStatus Status { get; set; } = PlanActionStatus.PendingApproval;
    public List<string> Logs { get; set; } = [];
}

public sealed record RemediationPlan(
    string PlanId,
    string ProjectPath,
    string CreatedAt,
    string ExpiresAt,
    List<PlanAction> Actions);

public sealed record PackageAvailabilityResult(
    string PackageId,
    bool Available,
    string Source,
    string? LatestVersion,
    string Message);
