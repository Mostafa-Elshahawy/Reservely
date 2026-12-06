using Microsoft.Extensions.Primitives;
using Reservely.Gateway.Headers;

namespace Reservely.Gateway.Middleware;

public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    private const int MaximumLength = 128;

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = GetValidCorrelationId(context.Request.Headers[GatewayHeaders.CorrelationId])
            ?? Guid.NewGuid().ToString("N");

        context.Request.Headers[GatewayHeaders.CorrelationId] = correlationId;
        context.Response.Headers[GatewayHeaders.CorrelationId] = correlationId;

        await next(context);
    }

    private static string? GetValidCorrelationId(StringValues values)
    {
        if (values.Count != 1)
        {
            return null;
        }

        var value = values[0];
        if (string.IsNullOrEmpty(value) || value.Length > MaximumLength)
        {
            return null;
        }

        return value.All(IsAllowedCharacter) ? value : null;
    }

    private static bool IsAllowedCharacter(char character) =>
        character is >= 'a' and <= 'z' or
            >= 'A' and <= 'Z' or
            >= '0' and <= '9' or
            '.' or '_' or '-';
}
