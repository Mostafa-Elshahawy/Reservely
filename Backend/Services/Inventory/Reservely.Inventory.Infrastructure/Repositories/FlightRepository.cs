using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Domain.Repositories;
using Reservely.Inventory.Infrastructure.Persistence;

namespace Reservely.Inventory.Infrastructure.Repositories;

internal sealed class FlightRepository(InventoryDbContext dbContext) : IFlightRepository
{
    public async Task<int> Create(Flight flight)
    {
        await dbContext.Flights.AddAsync(flight);
        await dbContext.SaveChangesAsync();
        return flight.Id;
    }

    public Task<Flight?> GetById(int id) => dbContext.Flights
        .Include(flight => flight.DepartureAirport)
        .Include(flight => flight.ArrivalAirport)
        .Include(flight => flight.FlightClasses)
        .FirstOrDefaultAsync(flight => flight.Id == id);

    public async Task<IEnumerable<Flight>> GetAll() => await dbContext.Flights
        .Include(flight => flight.DepartureAirport)
        .Include(flight => flight.ArrivalAirport)
        .Include(flight => flight.FlightClasses)
        .ToListAsync();

    public async Task Update(Flight flight)
    {
        dbContext.Flights.Update(flight);
        await dbContext.SaveChangesAsync();
    }

    public async Task Delete(Flight flight)
    {
        dbContext.Flights.Remove(flight);
        await dbContext.SaveChangesAsync();
    }

    public async Task<(IEnumerable<Flight>, int)> GetAllMatching(
        string? searchPhrase,
        int pageSize,
        int pageNumber,
        string? sortBy,
        SortDirection sortDirection)
    {
        var searchPhraseLower = searchPhrase?.ToLower();
        var query = dbContext.Flights
            .Include(flight => flight.DepartureAirport)
            .Include(flight => flight.ArrivalAirport)
            .Include(flight => flight.FlightClasses)
            .Where(flight => searchPhraseLower == null ||
                flight.FlightNumber.ToLower().Contains(searchPhraseLower) ||
                flight.Airline.ToLower().Contains(searchPhraseLower) ||
                flight.DepartureCountry.ToLower().Contains(searchPhraseLower) ||
                flight.ArrivalCountry.ToLower().Contains(searchPhraseLower));

        var totalItems = await query.CountAsync();

        if (sortBy != null)
        {
            var columnSelector = new Dictionary<string, Expression<Func<Flight, object>>>
            {
                [nameof(Flight.FlightNumber)] = flight => flight.FlightNumber,
                [nameof(Flight.Airline)] = flight => flight.Airline,
                [nameof(Flight.DepartureCountry)] = flight => flight.DepartureCountry,
                [nameof(Flight.ArrivalCountry)] = flight => flight.ArrivalCountry
            };
            var selectedColumn = columnSelector[sortBy];
            query = sortDirection == SortDirection.Ascending
                ? query.OrderBy(selectedColumn)
                : query.OrderByDescending(selectedColumn);
        }

        var filteredFlights = await query
            .Skip(pageSize * (pageNumber - 1))
            .Take(pageSize)
            .ToListAsync();

        return (filteredFlights, totalItems);
    }

    public Task SaveChanges() => dbContext.SaveChangesAsync();

    public async Task<List<Flight>> SearchAvailability(
        string departureCountry,
        string arrivalCountry,
        string departureCity,
        string arrivalCity,
        DateTime departureDate,
        int passengers)
    {
        var flights = dbContext.Flights
            .AsNoTracking()
            .Include(flight => flight.FlightClasses)
            .Include(flight => flight.DepartureAirport)
            .Include(flight => flight.ArrivalAirport)
            .Where(flight =>
                flight.DepartureAirport.Country == departureCountry &&
                flight.ArrivalAirport.Country == arrivalCountry &&
                flight.FlightClasses.Any(flightClass => flightClass.AvailableSeats >= passengers));

        if (!string.IsNullOrWhiteSpace(departureCity))
        {
            flights = flights.Where(flight => flight.DepartureAirport.City == departureCity);
        }

        if (!string.IsNullOrWhiteSpace(arrivalCity))
        {
            flights = flights.Where(flight => flight.ArrivalAirport.City == arrivalCity);
        }

        return await flights
            .Where(flight => flight.DepartureTime.Date == departureDate.Date)
            .ToListAsync();
    }
}
