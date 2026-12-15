using System.Buffers.Binary;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Infrastructure.Messaging;
using Reservely.Inventory.Infrastructure.Persistence;

namespace Reservely.Inventory.Api;

internal static class FlightExport
{
    public static async Task<IResult> Export(InventoryDbContext db, CancellationToken ct,
        string? cursor = null, int pageSize = 100, bool includeDeleted = false)
    {
        if (pageSize is < 1 or > 500) return Results.BadRequest();
        var flights = new FlightProjection(db).Read(includeDeleted);
        int last = 0, upper;
        if (cursor == null)
            upper = await flights.MaxAsync(f => (int?)f.Id, ct) ?? 0;
        else
        {
            if (cursor.Length != 11) return Results.BadRequest();
            byte[] bytes;
            try { bytes = WebEncoders.Base64UrlDecode(cursor); }
            catch (FormatException) { return Results.BadRequest(); }
            if (bytes.Length != 8 || WebEncoders.Base64UrlEncode(bytes) != cursor) return Results.BadRequest();
            last = BinaryPrimitives.ReadInt32BigEndian(bytes);
            upper = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(4));
            if (last < 1 || last >= upper) return Results.BadRequest();
        }

        var rows = await flights.Where(f => f.Id > last && f.Id <= upper)
            .OrderBy(f => f.Id).Take(pageSize + 1).ToListAsync(ct);
        string? nextCursor = null;
        if (rows.Count > pageSize)
        {
            var bytes = new byte[8];
            BinaryPrimitives.WriteInt32BigEndian(bytes, rows[pageSize - 1].Id);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), upper);
            nextCursor = WebEncoders.Base64UrlEncode(bytes);
        }
        return Results.Ok(new { items = rows.Take(pageSize).Select(f => (object)FlightProjection.Document(f)), nextCursor });
    }
}
