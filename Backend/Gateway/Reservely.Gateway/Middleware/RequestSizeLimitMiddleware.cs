using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Reservely.Gateway.Configuration;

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
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await problemDetailsService.WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails = new ProblemDetails
                {
                    Status = StatusCodes.Status413PayloadTooLarge,
                    Title = "Request body too large"
                }
            });
            return;
        }

        await next(context);
    }
}
