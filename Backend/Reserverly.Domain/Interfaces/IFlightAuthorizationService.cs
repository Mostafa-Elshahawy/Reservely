using Reserverly.Domain.Constants;
using Reservely.Inventory.Domain.Entities;

namespace Reserverly.Domain.Interfaces;

public interface IFlightAuthorizationService 
{
    bool Authorize(Flight flight, ResourceOperation resourceOperation);
}
