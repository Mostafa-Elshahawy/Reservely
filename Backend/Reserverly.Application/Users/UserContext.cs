using Microsoft.AspNetCore.Http;

namespace Reserverly.Application.Users;

public interface IUserContext
{
    CurrentUser? GetCurrentUser();
}
public class UserContext(IHttpContextAccessor httpContextAccessor) : IUserContext
{
    public CurrentUser? GetCurrentUser()
    {
        var user = httpContextAccessor?.HttpContext?.User;
        if (user == null)
        {
            throw new InvalidOperationException("User context is not present");
        }

        if (user.Identity == null || !user.Identity.IsAuthenticated)
        {
            return null;
        }

        var userId = user.FindFirst("sub")!.Value;
        var email = user.FindFirst("email")!.Value;
        var roles = user.Claims.Where(c => c.Type == "role")!.Select(c => c.Value);

        return new CurrentUser(userId, email, roles);
    }
}

