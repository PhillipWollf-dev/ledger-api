using System.ComponentModel.DataAnnotations;

namespace Ledger.Api.Contracts;

public record RegisterRequest
{
    [EmailAddress, MaxLength(254)]
    public required string Email { get; init; }

    /// <summary>12-128 characters. Length beats forced symbols, so there are no other rules.</summary>
    [MinLength(12), MaxLength(128)]
    public required string Password { get; init; }
}

public record LoginRequest
{
    [MaxLength(254)]
    public required string Email { get; init; }

    [MaxLength(128)]
    public required string Password { get; init; }
}

public record UserResponse(Guid Id, string Email);

/// <summary>Send it back on every request as "Authorization: Bearer {accessToken}".</summary>
public record TokenResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAt);
