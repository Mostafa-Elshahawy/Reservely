using System.Security.Cryptography;

namespace Reservely.Inventory.Api;

internal sealed class InternalAccess
{
    private readonly byte[] reservation;
    private readonly byte[] export;

    public InternalAccess(IConfiguration configuration)
    {
        reservation = ReadKey(configuration["Internal:ReservationKey"]);
        export = ReadKey(configuration["Internal:ExportKey"]);
        if (CryptographicOperations.FixedTimeEquals(reservation, export))
            throw new InvalidOperationException("Internal credentials must be distinct.");
    }

    public async ValueTask<object?> ForReservations(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        => await Check(context, next, reservation);

    public async ValueTask<object?> ForExport(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        => await Check(context, next, export);

    private static async ValueTask<object?> Check(EndpointFilterInvocationContext context, EndpointFilterDelegate next, byte[] expected)
    {
        var header = context.HttpContext.Request.Headers["X-Inventory-Key"];
        if (header.Count == 0) return Results.Unauthorized();
        var bytes = new byte[32];
        if (header.Count != 1 || !Convert.TryFromBase64String(header[0]!, bytes, out int written) ||
            written != bytes.Length || !CryptographicOperations.FixedTimeEquals(bytes, expected))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        return await next(context);
    }

    private static byte[] ReadKey(string? value)
    {
        var bytes = new byte[32];
        if (value == null || !Convert.TryFromBase64String(value, bytes, out int written) || written != bytes.Length)
            throw new InvalidOperationException("Internal credentials must be base64-encoded 32-byte keys.");
        return bytes;
    }
}
