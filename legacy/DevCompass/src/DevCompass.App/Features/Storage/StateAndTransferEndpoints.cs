using System.Text;
using DevCompass.App.Features.Apps;
using Microsoft.AspNetCore.Mvc;

namespace DevCompass.App.Features.Storage;

public sealed record FolderDialogRequest(string? InitialPath);

public sealed record RecoverBackupRequest(string? BackupFileName);

public sealed record ImportConfigRequest(string RawJson, bool Apply = false, int? ExpectedRevision = null, bool Merge = false);

public static class StateAndTransferEndpoints
{
    public static void MapStateAndTransferEndpoints(this WebApplication app)
    {
        app.MapGet("/api/state", async (StorageService storage, CancellationToken ct) =>
        {
            var state = await storage.GetStateAsync(ct).ConfigureAwait(false);
            return Results.Ok(state);
        });

        app.MapPut("/api/state", async (UserState state, StorageService storage, CancellationToken ct) =>
        {
            try
            {
                var saved = await storage.SaveStateAsync(state, validateRepoOverrides: true, ct).ConfigureAwait(false);
                return Results.Ok(saved);
            }
            catch (StorageValidationException ex)
            {
                return AppsEndpoints.ValidationProblem(ex);
            }
        });

        app.MapPost("/api/dialogs/folder", async (
            FolderDialogRequest? request,
            IFolderPicker picker,
            CancellationToken ct) =>
        {
            var selected = await picker.PickFolderAsync(request?.InitialPath, ct).ConfigureAwait(false);
            return Results.Ok(new
            {
                cancelled = string.IsNullOrEmpty(selected),
                path = selected
            });
        });

        app.MapGet("/api/backups", async (StorageService storage, CancellationToken ct) =>
        {
            var backups = await storage.GetBackupsAsync(ct).ConfigureAwait(false);
            return Results.Ok(backups);
        });

        app.MapPost("/api/config/recover", async (
            RecoverBackupRequest? request,
            StorageService storage,
            CancellationToken ct) =>
        {
            try
            {
                var config = await storage.RecoverFromBackupAsync(request?.BackupFileName, ct).ConfigureAwait(false);
                return Results.Ok(config);
            }
            catch (StorageNotFoundException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Backup not found",
                    detail: ex.Message);
            }
            catch (StorageValidationException ex)
            {
                return AppsEndpoints.ValidationProblem(ex);
            }
        });

        app.MapGet("/api/export", async (StorageService storage, HttpContext context, CancellationToken ct) =>
        {
            try
            {
                var json = await storage.ExportConfigJsonAsync(ct).ConfigureAwait(false);
                context.Response.Headers.ContentDisposition = "attachment; filename=\"devcompass-config.json\"";
                return Results.Text(json, "application/json; charset=utf-8", Encoding.UTF8);
            }
            catch (StorageConflictException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Cannot export corrupt configuration",
                    detail: ex.Message);
            }
        });

        app.MapPost("/api/import", async (
            ImportConfigRequest request,
            StorageService storage,
            CancellationToken ct) =>
        {
            if (!request.Apply)
            {
                var preview = await storage.PreviewImportAsync(request.RawJson, request.Merge, ct).ConfigureAwait(false);
                return Results.Ok(preview);
            }

            try
            {
                var config = await storage.ApplyImportAsync(
                    request.RawJson,
                    request.ExpectedRevision,
                    request.Merge,
                    ct).ConfigureAwait(false);

                return Results.Ok(config);
            }
            catch (StorageConflictException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Import conflict",
                    detail: ex.Message);
            }
            catch (StorageValidationException ex)
            {
                return AppsEndpoints.ValidationProblem(ex);
            }
        });
    }
}
