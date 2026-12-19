using System.Text.Json;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Models;
using DevMaster.Core.Validation;

namespace DevMaster.Infrastructure.Persistence;

/// <summary>
/// Handles current-format config import preview/application and sanitized config export.
/// </summary>
public sealed class ConfigTransferService : IConfigTransferService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly IDevMasterStore _store;

    public ConfigTransferService(IDevMasterStore store)
    {
        _store = store;
    }

    public async Task<ImportPreviewResult> PreviewImportAsync(
        string rawJson,
        bool merge = false,
        CancellationToken cancellationToken = default)
    {
        var existing = await _store.ListProjectsAsync(cancellationToken).ConfigureAwait(false);
        return BuildImportPreview(rawJson, existing, merge);
    }

    public async Task<ConfigImportReport> ApplyImportAsync(
        string rawJson,
        bool merge = false,
        CancellationToken cancellationToken = default)
    {
        return await ApplyImportAsync(rawJson, merge, 10, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ConfigImportReport> ApplyImportAsync(
        string rawJson,
        bool merge,
        int retentionCount,
        CancellationToken cancellationToken = default)
    {
        var existing = await _store.ListProjectsAsync(cancellationToken).ConfigureAwait(false);
        var preview = BuildImportPreview(rawJson, existing, merge);
        if (!preview.IsValid || preview.NormalizedConfig is null)
        {
            throw new DomainValidationException(preview.Errors);
        }

        var imported = 0;
        var updated = 0;
        var repos = 0;
        var folders = 0;
        var envs = 0;
        var resources = 0;

        var existingById = existing.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var existingByName = existing.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        if (!merge)
        {
            await _store.CreateBackupAsync("pre-import", retentionCount, cancellationToken).ConfigureAwait(false);
        }

        await _store.RunInTransactionAsync(async ct =>
        {
            if (!merge)
            {
                foreach (var oldProject in existing)
                {
                    await _store.DeleteProjectAsync(oldProject.Id, oldProject.Revision, ct).ConfigureAwait(false);
                }
                existingById.Clear();
                existingByName.Clear();
            }

            foreach (var incoming in preview.NormalizedConfig.Applications)
            {
                if (merge && (existingById.TryGetValue(incoming.Id, out var match) ||
                              existingByName.TryGetValue(incoming.Name, out match)))
                {
                    incoming.Id = match.Id;
                    await _store.UpdateProjectAsync(incoming, match.Revision, ct).ConfigureAwait(false);
                    updated++;
                }
                else
                {
                    await _store.CreateProjectAsync(incoming, ct).ConfigureAwait(false);
                    imported++;
                }

                repos += incoming.Repositories.Count;
                folders += incoming.Folders.Count;
                envs += incoming.Environments.Count;
                resources += incoming.Environments.Sum(e => e.Resources.Count);
            }

            // Security rule: clear saved command approvals whenever config is imported.
            await _store.ClearCommandApprovalsAsync(ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

        return new ConfigImportReport(
            ProjectsImported: imported,
            ProjectsUpdated: updated,
            RepositoriesImported: repos,
            FoldersImported: folders,
            EnvironmentsImported: envs,
            ResourcesImported: resources,
            Warnings: preview.Warnings);
    }

    public async Task<string> ExportSanitizedConfigJsonAsync(CancellationToken cancellationToken = default)
    {
        var projects = await _store.ListProjectsAsync(cancellationToken).ConfigureAwait(false);
        var config = new DevCompassConfigFile
        {
            SchemaVersion = 1,
            Revision = 1,
            Applications = projects.ToList()
        };
        var sanitized = ProjectValidator.SanitizeConfigForExport(config);
        return JsonSerializer.Serialize(sanitized, JsonOptions);
    }

    internal static ImportPreviewResult BuildImportPreview(
        string rawJson,
        IReadOnlyList<ProjectRecord> existingProjects,
        bool merge)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return new ImportPreviewResult(false, ["Import JSON is empty."], [], [], [], 0, null);
        }

        DevCompassConfigFile? parsed;
        try
        {
            using var document = JsonDocument.Parse(rawJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("applications", out var applications) ||
                applications.ValueKind != JsonValueKind.Array)
            {
                return new ImportPreviewResult(
                    false,
                    ["Config JSON must contain an 'applications' array."],
                    [],
                    [],
                    [],
                    0,
                    null);
            }

            parsed = document.RootElement.Deserialize<DevCompassConfigFile>(JsonOptions);
        }
        catch (JsonException ex)
        {
            return new ImportPreviewResult(false, [$"Invalid JSON: {ex.Message}"], [], [], [], 0, null);
        }

        if (parsed is null)
        {
            return new ImportPreviewResult(false, ["Import JSON deserialized to null."], [], [], [], 0, null);
        }

        var errors = ProjectValidator.NormalizeAndValidateConfig(parsed);
        if (errors.Count > 0)
        {
            return new ImportPreviewResult(false, errors, [], [], [], 0, null);
        }

        var existingById = existingProjects.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var existingByName = existingProjects.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        var added = new List<string>();
        var updated = new List<string>();
        var unchanged = 0;

        foreach (var project in parsed.Applications)
        {
            if (existingById.TryGetValue(project.Id, out var match) ||
                existingByName.TryGetValue(project.Name, out match))
            {
                var incomingJson = JsonSerializer.Serialize(ProjectValidator.SanitizeProjectForExport(project), JsonOptions);
                var existingJson = JsonSerializer.Serialize(ProjectValidator.SanitizeProjectForExport(match), JsonOptions);
                if (string.Equals(incomingJson, existingJson, StringComparison.Ordinal))
                {
                    unchanged++;
                }
                else
                {
                    updated.Add(project.Name);
                }
            }
            else
            {
                added.Add(project.Name);
            }
        }

        var warnings = new List<string>
        {
            merge
            ? "Applying a merge import adds/updates matching projects and clears saved command approvals."
            : "Applying a replace import replaces existing projects and clears saved command approvals."
        };

        return new ImportPreviewResult(true, [], warnings, added, updated, unchanged, parsed);
    }
}
