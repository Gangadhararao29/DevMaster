using DevMaster.Core.Models;

namespace DevMaster.Core.Validation;

/// <summary>
/// Preserves the 5 built-in Dev Doctor profiles and evaluates custom/built-in profiles
/// against current tool detections.
/// </summary>
public static class BuiltInDevelopmentProfiles
{
    public static IReadOnlyList<DevelopmentProfile> All { get; } =
    [
        new DevelopmentProfile(
            Id: "dotnet-developer",
            Name: ".NET Developer",
            Description: "Workstation baseline for C#, ASP.NET Core, Worker Services, WPF, and EF Core development.",
            IsBuiltIn: true,
            Rules:
            [
                new ProfileToolRule("dotnet", true, ">=8.0.0", "10.0.100"),
                new ProfileToolRule("git", true, ">=2.40.0", "2.47.0"),
                new ProfileToolRule("vs", false, ">=17.0.0", "17.12.0"),
                new ProfileToolRule("vscode", false, ">=1.90.0", "1.96.0"),
                new ProfileToolRule("docker", false, ">=24.0.0", "27.0.0")
            ]),
        new DevelopmentProfile(
            Id: "angular-developer",
            Name: "Angular Developer",
            Description: "Frontend TypeScript / Angular toolchain with LTS Node.js, npm/pnpm, Git, and VS Code.",
            IsBuiltIn: true,
            Rules:
            [
                new ProfileToolRule("node", true, ">=20.0.0", "22.12.0"),
                new ProfileToolRule("npm", true, ">=10.0.0", "10.9.0"),
                new ProfileToolRule("angular-cli", true, ">=17.0.0", "19.0.0"),
                new ProfileToolRule("git", true, ">=2.40.0", "2.47.0"),
                new ProfileToolRule("vscode", false, ">=1.90.0", "1.96.0"),
                new ProfileToolRule("pnpm", false, ">=9.0.0", "9.15.0")
            ]),
        new DevelopmentProfile(
            Id: "full-stack-developer",
            Name: "Full Stack Developer",
            Description: "Combined .NET + Node.js/TypeScript full-stack environment with containers and SQL tools.",
            IsBuiltIn: true,
            Rules:
            [
                new ProfileToolRule("dotnet", true, ">=8.0.0", "10.0.100"),
                new ProfileToolRule("node", true, ">=20.0.0", "22.12.0"),
                new ProfileToolRule("npm", true, ">=10.0.0", "10.9.0"),
                new ProfileToolRule("angular-cli", true, ">=17.0.0", "19.0.0"),
                new ProfileToolRule("git", true, ">=2.40.0", "2.47.0"),
                new ProfileToolRule("docker", false, ">=24.0.0", "27.0.0"),
                new ProfileToolRule("vscode", false, ">=1.90.0", "1.96.0"),
                new ProfileToolRule("ssms", false, "*", "20.0.0")
            ]),
        new DevelopmentProfile(
            Id: "devops-developer",
            Name: "DevOps Developer",
            Description: "Infrastructure-as-code, cloud CLIs, Kubernetes, containers, and PowerShell automation.",
            IsBuiltIn: true,
            Rules:
            [
                new ProfileToolRule("git", true, ">=2.40.0", "2.47.0"),
                new ProfileToolRule("docker", true, ">=24.0.0", "27.0.0"),
                new ProfileToolRule("az", true, ">=2.50.0", "2.67.0"),
                new ProfileToolRule("kubectl", false, ">=1.28.0", "1.31.0"),
                new ProfileToolRule("helm", false, ">=3.14.0", "3.16.0"),
                new ProfileToolRule("terraform", false, ">=1.6.0", "1.9.0"),
                new ProfileToolRule("pwsh", false, ">=7.4.0", "7.4.6"),
                new ProfileToolRule("gh", false, ">=2.40.0", "2.63.0")
            ]),
        new DevelopmentProfile(
            Id: "python-developer",
            Name: "Python Developer",
            Description: "Python runtime, Git, VS Code, and optional container tooling for scripts, APIs, and ML.",
            IsBuiltIn: true,
            Rules:
            [
                new ProfileToolRule("python", true, ">=3.11.0", "3.13.0"),
                new ProfileToolRule("git", true, ">=2.40.0", "2.47.0"),
                new ProfileToolRule("vscode", false, ">=1.90.0", "1.96.0"),
                new ProfileToolRule("docker", false, ">=24.0.0", "27.0.0")
            ])
    ];

