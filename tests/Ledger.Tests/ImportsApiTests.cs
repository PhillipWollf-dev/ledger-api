using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Tests;

public class ImportsApiTests(LedgerApi api) : ApiTest(api)
{
    private const string Header = "date,description,debit,credit,amount\n";

    private Task<HttpResponseMessage> Upload(string csv, HttpClient? client = null) =>
        Upload(Encoding.UTF8.GetBytes(csv), client);

    private Task<HttpResponseMessage> Upload(byte[] file, HttpClient? client = null) =>
        (client ?? Client).PostAsync(
            "/api/imports", new MultipartFormDataContent { { new ByteArrayContent(file), "file", "entries.csv" } });

    /// <summary>Makes accounts 1000 (Checking), 4000 (Salary) and 5000 (Rent).</summary>
    private async Task<(AccountResponse Checking, AccountResponse Salary, AccountResponse Rent)> Accounts(HttpClient? client = null)
    {
        async Task<AccountResponse> Make(string code, string name, string type) => await Read<AccountResponse>(
            await (client ?? Client).PostAsJsonAsync("/api/accounts", new { code, name, type }), HttpStatusCode.Created);
        return (await Make("1000", "Checking", "Asset"), await Make("4000", "Salary", "Income"), await Make("5000", "Rent", "Expense"));
    }

    private async Task<JournalEntryPage> Entries() =>
        (await Client.GetFromJsonAsync<JournalEntryPage>("/api/journal-entries", LedgerApi.Json))!;

