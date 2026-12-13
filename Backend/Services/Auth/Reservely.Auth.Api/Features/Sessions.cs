using Reservely.Auth.Api.Security;

namespace Reservely.Auth.Api.Features;

internal static class Sessions
{
    private const string CookieName = "refreshToken";
    private const string Prefix = "/api/auth";

    public static void MapSessions(this WebApplication app)
    {
        var origins = app.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(Prefix))
            {
                context.Response.Headers.CacheControl = "no-store";
                var headers = context.Request.Headers;
                if (HttpMethods.IsPost(context.Request.Method) &&
                    (headers["X-Reservely-Request"] != "1" ||
                     headers.ContainsKey("Origin") && !origins.Contains(headers.Origin.ToString(), StringComparer.Ordinal)))
                {
                    await Results.Problem(statusCode: 403).ExecuteAsync(context);
                    return;
                }
            }
            await next(context);
        });

        var group = app.MapGroup(Prefix);
        group.MapAccounts();
        group.MapPost("/refresh", Refresh);
        group.MapPost("/logout", Revoke);
        group.MapPost("/revoke", Revoke);
    }

    private static async Task<IResult> Refresh(HttpContext context, RefreshSessions sessions, CancellationToken ct)
    {
        var raw = context.Request.Cookies[CookieName];
        var result = raw == null ? null : await sessions.RotateAsync(raw, ct);
        if (result != null) return Success(context.Response, result);
        ClearCookies(context.Response);
        return Results.Unauthorized();
    }

    private static async Task<IResult> Revoke(HttpContext context, RefreshSessions sessions, CancellationToken ct)
    {
        if (context.Request.Cookies[CookieName] is { } raw)
            await sessions.RevokeAsync(raw, ct);
        ClearCookies(context.Response);
        return Results.NoContent();
    }

    internal static IResult Success(HttpResponse response, SessionResult result)
    {
        response.Cookies.Delete(CookieName, Options("/"));
        var options = Options();
        options.Expires = DateTime.SpecifyKind(result.ExpiresAt, DateTimeKind.Utc);
        response.Cookies.Append(CookieName, result.RawRefresh, options);
        return Results.Ok(new { result.Token, result.User });
    }

    private static void ClearCookies(HttpResponse response)
    {
        response.Cookies.Delete(CookieName, Options("/"));
        response.Cookies.Delete(CookieName, Options());
    }

    private static CookieOptions Options(string path = Prefix) => new()
    {
        Secure = true,
        HttpOnly = true,
        Path = path,
        SameSite = SameSiteMode.Lax
    };
}
