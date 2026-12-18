using DevCompass.App.Features.Storage;

namespace DevCompass.App.Features.Launch;

public static class LaunchEndpoints
{
    public static void MapLaunchEndpoints(this WebApplication app)
    {
        app.MapGet("/api/tools", async (
            StorageService storage,
            ToolDetector detector,
            CancellationToken ct) =>
        {
            var state = await storage.GetStateAsync(ct).ConfigureAwait(false);
            var tools = await detector.DetectAllAsync(state, ct).ConfigureAwait(false);
            return Results.Ok(tools);
        });

        app.MapPost("/api/actions/{action}", async (
            string action,
            LaunchActionRequest request,
            LaunchService launchService,
            CancellationToken ct) =>
        {
            try
            {
                var result = await launchService.ExecuteAsync(action, request, ct).ConfigureAwait(false);
                return Results.Ok(result);
            }
            catch (ActionValidationException ex)
            {
                return Results.Problem(
                    statusCode: ex.StatusCode,
                    title: ex.RequiresProductionConfirmation ? "Production confirmation required" : "Action failed",
                    detail: ex.Message,
                    extensions: ex.RequiresProductionConfirmation
                        ? new Dictionary<string, object?> { ["requiresProductionConfirmation"] = true }
                        : null);
            }
        });
    }
}