    private async Task<string[]> Problems(string csv)
    {
        var problem = await Read<ProblemDetails>(await Upload(csv), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(0, (await Entries()).TotalCount);
        return ((JsonElement)problem.Extensions["problems"]!).Deserialize<string[]>()!;
    }

    [Fact]
    public async Task Imports_every_row()
    {
        var (checking, salary, rent) = await Accounts();
        var import = await Read<ImportResponse>(await Upload(
            Header
            + "2026-01-01,January salary,1000,4000,3000\n"
            + "2026-01-02,\"Rent, \"\"flat 2\"\"\",5000,1000,1200.50\n"), HttpStatusCode.Created);

        Assert.Equal(2, import.EntryCount);
        Assert.Equal(1799.50m, await Balance(checking, "2026-01-31"));
        Assert.Equal(3000m, await Balance(salary, "2026-01-31"));
        Assert.Equal(1200.50m, await Balance(rent, "2026-01-31"));
        var entries = (await Entries()).Items;
        Assert.Equal(["Rent, \"flat 2\"", "January salary"], entries.Select(e => e.Description));
        Assert.All(entries, e => Assert.Equal(import.Id, e.ImportId));
    }

    [Fact]
    public async Task Accepts_what_Excel_saves()
    {
        await Accounts();
        // A byte-order mark, Windows line endings, other column order and case, an extra column, no last newline.
        var csv = "Amount,Date,Description,Notes,Debit,Credit\r\n1200,2026-01-02,Café rent,x,5000,1000\r\n\r\n5,2026-01-03,Fee,,5000,1000";
        await Read<ImportResponse>(await Upload([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(csv)]), HttpStatusCode.Created);
        Assert.Equal(["Fee", "Café rent"], (await Entries()).Items.Select(e => e.Description));
    }

    [Fact]
    public async Task Any_bad_row_imports_nothing_and_every_bad_row_is_named()
    {
        await Accounts();
        var problems = await Problems(Header
            + "2026-01-01,Good,5000,1000,1\n"
            + "01/02/2026,Date,5000,1000,1\n"
            + "2026-01-01,Thousands,5000,1000,\"1,200.00\"\n"
            + "2026-01-01,Negative,5000,1000,-5\n"
            + "2026-01-01,Too exact,5000,1000,1.005\n"
            + "2026-01-01,No such code,9999,1000,1\n"
            + "2026-01-01,Same,1000,1000,1\n"
            + "2026-01-01,,5000,1000,1\n"
            + "2026-01-01,Short row,5000\n"
            + "2026-02-30,No such day,5000,1000,1\n"
            + "2026-01-01,A \"quote\" here,5000,1000,1\n");
        Assert.Equal(
            [
                "Line 3: date must look like 2026-01-31.",
                "Line 4: amount must look like 1200.50, with no commas, currency or minus sign.",
                "Line 5: amount must look like 1200.50, with no commas, currency or minus sign.",
                "Line 6: Amounts can have at most 2 decimal places.",
                "Line 7: debit: you have no account with that code.",
                "Line 8: The debit and credit accounts must be different.",
                "Line 9: description is missing.",
                "Line 10: amount is missing.",
                "Line 11: date must look like 2026-01-31.",
                "Line 12: a quotation mark is in the wrong place.",
            ], problems);
    }

    [Fact]
    public async Task Problem_list_is_cut_at_20()
    {
        await Accounts();
        Assert.Equal(20, (await Problems(Header + string.Concat(Enumerable.Repeat("x,x,x,x,x\n", 30)))).Length);
    }

    [Theory]
    [InlineData("", "The file is empty.")]
    [InlineData(Header, "The file has no rows.")]
    [InlineData("date,description,amount\n2026-01-01,x,1\n", "Missing: debit, credit.")]
    [InlineData("date,a \"quote\" here,description,debit,credit,amount\n", "quotation mark")]
    [InlineData(Header + "2026-01-01,nul\0,5000,1000,1\n", "Nothing was imported.")]
    [InlineData(Header + "2026-01-01,x,50\000,1000,1\n", "Nothing was imported.")]
    public async Task Unreadable_file_is_422(string csv, string expected)
    {
        await Accounts();
        Assert.Contains(expected, (await Read<ProblemDetails>(await Upload(csv), HttpStatusCode.UnprocessableEntity)).Detail);
    }

    [Fact]
    public async Task File_that_is_not_utf8_is_422()
    {
        await Accounts();
        var response = await Upload(Encoding.Latin1.GetBytes(Header + "2026-01-01,Café,5000,1000,1\n"));
        Assert.Contains("UTF-8", (await Read<ProblemDetails>(response, HttpStatusCode.UnprocessableEntity)).Detail);
    }

    [Fact]
    public async Task Same_file_many_times_at_once_is_imported_once()
    {
        var (_, _, rent) = await Accounts();
        var csv = Header + "2026-01-01,Rent,5000,1000,10\n2026-01-01,Rent,5000,1000,10\n"; // equal rows are both real
        var responses = await Collide("Imports", 5, _ => Upload(csv));
        var ids = new HashSet<Guid>();
        foreach (var response in responses) ids.Add((await Read<ImportResponse>(response, HttpStatusCode.Created)).Id);
        ids.Add((await Read<ImportResponse>(await Upload(csv), HttpStatusCode.Created)).Id); // and again later

        Assert.Single(ids);
        Assert.Single(responses, r => !r.Headers.Contains("Idempotency-Replayed"));
        Assert.Equal(20m, await Balance(rent, "2026-01-01"));
    }

    [Fact]
    public async Task Two_users_can_import_the_same_file_into_their_own_books()
    {
        var (_, _, rent) = await Accounts();
        var (other, _) = await SignInAsNewUser();
        await Accounts(other);
        var csv = Header + "2026-01-01,Rent,5000,1000,10\n";
        await Read<ImportResponse>(await Upload(csv), HttpStatusCode.Created);
        var theirs = await Upload(csv, other);
        await Read<ImportResponse>(theirs, HttpStatusCode.Created);
        Assert.False(theirs.Headers.Contains("Idempotency-Replayed"));
        Assert.Equal(10m, await Balance(rent, "2026-01-01"));
    }

    [Fact]
    public async Task Largest_file_works_and_one_more_row_does_not()
    {
        var (_, _, rent) = await Accounts();
        var rows = string.Concat(Enumerable.Repeat("2026-01-01,Rent,5000,1000,0.01\n", 5_000));
        await Read<ProblemDetails>(await Upload(Header + rows + "2026-01-01,Rent,5000,1000,0.01\n"), HttpStatusCode.UnprocessableEntity);
        await Read<ImportResponse>(await Upload(Header + rows), HttpStatusCode.Created);
        Assert.Equal(50m, await Balance(rent, "2026-01-01"));
    }

    [Fact]
    public async Task Too_big_is_413_and_no_file_is_400()
    {
        await Read<ProblemDetails>(await Upload(new byte[1_000_001]), HttpStatusCode.RequestEntityTooLarge);
        await Read<ProblemDetails>(
            await Client.PostAsync("/api/imports", new MultipartFormDataContent { { new StringContent("x"), "other" } }),
            HttpStatusCode.BadRequest);
    }
}
