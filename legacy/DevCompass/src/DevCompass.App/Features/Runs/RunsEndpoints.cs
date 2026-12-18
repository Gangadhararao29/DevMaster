using Microsoft.AspNetCore.Mvc;

namespace DevCompass.App.Features.Runs;

public static class RunsEndpoints
{
    public static void MapRunsEndpoints(this WebApplication app)
    {
        app.MapGet("/api/runs", (RunManager runManager) =>
        {
            return Results.Ok(runManager.ListRuns());
        });

        app.MapPost("/api/runs", async (
            StartRunRequest request,
            RunCommandBuilder commandBuilder,
            RunManager runManager,
            CancellationToken ct) =>
        {
            try
            {
                var resolved = await commandBuilder.ResolveAndAuthorizeAsync(request, ct).ConfigureAwait(false);
                var summary = runManager.StartRun(resolved);
                return Results.Created($"/api/runs/{summary.Id}", summary);
            }
            catch (RunApprovalRequiredException ex)
            {
                var cmd = ex.Command;
                var display = $"{cmd.Executable} {string.Join(' ', cmd.Arguments)}".Trim();
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Command approval required",
                    detail: ex.Message,
                    extensions: new Dictionary<string, object?>
                    {
                        ["requiresApproval"] = true,
                        ["approvalHash"] = cmd.ApprovalHash,
                        ["executable"] = cmd.Executable,
                        ["arguments"] = cmd.Arguments,
                        ["workingDirectory"] = cmd.WorkingDirectory,
                        ["commandDisplay"] = display
                    });
            }
            catch (RunPreconditionException ex)
            {
                return Results.Problem(
                    statusCode: ex.StatusCode,
                    title: "Cannot start run",
                    detail: ex.Message);
            }
            catch (Exception ex)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status500InternalServerError,
                    title: "Failed to start process",
                    detail: ex.Message);
            }
        });

        app.MapDelete("/api/runs/{id}", async (
            string id,
            RunManager runManager,
            CancellationToken ct) =>
        {
            var summary = await runManager.StopRunAsync(id, ct).ConfigureAwait(false);
            if (summary is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Run not found",
                    detail: $"Run '{id}' was not found.");
            }

            return Results.Ok(summary);
        });

        app.MapGet("/api/runs/{id}/output", async (
            string id,
            RunManager runManager,
            HttpContext context,
            CancellationToken ct) =>
        {
            var found = await runManager.StreamOutputAsync(id, context.Response, ct).ConfigureAwait(false);
            if (!found && !context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                await context.Response.WriteAsJsonAsync(new ProblemDetails
                {
                    Status = StatusCodes.Status404NotFound,
                    Title = "Run not found",
                    Detail = $"Run '{id}' was not found."
                }, cancellationToken: ct).ConfigureAwait(false);
            }
        });
    }
}
