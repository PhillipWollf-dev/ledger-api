using System.Net;
using System.Net.Http.Json;
using System.Text;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Tests;

public class AccountsApiTests(LedgerApi api) : ApiTest(api)
{
    [Fact]
    public async Task Created_account_can_be_fetched_and_listed()
    {
        var created = await CreateAccount(AccountType.Liability, "  Credit card  ");
        Assert.Equal("Credit card", created.Name);

        // Compared field by field: PostgreSQL keeps microseconds, .NET keeps 100 ns.
        var fetched = await Client.GetFromJsonAsync<AccountResponse>($"/api/accounts/{created.Id}", LedgerApi.Json);
        Assert.Equal((created.Id, created.Code, created.Type), (fetched!.Id, fetched.Code, fetched.Type));

        var all = await Client.GetFromJsonAsync<List<AccountResponse>>("/api/accounts", LedgerApi.Json);
        Assert.Contains(all!, a => a.Id == created.Id);
    }

    [Fact]
    public async Task Same_code_sent_many_times_at_once_creates_one_account()
    {
        var body = new { code = NewCode(), name = "Checking", type = "Asset" };
        var responses = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => Client.PostAsJsonAsync("/api/accounts", body)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Theory]
    [InlineData("""{ "code": "x", "name": "No type" }""")]
    [InlineData("""{ "code": "x", "name": "Unknown type", "type": "Savings" }""")]
    [InlineData("""{ "code": "x", "name": "Numeric type", "type": 0 }""")]
    [InlineData("""{ "code": null, "name": "Null code", "type": "Asset" }""")]
    [InlineData("not json")]
    public async Task Malformed_request_is_400(string json)
    {
        var response = await Client.PostAsync(
            "/api/accounts", new StringContent(json, Encoding.UTF8, "application/json"));
        await Read<ProblemDetails>(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Blank_name_is_422() =>
        await Read<ProblemDetails>(
            await Client.PostAsJsonAsync("/api/accounts", new { code = NewCode(), name = "  ", type = "Asset" }),
            HttpStatusCode.UnprocessableEntity);

    [Fact]
    public async Task Unknown_account_is_404()
    {
        await Read<ProblemDetails>(await Client.GetAsync($"/api/accounts/{Guid.NewGuid()}"), HttpStatusCode.NotFound);
        await Read<ProblemDetails>(
            await Client.GetAsync($"/api/accounts/{Guid.NewGuid()}/balance"), HttpStatusCode.NotFound);
    }
}
