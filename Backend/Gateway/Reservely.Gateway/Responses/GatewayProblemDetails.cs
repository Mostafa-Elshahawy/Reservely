using Microsoft.AspNetCore.Mvc;

namespace Reservely.Gateway.Responses;

public static class GatewayProblemDetails
{
    public static async Task WriteAsync(
        HttpContext httpContext,
        IProblemDetailsService problemDetailsService,
        int statusCode,
        string title,
        CancellationToken cancellationToken)
    {
        httpContext.Response.StatusCode = statusCode;
        var wasWritten = await problemDetailsService.TryWriteAsync(
            new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = new ProblemDetails
                {
                    Status = statusCode,
                    Title = title
                }
            });

        if (wasWritten)
        {
            return;
        }

        httpContext.Response.ContentType = "text/plain";
        await httpContext.Response.WriteAsync(title, cancellationToken);
    }
}
