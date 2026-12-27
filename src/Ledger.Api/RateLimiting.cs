using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Ledger.Api;

/// <summary>The "RateLimits" section of the configuration, with its defaults.</summary>
public class RateLimits
{
    /// <summary>Per caller, over every endpoint together.</summary>
    public int RequestsPerMinute { get; init; } = 120;
    /// <summary>Register and login, per IP address. Slows down guessing passwords for many accounts.</summary>
    public int AuthPerMinute { get; init; } = 10;
    /// <summary>Per user. One import can mean thousands of rows.</summary>
    public int ImportsPerMinute { get; init; } = 5;
}

/// <summary>Counts are kept in memory, so with several servers each one allows the full amount.</summary>
public static class RateLimiting
{
    public const string Auth = "auth", Imports = "imports";

    public static void AddLedgerRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var limits = configuration.GetSection("RateLimits").Get<RateLimits>() ?? new RateLimits();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                    context.HttpContext.Response.Headers.RetryAfter =
                        Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(
                c => PerMinute(Caller(c), limits.RequestsPerMinute));
            o.AddPolicy(Auth, c => PerMinute(IpAddress(c), limits.AuthPerMinute));
            o.AddPolicy(Imports, c => PerMinute(Caller(c), limits.ImportsPerMinute));
        });
    }

    private static RateLimitPartition<string> PerMinute(string key, int limit) =>
        RateLimitPartition.GetFixedWindowLimiter(
            key, _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1) });

    /// <summary>The user if signed in, so people sharing an IP address don't use up each other's limit.</summary>
    private static string Caller(HttpContext context) =>
        context.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value ?? IpAddress(context);

    private static string IpAddress(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
