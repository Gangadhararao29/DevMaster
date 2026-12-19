using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;

namespace DevMaster.Core.Validation;

/// <summary>
/// Built-in extensible catalogue merging Dev Doctor runtime tools and DevCompass launch tools.
/// </summary>
public sealed class ToolCatalogue : IToolCatalogue
{
    public static IReadOnlyList<ToolDefinition> BuiltInTools { get; } =
    [
        new ToolDefinition
        {
            Id = "dotnet",
            DisplayName = ".NET SDK",
            Category = "SDK",
            Executables = ["dotnet.exe"],
            VersionArgs = ["--info"],
            ParsePattern = @"(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)",
            KnownInstallLocations = [@"{ProgramFiles}\dotnet\dotnet.exe"],
            WinGetPackageId = "Microsoft.DotNet.SDK.10",
            DetectorKind = DetectorKind.DotNet,
            InstallStrategy = InstallStrategy.WinGet,
            InstallArgs = ["install", "--id", "Microsoft.DotNet.SDK.10", "--exact", "--silent", "--accept-source-agreements", "--accept-package-agreements"]
        },
        new ToolDefinition
        {
            Id = "node",
            DisplayName = "Node.js",
            Category = "Runtime",
            Executables = ["node.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"v?(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{ProgramFiles}\nodejs\node.exe", @"{AppData}\nvm", @"{LocalAppData}\fnm_multishells"],
            WinGetPackageId = "OpenJS.NodeJS.LTS",
            DetectorKind = DetectorKind.NodeJs,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "npm",
            DisplayName = "npm CLI",
            Category = "Package Manager",
            Executables = ["npm.cmd", "npm.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{ProgramFiles}\nodejs\npm.cmd"],
            WinGetPackageId = "OpenJS.NodeJS.LTS",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.NpmGlobal
        },
        new ToolDefinition
        {
            Id = "pnpm",
            DisplayName = "pnpm",
            Category = "Package Manager",
            Executables = ["pnpm.cmd", "pnpm.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{LocalAppData}\pnpm\pnpm.exe"],
            WinGetPackageId = "pnpm.pnpm",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "yarn",
            DisplayName = "Yarn",
            Category = "Package Manager",
            Executables = ["yarn.cmd", "yarn.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{AppData}\npm\yarn.cmd"],
            WinGetPackageId = "Yarn.Yarn",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.NpmGlobal
        },
        new ToolDefinition
        {
            Id = "angular-cli",
            DisplayName = "Angular CLI",
            Category = "CLI",
            Executables = ["ng.cmd"],
            VersionArgs = ["version"],
            ParsePattern = @"Angular CLI:\s*(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{AppData}\npm\ng.cmd", @"{ProgramFiles}\nodejs\ng.cmd"],
            WinGetPackageId = string.Empty,
            NpmPackageName = "@angular/cli",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.NpmGlobal
        },
        new ToolDefinition
        {
            Id = "git",
            DisplayName = "Git",
            Category = "VCS",
            Executables = ["git.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"git version (\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{ProgramFiles}\Git\cmd\git.exe", @"{ProgramFilesX86}\Git\cmd\git.exe"],
            WinGetPackageId = "Git.Git",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "python",
            DisplayName = "Python",
            Category = "Runtime",
            Executables = ["python.exe", "python3.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"Python (\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{LocalAppData}\Programs\Python", @"{ProgramFiles}\Python*"],
            WinGetPackageId = "Python.Python.3.13",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet,
            StoreAliasErrorPattern = "Microsoft Store"
        },
        new ToolDefinition
        {
            Id = "docker",
            DisplayName = "Docker CLI",
            Category = "Containers",
            Executables = ["docker.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"Docker version (\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{ProgramFiles}\Docker\Docker\resources\bin\docker.exe"],
            WinGetPackageId = "Docker.DockerDesktop",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "vscode",
            DisplayName = "Visual Studio Code",
            Category = "IDE",
            Executables = ["Code.exe", "code.cmd"],
            VersionArgs = ["--version"],
            ParsePattern = @"^(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{LocalAppData}\Programs\Microsoft VS Code\Code.exe", @"{ProgramFiles}\Microsoft VS Code\Code.exe"],
            WinGetPackageId = "Microsoft.VisualStudioCode",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "vs",
            DisplayName = "Visual Studio",
            Category = "IDE",
            Executables = ["devenv.exe"],
            VersionArgs = [],
            ParsePattern = @"(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{ProgramFiles}\Microsoft Visual Studio\2022\Community\Common7\IDE\devenv.exe"],
            WinGetPackageId = "Microsoft.VisualStudio.2022.Community",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "ssms",
            DisplayName = "SQL Server Management Studio",
            Category = "Database",
            Executables = ["Ssms.exe"],
            VersionArgs = [],
            ParsePattern = @"(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{ProgramFilesX86}\Microsoft SQL Server Management Studio 20\Common7\IDE\Ssms.exe"],
            WinGetPackageId = "Microsoft.SQLServerManagementStudio",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "az",
            DisplayName = "Azure CLI",
            Category = "Cloud",
            Executables = ["az.cmd", "az.exe"],
            VersionArgs = ["version", "--output", "tsv"],
            ParsePattern = @"(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{ProgramFiles}\Microsoft SDKs\Azure\CLI2\wbin\az.cmd", @"{ProgramFilesX86}\Microsoft SDKs\Azure\CLI2\wbin\az.cmd"],
            WinGetPackageId = "Microsoft.AzureCLI",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "gh",
            DisplayName = "GitHub CLI",
            Category = "CLI",
            Executables = ["gh.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"gh version (\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{ProgramFiles}\GitHub CLI\gh.exe"],
            WinGetPackageId = "GitHub.cli",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "kubectl",
            DisplayName = "Kubernetes CLI (kubectl)",
            Category = "Containers",
            Executables = ["kubectl.exe"],
            VersionArgs = ["version", "--client"],
            ParsePattern = @"v?(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{UserProfile}\.kube\kubectl.exe"],
            WinGetPackageId = "Kubernetes.kubectl",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "helm",
            DisplayName = "Helm",
            Category = "Containers",
            Executables = ["helm.exe"],
            VersionArgs = ["version", "--short"],
            ParsePattern = @"v?(\d+\.\d+\.\d+)",
            KnownInstallLocations = [],
            WinGetPackageId = "Helm.Helm",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "terraform",
            DisplayName = "Terraform",
            Category = "Cloud",
            Executables = ["terraform.exe"],
            VersionArgs = ["version"],
            ParsePattern = @"Terraform v(\d+\.\d+\.\d+)",
            KnownInstallLocations = [],
            WinGetPackageId = "Hashicorp.Terraform",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "java",
            DisplayName = "Java JDK",
            Category = "Runtime",
            Executables = ["java.exe"],
            VersionArgs = ["-version"],
            ParsePattern = @"(\d+\.\d+\.\d+|\d+)",
            KnownInstallLocations = [@"{ProgramFiles}\Eclipse Adoptium", @"{ProgramFiles}\Java"],
            WinGetPackageId = "EclipseAdoptium.Temurin.21.JDK",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "gradle",
            DisplayName = "Gradle",
            Category = "Build Tool",
            Executables = ["gradle.bat", "gradle.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"Gradle (\d+\.\d+(?:\.\d+)?)",
            KnownInstallLocations = [],
            WinGetPackageId = "Gradle.Gradle",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "pwsh",
            DisplayName = "PowerShell 7",
            Category = "Shell",
            Executables = ["pwsh.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"PowerShell (\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{ProgramFiles}\PowerShell\7\pwsh.exe"],
            WinGetPackageId = "Microsoft.PowerShell",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.WinGet
        },
        new ToolDefinition
        {
            Id = "winget",
            DisplayName = "WinGet CLI",
            Category = "Package Manager",
            Executables = ["winget.exe"],
            VersionArgs = ["--version"],
            ParsePattern = @"v?(\d+\.\d+\.\d+)",
            KnownInstallLocations = [@"{LocalAppData}\Microsoft\WindowsApps\winget.exe"],
            WinGetPackageId = "Microsoft.AppInstaller",
            DetectorKind = DetectorKind.Generic,
            InstallStrategy = InstallStrategy.Manual
        }
    ];

    public IReadOnlyList<ToolDefinition> GetAllTools() => BuiltInTools;

    public ToolDefinition? FindById(string toolId) =>
        BuiltInTools.FirstOrDefault(t => t.Id.Equals(toolId, StringComparison.OrdinalIgnoreCase));
}
