namespace Reserverly.Application.Reservations.Transactions;

public interface IBookingTransactionCoordinator
{
    Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default);
}
