using Microsoft.EntityFrameworkCore;
using Reservely.Infrastructure.ApplicationContext;

namespace Reservely.Infrastructure.Health;

internal sealed class EfDatabaseReadinessProbe(ReservelyDBContext dbContext)
    : IDatabaseReadinessProbe
{
    public Task<bool> CanConnectAsync(CancellationToken cancellationToken) =>
        dbContext.Database.CanConnectAsync(cancellationToken);
}
