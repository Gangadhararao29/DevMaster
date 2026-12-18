using DevCompass.App.Features.Storage;
using Microsoft.AspNetCore.Mvc;

namespace DevCompass.App.Features.Apps;

public sealed record ApplicationMutationRequest(int ExpectedRevision, ApplicationRecord Application);

public static class AppsEndpoints
{
    public static void MapAppsEndpoints(this WebApplication app)
    {
        app.MapGet("/api/config", async (StorageService storage, CancellationToken ct) =>
        {
            var result = await storage.GetConfigAsync(ct).ConfigureAwait(false);
            return Results.Ok(result);
        });

        app.MapPost("/api/applications", async (
            ApplicationMutationRequest request,
            StorageService storage,
            CancellationToken ct) =>
        {
            if (request.Application is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid application payload",
                    detail: "Request body must contain an application object.");
            }

            try
            {
                var updated = await storage.CreateApplicationAsync(
                    request.ExpectedRevision,
                    request.Application,
                    ct).ConfigureAwait(false);

                return Results.Created($"/api/applications/{request.Application.Id}", updated);
            }
            catch (StorageConflictException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Revision conflict",
                    detail: ex.Message);
            }
            catch (StorageValidationException ex)
            {
                return ValidationProblem(ex);
            }
        });

        app.MapPut("/api/applications/{id}", async (
            string id,
            ApplicationMutationRequest request,
            StorageService storage,
            CancellationToken ct) =>
        {
            if (request.Application is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid application payload",
                    detail: "Request body must contain an application object.");
            }

            try
            {
                var updated = await storage.UpdateApplicationAsync(
                    id,
                    request.ExpectedRevision,
                    request.Application,
                    ct).ConfigureAwait(false);

                return Results.Ok(updated);
            }
            catch (StorageNotFoundException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Application not found",
                    detail: ex.Message);
            }
            catch (StorageConflictException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Revision conflict",
                    detail: ex.Message);
            }
            catch (StorageValidationException ex)
            {
                return ValidationProblem(ex);
            }
        });

        app.MapDelete("/api/applications/{id}", async (
            string id,
            [FromQuery] int? expectedRevision,
            StorageService storage,
            CancellationToken ct) =>
        {
            if (!expectedRevision.HasValue)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Missing revision",
                    detail: "Query parameter expectedRevision is required.");
            }

            try
            {
                var updated = await storage.DeleteApplicationAsync(
                    id,
                    expectedRevision.Value,
                    ct).ConfigureAwait(false);

                return Results.Ok(updated);
            }
            catch (StorageNotFoundException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Application not found",
                    detail: ex.Message);
            }
            catch (StorageConflictException ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Revision conflict",
                    detail: ex.Message);
            }
        });
    }

    internal static IResult ValidationProblem(StorageValidationException ex)
    {
        return Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "Validation failed",
            detail: ex.Message,
            extensions: new Dictionary<string, object?>
            {
                ["errors"] = ex.Errors
            });
    }
}
