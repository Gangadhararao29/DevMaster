using DevCompass.App.Features.Launch;
using DevCompass.App.Features.Storage;

namespace DevCompass.App.Features.Discovery;

public sealed record MasterFolderScanRequest(
    string MasterFolderPath,
    string? AppName = null,
    bool CreateApplication = false,
    int? ExpectedRevision = null);

public sealed record ProjectRootDiscoveryRequest(
    string RootPath,
    string? AppName = null,
    bool CreateApplication = false,
    bool IncludeFolders = true,
    int? ExpectedRevision = null);

public static class DiscoveryEndpoints
{
    public static void MapDiscoveryEndpoints(this WebApplication app)
    {
        app.MapGet("/api/repositories/{id}/readme", async (
            string id,
            string? path,
            StorageService storage,
            RepositoryReadmeService readmeService,
            CancellationToken ct) =>
        {
            var configResult = await storage.GetConfigAsync(ct).ConfigureAwait(false);
            if (configResult.IsCorrupt || configResult.Config is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Configuration is corrupt",
                    detail: "Restore config.json from backup before reading repository documentation.");
            }

            var match = configResult.Config.Applications
                .SelectMany(a => a.Repositories.Select(r => (App: a, Repo: r)))
                .FirstOrDefault(x => string.Equals(x.Repo.Id, id, StringComparison.OrdinalIgnoreCase));

            if (match.Repo is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Repository not found",
                    detail: $"Repository '{id}' was not found.");
            }

            var state = await storage.GetStateAsync(ct).ConfigureAwait(false);
            try
            {
                var readme = await readmeService.GetReadmeAsync(match.App, match.Repo, state, path, ct).ConfigureAwait(false);
                return Results.Ok(readme);
            }
            catch (ReadmeAccessException ex)
            {
                return Results.Problem(
                    statusCode: ex.StatusCode,
                    title: ex.Title,
                    detail: ex.Message);
            }
        });

        app.MapGet("/api/repositories/{id}/readme-asset", async (
            string id,
            string? path,
            StorageService storage,
            RepositoryReadmeService readmeService,
            CancellationToken ct) =>
        {
            var configResult = await storage.GetConfigAsync(ct).ConfigureAwait(false);
            if (configResult.IsCorrupt || configResult.Config is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Configuration is corrupt",
                    detail: "Restore config.json from backup before loading repository assets.");
            }

            var match = configResult.Config.Applications
                .SelectMany(a => a.Repositories.Select(r => (App: a, Repo: r)))
                .FirstOrDefault(x => string.Equals(x.Repo.Id, id, StringComparison.OrdinalIgnoreCase));

            if (match.Repo is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Repository not found",
                    detail: $"Repository '{id}' was not found.");
            }

            var state = await storage.GetStateAsync(ct).ConfigureAwait(false);
            try
            {
                var asset = await readmeService.GetRelativeAssetAsync(match.App, match.Repo, state, path, ct).ConfigureAwait(false);
                return Results.File(asset.Bytes, asset.ContentType);
            }
            catch (ReadmeAccessException ex)
            {
                return Results.Problem(
                    statusCode: ex.StatusCode,
                    title: ex.Title,
                    detail: ex.Message);
            }
        });

        app.MapPost("/api/repositories/{id}/scan", async (
            string id,
            StorageService storage,
            ProjectDiscoveryService discovery,
            CancellationToken ct) =>
        {
            var configResult = await storage.GetConfigAsync(ct).ConfigureAwait(false);
            if (configResult.IsCorrupt || configResult.Config is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Configuration is corrupt",
                    detail: "Restore config.json from backup before scanning repositories.");
            }

            var match = configResult.Config.Applications
                .SelectMany(a => a.Repositories.Select(r => (App: a, Repo: r)))
                .FirstOrDefault(x => string.Equals(x.Repo.Id, id, StringComparison.OrdinalIgnoreCase));

            if (match.Repo is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Repository not found",
                    detail: $"Repository '{id}' was not found.");
            }

            var state = await storage.GetStateAsync(ct).ConfigureAwait(false);
            string effectivePath;
            try
            {
                effectivePath = LaunchService.ResolveRepositoryPath(match.App, match.Repo, state);
            }
            catch (ActionValidationException ex)
            {
                return Results.Problem(
                    statusCode: ex.StatusCode,
                    title: "Invalid repository path",
                    detail: ex.Message);
            }

            if (string.IsNullOrWhiteSpace(effectivePath) || !Directory.Exists(effectivePath))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Repository folder missing",
                    detail: string.IsNullOrWhiteSpace(effectivePath)
                        ? $"Repository '{match.Repo.Name}' has no local folder configured."
                        : $"Repository folder does not exist: '{effectivePath}'.");
            }

            var scan = await discovery.ScanDirectoryAsync(effectivePath, state, ct).ConfigureAwait(false);
            return Results.Ok(scan);
        });

        app.MapPost("/api/applications/{id}/rediscover", async (
            string id,
            StorageService storage,
            ProjectDiscoveryService discovery,
            CancellationToken ct) =>
        {
            var configResult = await storage.GetConfigAsync(ct).ConfigureAwait(false);
            if (configResult.IsCorrupt || configResult.Config is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Configuration is corrupt",
                    detail: "Restore config.json before rediscovering repositories.");
            }

            var project = configResult.Config.Applications.FirstOrDefault(a =>
                string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

            if (project is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Project not found",
                    detail: $"Project '{id}' was not found.");
            }

            if (string.IsNullOrWhiteSpace(project.RootPath))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Project root folder not configured",
                    detail: $"Set a root folder for '{project.Name}' before rediscovering repositories.");
            }

            try
            {
                var result = await discovery.DiscoverProjectAsync(project.RootPath, ct).ConfigureAwait(false);
                return Results.Ok(result);
            }
            catch (DirectoryNotFoundException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Project root folder not found",
                    detail: ex.Message);
            }
        });

        app.MapPost("/api/discovery/project-root", async (
            ProjectRootDiscoveryRequest request,
            StorageService storage,
            ProjectDiscoveryService discovery,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.RootPath))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Root folder required",
                    detail: "Specify a project root folder path to scan.");
            }

            ProjectDiscoveryResult result;
            try
            {
                result = await discovery.DiscoverProjectAsync(request.RootPath, ct).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Project root folder not found",
                    detail: ex.Message);
            }

            if (!request.CreateApplication)
            {
                return Results.Ok(new { discovery = result, createdConfig = (AppConfig?)null, application = (ApplicationRecord?)null });
            }

            var configResult = await storage.GetConfigAsync(ct).ConfigureAwait(false);
            if (configResult.IsCorrupt || configResult.Config is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Configuration is corrupt",
                    detail: "Restore config.json before creating a project.");
            }

            var projectName = string.IsNullOrWhiteSpace(request.AppName)
                ? result.SuggestedProjectName
                : request.AppName.Trim();

            var newApp = new ApplicationRecord
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = projectName,
                Description = string.Empty,
                RootPath = result.RootPath,
                Repositories = result.Repositories.Select(r => new RepositoryRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = r.Name,
                    Type = r.SuggestedType,
                    GitHubUrl = r.GitHubUrl,
                    DefaultBranch = r.DefaultBranch,
                    LocalPath = r.LocalPath,
                    Ide = r.SuggestedIde
                }).ToList(),
                Folders = request.IncludeFolders
                    ? result.Folders.Select(f => new ProjectFolderRecord
                    {
                        Id = Guid.NewGuid().ToString("D"),
                        Name = f.Name,
                        LocalPath = f.LocalPath,
                        Kind = f.Kind
                    }).ToList()
                    : [],
                Environments =
                [
                    new EnvironmentRecord { Id = Guid.NewGuid().ToString("D"), Name = "DEV", Order = 1, IsProduction = false },
                    new EnvironmentRecord { Id = Guid.NewGuid().ToString("D"), Name = "QA", Order = 2, IsProduction = false },
                    new EnvironmentRecord { Id = Guid.NewGuid().ToString("D"), Name = "PROD", Order = 3, IsProduction = true }
                ]
            };

            try
            {
                var updated = await storage.CreateApplicationAsync(
                    request.ExpectedRevision ?? configResult.Config.Revision,
                    newApp,
                    ct).ConfigureAwait(false);
                return Results.Ok(new { discovery = result, createdConfig = updated, application = newApp });
            }
            catch (StorageConflictException ex)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Revision conflict", detail: ex.Message);
            }
            catch (StorageValidationException ex)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Validation failed", detail: ex.Message);
            }
        });

        app.MapPost("/api/discovery/master-folder", async (
            MasterFolderScanRequest request,
            StorageService storage,
            ProjectDiscoveryService discovery,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.MasterFolderPath))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Master folder required",
                    detail: "Specify a master folder path to scan.");
            }

            var state = await storage.GetStateAsync(ct).ConfigureAwait(false);
            MasterFolderScanResult scan;
            try
            {
                scan = await discovery.ScanMasterFolderAsync(request.MasterFolderPath, state, ct).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Master folder not found",
                    detail: ex.Message);
            }

            if (!request.CreateApplication)
            {
                return Results.Ok(new { scan, createdConfig = (AppConfig?)null });
            }

            var configResult = await storage.GetConfigAsync(ct).ConfigureAwait(false);
            if (configResult.IsCorrupt || configResult.Config is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Configuration is corrupt",
                    detail: "Restore config.json before creating an application.");
            }

            var appName = string.IsNullOrWhiteSpace(request.AppName)
                ? scan.SuggestedAppName
                : request.AppName.Trim();

            var repos = new List<RepositoryRecord>();
            if (!string.IsNullOrWhiteSpace(scan.BackendPath))
            {
                repos.Add(new RepositoryRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "Backend",
                    Type = "backend",
                    LocalPath = scan.BackendPath,
                    Ide = "visualStudio"
                });
            }
            if (!string.IsNullOrWhiteSpace(scan.FrontendPath))
            {
                repos.Add(new RepositoryRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "Frontend",
                    Type = "frontend",
                    LocalPath = scan.FrontendPath,
                    Ide = "vsCode"
                });
            }
            if (!string.IsNullOrWhiteSpace(scan.SqlPath))
            {
                repos.Add(new RepositoryRecord
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "SQL",
                    Type = "sql",
                    LocalPath = scan.SqlPath,
                    Ide = "ssms"
                });
            }

            var newApp = new ApplicationRecord
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = appName,
                Description = $"Auto-discovered from {scan.MasterFolderPath}",
                RootPath = scan.MasterFolderPath,
                Repositories = repos,
                Environments =
                [
                    new EnvironmentRecord { Id = Guid.NewGuid().ToString("D"), Name = "DEV", Order = 1, IsProduction = false },
                    new EnvironmentRecord { Id = Guid.NewGuid().ToString("D"), Name = "QA", Order = 2, IsProduction = false },
                    new EnvironmentRecord { Id = Guid.NewGuid().ToString("D"), Name = "PROD", Order = 3, IsProduction = true }
                ]
            };

            try
            {
                var updated = await storage.CreateApplicationAsync(
                    request.ExpectedRevision ?? configResult.Config.Revision,
                    newApp,
                    ct).ConfigureAwait(false);
                return Results.Ok(new { scan, createdConfig = updated, application = newApp });
            }
            catch (StorageConflictException ex)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Revision conflict", detail: ex.Message);
            }
            catch (StorageValidationException ex)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Validation failed", detail: ex.Message);
            }
        });
    }
}
