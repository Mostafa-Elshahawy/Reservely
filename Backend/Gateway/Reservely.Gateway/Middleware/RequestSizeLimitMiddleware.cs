using Microsoft.Extensions.Options;
using Reservely.Gateway.Configuration;
using Reservely.Gateway.Responses;

namespace Reservely.Gateway.Middleware;

public sealed class RequestSizeLimitMiddleware(
    RequestDelegate next,
    IOptions<GatewayOptions> options,
    IProblemDetailsService problemDetailsService)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.ContentLength > options.Value.MaxRequestBodyBytes)
        {
            await GatewayProblemDetails.WriteAsync(
                context,
                problemDetailsService,
                StatusCodes.Status413PayloadTooLarge,
                "Request body too large",
                context.RequestAborted);
            return;
        }

        await next(context);
    }
}
