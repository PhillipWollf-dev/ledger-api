using Microsoft.AspNetCore.Identity;

namespace Ledger.Api.Auth;

/// <summary>
/// A person who can sign in. Identity supplies the columns we need: email, a
/// salted password hash (never the password), and the failed-login counter.
/// </summary>
public class AppUser : IdentityUser<Guid>;
