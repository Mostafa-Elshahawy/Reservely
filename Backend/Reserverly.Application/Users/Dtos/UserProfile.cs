using AutoMapper;
using Reservely.Auth.Domain.Entities;
using Reserverly.Application.Users.Commands.Auth;

namespace Reserverly.Application.Users.Dtos;

public class UserProfile : Profile
{
    public UserProfile()
    {
        CreateMap<User, UserDto>();

        CreateMap<RegisterUserCommand, User>();
    }
}
