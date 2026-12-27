using Ledger.Api.Auth;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ledger.Api.Services;

public class AuthService(UserManager<AppUser> users, SignInManager<AppUser> signIn, TokenService tokens)
{
    /// <returns>The new user, or null if the email already has an account.</returns>
    public async Task<AppUser?> RegisterAsync(RegisterRequest request)
    {
        var email = Text.Clean(request.Email, "An email", 254);
        var user = new AppUser { Id = Guid.CreateVersion7(), Email = email, UserName = email };
        IdentityResult result;
        try
        {
            result = await users.CreateAsync(user, request.Password);
        }
        // Identity checks for a duplicate first, but two requests at the same
        // moment can both pass that check. The unique index stops the second.
        catch (DbUpdateException e) when (
            e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return null;
        }

        if (result.Succeeded) return user;
        if (result.Errors.Any(e => e.Code is nameof(IdentityErrorDescriber.DuplicateEmail)
                or nameof(IdentityErrorDescriber.DuplicateUserName)))
            return null;
        throw new LedgerRuleException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    /// <returns>A token, or null if the sign-in failed for any reason.</returns>
    public async Task<TokenResponse?> LoginAsync(LoginRequest request)
    {
        // A NUL can't be in a stored email, and PostgreSQL refuses to search for one.
        var user = request.Email.Contains('\0') ? null : await users.FindByEmailAsync(request.Email.Trim());
        if (user is null)
        {
            // Hash anyway. Otherwise an unknown email answers faster than a wrong
            // password, and the timing reveals who has an account.
            users.PasswordHasher.HashPassword(new AppUser(), request.Password);
            return null;
        }

        // Counts failures: 5 wrong passwords lock the account for 5 minutes.
        var result = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        return result.Succeeded ? tokens.CreateToken(user) : null;
    }
}
