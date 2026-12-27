using Ledger.Api.Contracts;
using Ledger.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Ledger.Api.Controllers;

/// <summary>The only endpoints that work without a token (see the fallback policy in Program.cs).</summary>
[ApiController]
[AllowAnonymous]
[EnableRateLimiting(RateLimiting.Auth)]
[Route("api/auth")]
[Produces("application/json")]
public class AuthController(AuthService auth) : ControllerBase
{
    [HttpPost("register")]
    [EndpointSummary("Create a user. Then log in to get a token")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserResponse>> Register(RegisterRequest request)
    {
        var user = await auth.RegisterAsync(request);
        return user is null
            ? Problem(statusCode: StatusCodes.Status409Conflict, detail: "This email already has an account.")
            : StatusCode(StatusCodes.Status201Created, new UserResponse(user.Id, user.Email!));
    }

    [HttpPost("login")]
    [EndpointSummary("Get an access token")]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<TokenResponse>> Login(LoginRequest request)
    {
        var token = await auth.LoginAsync(request);
        // One message for every failure, so it doesn't reveal which emails exist or are locked.
        return token is null
            ? Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                detail: "Incorrect email or password. Several wrong attempts lock the account for 5 minutes.")
            : token;
    }
}
