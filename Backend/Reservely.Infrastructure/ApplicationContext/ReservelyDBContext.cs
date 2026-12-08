using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Domain.Entities;
using Reservely.Inventory.Domain.Entities;
using Reserverly.Domain.Entities;

namespace Reservely.Infrastructure.ApplicationContext;

internal class ReservelyDBContext(DbContextOptions<ReservelyDBContext> options) : IdentityDbContext<User>(options)
   
{
    internal DbSet<Reservation> Reservations { get; set; }
    internal DbSet<Flight> Flights { get; set; }
    internal DbSet<FlightClass> FlightClasses { get; set; }
    internal DbSet<Airport> Airports { get; set; }
    internal DbSet<RefreshToken> RefreshTokens { get; set; }
}

