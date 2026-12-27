using Microsoft.IdentityModel.JsonWebTokens;

namespace Ledger.Api.Auth;

/// <summary>
/// Whose books this scope works on. For a request, that's the user in the verified
/// token. The background job has no request, so it says who it's working for.
/// </summary>
public class CurrentUser(IHttpContextAccessor http)
{
    private Guid? _actingAs;

    /// <summary>Null when nobody is signed in.</summary>
    public Guid? Id => _actingAs ?? (
        Guid.TryParse(http.HttpContext?.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var id) ? id : null);

    /// <summary>For background work only. A request can never become someone else.</summary>
    public void ActAs(Guid userId)
    {
        if (http.HttpContext is not null)
            throw new InvalidOperationException("A request can only act as the user in its token.");
        _actingAs = userId;
    }

    /// <summary>For code that writes data, which must always have an owner.</summary>
    public Guid RequiredId => Id ?? throw new InvalidOperationException("No user is signed in.");
}