    public static ProfileValidationReport Evaluate(
        DevelopmentProfile profile,
        IReadOnlyList<DetectionResult> detections)
    {
        var checks = new List<ProfileCheckItem>();
        var requiredSatisfied = 0;
        var requiredTotal = 0;
        var optionalSatisfied = 0;
        var optionalTotal = 0;

        foreach (var rule in profile.Rules)
        {
            if (rule.Required) requiredTotal++;
            else optionalTotal++;

            var detection = detections.FirstOrDefault(d => d.ToolId.Equals(rule.ToolId, StringComparison.OrdinalIgnoreCase));
            if (detection is null || detection.Status == DetectionStatus.Missing)
            {
                checks.Add(new ProfileCheckItem(
                    Rule: rule,
                    DisplayName: detection?.DisplayName ?? rule.ToolId,
                    ToolStatus: detection?.Status ?? DetectionStatus.Missing,
                    InstalledVersion: null,
                    Status: "missing",
                    MeetsRecommended: false,
                    Summary: $"{rule.ToolId} is not installed (requires {rule.CompatibleRange})."));
                continue;
            }

            if (detection.Status == DetectionStatus.Unhealthy || detection.Status == DetectionStatus.Unknown)
            {
                checks.Add(new ProfileCheckItem(
                    Rule: rule,
                    DisplayName: detection.DisplayName,
                    ToolStatus: detection.Status,
                    InstalledVersion: detection.ActiveVersion,
                    Status: "mismatch",
                    MeetsRecommended: false,
                    Summary: detection.Warnings.FirstOrDefault() ?? $"{detection.DisplayName} health could not be verified."));
                continue;
            }

            var candidateVersions = detection.Versions.Count > 0
                ? detection.Versions.Select(v => v.Version).ToList()
                : (!string.IsNullOrWhiteSpace(detection.ActiveVersion) ? [detection.ActiveVersion!] : []);

            var matching = candidateVersions.FirstOrDefault(v => SemverMatcher.SatisfiesRange(v, rule.CompatibleRange));
            if (matching is not null)
            {
                if (rule.Required) requiredSatisfied++;
                else optionalSatisfied++;

                var recParsed = SemverMatcher.ParseSemver(rule.RecommendedVersion);
                var matchParsed = SemverMatcher.ParseSemver(matching);
                var meetsRecommended = recParsed is null || (matchParsed is not null && matchParsed.CompareTo(recParsed) >= 0);

                checks.Add(new ProfileCheckItem(
                    Rule: rule,
                    DisplayName: detection.DisplayName,
                    ToolStatus: detection.Status,
                    InstalledVersion: matching,
                    Status: "satisfied",
                    MeetsRecommended: meetsRecommended,
                    Summary: meetsRecommended
                        ? $"Satisfied ({matching}; recommended {rule.RecommendedVersion})."
                        : $"Compatible ({matching}), update to {rule.RecommendedVersion} recommended."));
            }
            else
            {
                checks.Add(new ProfileCheckItem(
                    Rule: rule,
                    DisplayName: detection.DisplayName,
                    ToolStatus: detection.Status,
                    InstalledVersion: detection.ActiveVersion,
                    Status: "mismatch",
                    MeetsRecommended: false,
                    Summary: $"Installed {detection.ActiveVersion ?? "unknown"}, requires {rule.CompatibleRange}."));
            }
        }

        return new ProfileValidationReport(
            Profile: profile,
            CheckedAt: DateTimeOffset.UtcNow.ToString("O"),
            Ready: requiredSatisfied == requiredTotal,
            RequiredSatisfied: requiredSatisfied,
            RequiredTotal: requiredTotal,
            OptionalSatisfied: optionalSatisfied,
            OptionalTotal: optionalTotal,
            Checks: checks);
    }
}
