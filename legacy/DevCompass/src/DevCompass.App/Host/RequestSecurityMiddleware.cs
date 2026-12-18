using Microsoft.AspNetCore.Mvc;

namespace DevCompass.App.Host;

public sealed class RequestSecurityOptions
{
    public Func<int?> GetBoundPort { get; init; } = () => null;
    public bool AllowPortlessLoopbackHost { get; init; }
}

public sealed class RequestSecurityMiddleware
{
    public const string TokenHeaderName = "X-DevCompass-Token";

    private readonly RequestDelegate _next;
    private readonly SessionTokenProvider _tokenProvider;
    private readonly RequestSecurityOptions _options;

    public RequestSecurityMiddleware(
        RequestDelegate next,
        SessionTokenProvider tokenProvider,
        RequestSecurityOptions options)
    {
        _next = next;
        _tokenProvider = tokenProvider;
        _options = options;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        ApplySecurityHeaders(context);

        var boundPort = _options.GetBoundPort();
        if (!IsAllowedHost(context.Request.Host, boundPort, _options.AllowPortlessLoopbackHost))
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status403Forbidden,
                "Forbidden host",
                "Requests must target the local DevCompass loopback host.").ConfigureAwait(false);
            return;
        }

        if (context.Request.Headers.TryGetValue("Origin", out var originValues))
        {
            var origin = originValues.ToString();
            if (!IsAllowedOrigin(origin, boundPort, _options.AllowPortlessLoopbackHost))
            {
                await WriteProblemAsync(
                    context,
                    StatusCodes.Status403Forbidden,
                    "Forbidden origin",
                    "Cross-origin requests to DevCompass are not allowed.").ConfigureAwait(false);
                return;
            }
        }

        if (context.Request.Headers.TryGetValue("Sec-Fetch-Site", out var fetchSite) &&
            string.Equals(fetchSite.ToString(), "cross-site", StringComparison.OrdinalIgnoreCase) &&
            context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status403Forbidden,
                "Forbidden cross-site request",
                "Cross-site API requests are not allowed.").ConfigureAwait(false);
            return;
        }

        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Headers.CacheControl = "no-store";

            if (!context.Request.Headers.TryGetValue(TokenHeaderName, out var tokenValues) ||
                !_tokenProvider.IsValid(tokenValues.ToString()))
            {
                await WriteProblemAsync(
                    context,
                    StatusCodes.Status401Unauthorized,
                    "Unauthorized",
                    "Missing or invalid DevCompass session token.").ConfigureAwait(false);
                return;
            }
        }

        await _next(context).ConfigureAwait(false);
    }

    internal static bool IsAllowedHost(HostString host, int? boundPort, bool allowPortlessLoopbackHost)
    {
        if (!host.HasValue)
        {
            return false;
        }

        var isLoopbackName =
            string.Equals(host.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host.Host, "localhost", StringComparison.OrdinalIgnoreCase);

        if (!isLoopbackName)
        {
            return false;
        }

        if (boundPort is int expectedPort)
        {
            return host.Port == expectedPort;
        }

        return allowPortlessLoopbackHost && !host.Port.HasValue;
    }

    internal static bool IsAllowedOrigin(string? origin, int? boundPort, bool allowPortlessLoopbackHost)
    {
        if (string.IsNullOrWhiteSpace(origin) || !Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.AbsolutePath) && uri.AbsolutePath != "/")
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        var isLoopbackName =
            string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);

        if (!isLoopbackName)
        {
            return false;
        }

        if (boundPort is int expectedPort)
        {
            return !uri.IsDefaultPort && uri.Port == expectedPort;
        }

        return allowPortlessLoopbackHost && uri.IsDefaultPort;
    }

    private static void ApplySecurityHeaders(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers["Cross-Origin-Opener-Policy"] = "same-origin-allow-popups";
        headers["Content-Security-Policy"] =
            "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; frame-ancestors 'none'; object-src 'none'; base-uri 'none'; form-action 'self'";
        headers["Vary"] = "Sec-Fetch-Dest, Sec-Fetch-Mode, Sec-Fetch-Site";
    }

    private static async Task WriteProblemAsync(
        HttpContext context,
        int statusCode,
        string title,
        string detail)
    {
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail
        };

        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsJsonAsync(
            problem,
            options: null,
            contentType: "application/problem+json; charset=utf-8",
            cancellationToken: context.RequestAborted).ConfigureAwait(false);
    }
}
