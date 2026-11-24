using Reserverly.Domain.Exceptions;

namespace Reservely.API.Middlewares;

public class ErrorHandlingMiddleware(ILogger<ErrorHandlingMiddleware> logger) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next.Invoke(context);
        }
        catch (NotFoundException notFound)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(new { message = notFound.Message });
            logger.LogWarning(notFound, "{Message}", notFound.Message);
        }
        catch (ForbidenException forbiddenException)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { message = forbiddenException.Message });
            logger.LogWarning(forbiddenException, "{Message}", forbiddenException.Message);
        }
        catch (Exception exception)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            logger.LogError(exception, "{Message}", exception.Message);
            await context.Response.WriteAsJsonAsync(new
            {
                error = exception.Message,
                statusCode = context.Response.StatusCode
            });
        }
    }
}
