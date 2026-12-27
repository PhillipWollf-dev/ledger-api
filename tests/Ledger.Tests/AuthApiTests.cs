using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Ledger.Api.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Ledger.Tests;

public class AuthApiTests(LedgerApi api) : ApiTest(api)
{
    private static string NewEmail() => $"{Guid.NewGuid():N}@example.com";

    private Task<HttpResponseMessage> Register(string email, string password = Password) =>
        Client.PostAsJsonAsync("/api/auth/register", new { email, password });

    private Task<HttpResponseMessage> Login(string email, string password = Password) =>
        Client.PostAsJsonAsync("/api/auth/login", new { email, password });

    [Fact]
    public async Task Every_endpoint_except_login_and_register_needs_a_token()
    {
        // Reads the app's real route table, so an endpoint added later is covered too.
        var endpoints = Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(method => (Method: method, Path: "/" + e.RoutePattern.RawText!.TrimStart('/'))))
            .Where(e => e.Path.StartsWith("/api/"))
            .ToList();

        var anonymous = Api.CreateClient();
        var open = new List<string>();
        foreach (var (method, path) in endpoints)
        {
            var url = path.Replace("{id:guid}", Guid.NewGuid().ToString());
            var response = await anonymous.SendAsync(new(new HttpMethod(method), url));
            if (response.StatusCode != HttpStatusCode.Unauthorized) open.Add($"{method} {path}");
        }

        Assert.Equal(["POST /api/auth/login", "POST /api/auth/register"], open.Order());
        Assert.True(endpoints.Count > open.Count);
    }

    [Fact]
    public async Task Password_is_stored_only_as_a_hash()
    {
        await using var connection = new NpgsqlConnection(Api.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """SELECT "PasswordHash" FROM "AspNetUsers" WHERE "Id" = $1""", connection);
        command.Parameters.Add(new() { Value = User.Id });
        var hash = (string)(await command.ExecuteScalarAsync())!;
        Assert.True(hash.Length > 60);
        Assert.DoesNotContain(Password, hash);
    }

    [Fact]
    public async Task Email_can_only_be_used_once_whatever_its_case()
    {
        var problem = await Read<ProblemDetails>(await Register(User.Email.ToUpperInvariant()), HttpStatusCode.Conflict);
        Assert.Equal("This email already has an account.", problem.Detail);
    }

    [Fact]
    public async Task Registering_the_same_email_many_times_at_once_creates_one_user()
    {
        var email = NewEmail();
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Register(email)));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Theory]
    [InlineData("not-an-email", Password)]
    [InlineData("short@example.com", "11 letters!")]
    public async Task Bad_registration_is_400(string email, string password) =>
        await Read<ProblemDetails>(await Register(email, password), HttpStatusCode.BadRequest);

    [Fact]
    public async Task Odd_characters_in_an_email_never_crash_the_server()
    {
        await Read<ProblemDetails>(await Register("nul\0@example.com"), HttpStatusCode.UnprocessableEntity);
        await Read<ProblemDetails>(await Login("nul\0@example.com"), HttpStatusCode.Unauthorized);
        await Read<UserResponse>(await Register($"o'brien+tag{Guid.NewGuid():N}@example.com"), HttpStatusCode.Created);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_get_the_same_answer()
    {
        var wrong = await Read<ProblemDetails>(await Login(User.Email, "not the password"), HttpStatusCode.Unauthorized);
        var unknown = await Read<ProblemDetails>(await Login(NewEmail()), HttpStatusCode.Unauthorized);
        Assert.Equal((wrong.Title, wrong.Detail), (unknown.Title, unknown.Detail));
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account()
    {
        for (var i = 0; i < 5; i++) await Login(User.Email, "not the password");
        await Read<ProblemDetails>(await Login(User.Email), HttpStatusCode.Unauthorized); // the right password
    }

    [Theory]
    [InlineData("valid", true)] // proves the forged tokens below fail for the reason they claim
    [InlineData("expired", false)]
    [InlineData("wrong key", false)]
    [InlineData("wrong issuer", false)]
    [InlineData("wrong audience", false)]
    [InlineData("other algorithm", false)]
    [InlineData("unsigned", false)]
    public async Task Only_a_token_we_signed_and_that_is_still_valid_works(string kind, bool accepted)
    {
        var key = kind == "wrong key" ? "another-key-that-is-also-long-enough-123456789" : LedgerApi.JwtKey;
        var algorithm = kind == "other algorithm" ? SecurityAlgorithms.HmacSha384 : SecurityAlgorithms.HmacSha256;
        var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));

        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = kind == "wrong issuer" ? "someone-else" : "ledger-api",
            Audience = kind == "wrong audience" ? "another-app" : "ledger-api",
            Expires = kind == "expired" ? now.AddMinutes(-5) : now.AddMinutes(5),
            Subject = new ClaimsIdentity([new Claim("sub", User.Id.ToString())]),
            SigningCredentials = kind == "unsigned" ? null : new SigningCredentials(signingKey, algorithm),
        });

        var client = Api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.GetAsync("/api/accounts");
        Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
