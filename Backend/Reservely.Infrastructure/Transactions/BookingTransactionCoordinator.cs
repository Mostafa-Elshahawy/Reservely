using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Persistence;
using Reserverly.Application.Reservations.Transactions;

namespace Reservely.Infrastructure.Transactions;

internal sealed class BookingTransactionCoordinator(
    InventoryDbContext inventoryContext,
    ReservationDbContext reservationContext) : IBookingTransactionCoordinator
{
    public async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await inventoryContext.Database
            .BeginTransactionAsync(cancellationToken);
        await reservationContext.Database.UseTransactionAsync(
            transaction.GetDbTransaction(),
            cancellationToken);

        try
        {
            var result = await operation(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            await reservationContext.Database.UseTransactionAsync(
                transaction: null,
                CancellationToken.None);
        }
    }
}
