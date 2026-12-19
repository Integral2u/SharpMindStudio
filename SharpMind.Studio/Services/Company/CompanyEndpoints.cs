using Microsoft.AspNetCore.Http;
using SharpMind.Studio.Core.Company;

namespace SharpMind.Studio.Services.Company;

/// <summary>
/// Serves company artifacts to the local console. The endpoint is loopback-only
/// and jailed to the company Artifacts folder. HTML is served with a restrictive
/// CSP because it is rendered inside a sandboxed iframe.
/// </summary>
public static class CompanyEndpoints
{
    public static IEndpointRouteBuilder MapCompanyEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/company/{id}/artifact/{**path}", (
            HttpContext context,
            string id,
            string path) =>
        {
            if (!GatewayEndpoints.IsLoopback(context))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (string.IsNullOrWhiteSpace(id) || id.Contains("..", StringComparison.Ordinal))
                return Results.BadRequest();

            CompanyStore store = CompanyStore.ForId(id);
            string full;
            try
            {
                full = CompanyArtifacts.Resolve(store, path);
            }
            catch (UnauthorizedAccessException)
            {
                return Results.BadRequest();
            }

            if (!File.Exists(full)) return Results.NotFound();

            string contentType = ContentType(full);
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Cache-Control"] = "no-store";
            if (contentType.StartsWith("text/html", StringComparison.Ordinal))
            {
                context.Response.Headers["Content-Security-Policy"] =
                    "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; "
                    + "img-src data: blob:; media-src data: blob:; font-src data:; "
                    + "connect-src 'none'; frame-src 'none'; object-src 'none'; base-uri 'none';";
            }

            return Results.File(full, contentType, enableRangeProcessing: true);
        });

        return app;
    }

    private static string ContentType(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".md" or ".txt" => "text/plain; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".wav" => "audio/wav",
            ".mp3" => "audio/mpeg",
            ".ogg" => "audio/ogg",
            _ => "application/octet-stream",
        };
}
