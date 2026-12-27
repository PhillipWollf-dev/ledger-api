using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Ledger.Api.Auth;

/// <summary>The "Jwt" section of the configuration.</summary>
public class JwtOptions
{
    /// <summary>
    /// The secret that signs tokens. Anyone who has it can sign in as anyone,
    /// so it's never committed: use user-secrets locally and an environment
    /// variable (Jwt__Key) in production.
    /// </summary>
    public string? Key { get; init; }
    public string Issuer { get; init; } = "ledger-api";
    public string Audience { get; init; } = "ledger-api";
    public int LifetimeMinutes { get; init; } = 60;

    public static JwtOptions Load(IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();

        if (string.IsNullOrEmpty(options.Key) && environment.IsDevelopment())
        {
            // Nothing to set up on your own machine. The catch: a new key each
            // start, so restarting the app signs everyone out.
            options = new JwtOptions
            {
                Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                Issuer = options.Issuer,
                Audience = options.Audience,
                LifetimeMinutes = options.LifetimeMinutes,
            };
        }

        // Refuse to start rather than run with a missing or guessable key.
        if (options.Key is null || Encoding.UTF8.GetByteCount(options.Key) < 32)
            throw new InvalidOperationException("Jwt:Key must be set to at least 32 random characters.");
        if (options.LifetimeMinutes <= 0)
            throw new InvalidOperationException("Jwt:LifetimeMinutes must be more than 0.");
        return options;
    }

    public SymmetricSecurityKey SigningKey => new(Encoding.UTF8.GetBytes(Key!));

    /// <summary>What a token must satisfy before we believe it.</summary>
    public TokenValidationParameters ValidationParameters => new()
    {
        ValidIssuer = Issuer,
        ValidAudience = Audience,
        IssuerSigningKey = SigningKey,
        // Only the algorithm we sign with, so a token can't choose a weaker one.
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ClockSkew = TimeSpan.FromSeconds(30),
    };
}
