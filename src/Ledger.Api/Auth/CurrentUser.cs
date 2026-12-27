using Microsoft.IdentityModel.JsonWebTokens;

namespace Ledger.Api.Auth;

/// <summary>Who is making this request, taken from their verified token.</summary>
public class CurrentUser(IHttpContextAccessor http)
{
    /// <summary>Null when nobody is signed in.</summary>
    public Guid? Id =>
        Guid.TryParse(http.HttpContext?.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var id) ? id : null;

    /// <summary>For code that writes data, which must always have an owner.</summary>
    public Guid RequiredId => Id ?? throw new InvalidOperationException("No user is signed in.");
}
