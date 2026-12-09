using AutoMapper;
using Reservely.Inventory.Domain.Entities;
using Reservely.Reservation.Domain.Entities;

namespace Reserverly.Application.Reservations.Dto;

public sealed class ReservationProfile : Profile
{
    public ReservationProfile()
    {
        CreateMap<Reservation, ReservationDto>()
            .ForMember(
                destination => destination.Status,
                options => options.MapFrom(source => source.FlightStatusCode))
            .ForMember(
                destination => destination.Duration,
                options => options.MapFrom(source =>
                    (source.ArrivalTime - source.DepartureTime).ToString(@"hh\:mm")))
            .ForMember(
                destination => destination.DepartureAirport,
                options => options.MapFrom(source => source.DepartureAirportName))
            .ForMember(
                destination => destination.ArrivalAirport,
                options => options.MapFrom(source => source.ArrivalAirportName))
            .ForMember(
                destination => destination.FlightClassType,
                options => options.MapFrom(source =>
                    Enum.Parse<FlightClassType>(source.CabinClassCode)));
    }
}
