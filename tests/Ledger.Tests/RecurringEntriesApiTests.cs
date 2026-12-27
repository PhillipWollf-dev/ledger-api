using System.Net;
using System.Net.Http.Json;
using Ledger.Api.Auth;
using Ledger.Api.Background;
using Ledger.Api.Contracts;
using Ledger.Api.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ledger.Tests;

public class RecurringEntriesApiTests(LedgerApi api) : ApiTest(api)
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private RecurringEntryPoster Poster => Api.Services.GetRequiredService<RecurringEntryPoster>();

    private Task<HttpResponseMessage> Send(object body, string? key = null) =>
        Client.SendAsync(new(HttpMethod.Post, "/api/recurring-entries")
        {
            Headers = { { "Idempotency-Key", key ?? Guid.NewGuid().ToString() } },
            Content = JsonContent.Create(body),
        });

    private static object Weekly(AccountResponse debit, AccountResponse credit, DateOnly start, decimal amount = 10m) =>
        new { description = "Gym", debitAccountId = debit.Id, creditAccountId = credit.Id, amount, frequency = "Weekly", startDate = start };

    /// <summary>A weekly 10.00 from <paramref name="start"/>, between two new accounts.</summary>
    private async Task<(RecurringEntryResponse Schedule, AccountResponse Expense)> NewSchedule(DateOnly start)
    {
        var (gym, checking) = (await CreateAccount(AccountType.Expense), await CreateAccount(AccountType.Asset));
        return (await Read<RecurringEntryResponse>(await Send(Weekly(gym, checking, start)), HttpStatusCode.Created), gym);
    }

    private async Task<RecurringEntryResponse> Get(Guid id) =>
        (await Client.GetFromJsonAsync<RecurringEntryResponse>($"/api/recurring-entries/{id}", LedgerApi.Json))!;

    private async Task<IReadOnlyList<JournalEntryResponse>> Entries() =>
        (await Client.GetFromJsonAsync<JournalEntryPage>("/api/journal-entries?pageSize=100", LedgerApi.Json))!.Items;

    [Fact]
    public async Task Posts_every_missed_date_once_and_then_waits_for_the_next()
    {
        // As if the app had been off for two weeks.
        var (schedule, gym) = await NewSchedule(Today.AddDays(-14));
        await Poster.PostDueAsync(Today, default);
        await Poster.PostDueAsync(Today, default); // nothing new is due

        var entries = await Entries();
        Assert.Equal([Today, Today.AddDays(-7), Today.AddDays(-14)], entries.Select(e => e.Date));
        Assert.All(entries, e => Assert.Equal((schedule.Id, "Gym"), (e.RecurringEntryId, e.Description)));
        Assert.Equal(30m, await Balance(gym, "9999-12-31"));

        var after = await Get(schedule.Id);
        Assert.Equal((3, Today.AddDays(7)), (after.PostedCount, after.NextDate));
    }

    [Fact]
    public async Task Nothing_is_posted_early()
    {
        await NewSchedule(Today.AddDays(1));
        await Poster.PostDueAsync(Today, default);
        Assert.Empty(await Entries());
    }

    [Fact]
    public async Task Several_servers_running_the_job_at_once_post_one_entry()
    {
        var (schedule, gym) = await NewSchedule(Today);
        var posted = await Collide("JournalEntries", 4, _ => Poster.PostDueAsync(Today, default));

        Assert.Equal(1, posted.Sum());
        Assert.Single(await Entries());
        Assert.Equal(10m, await Balance(gym, "9999-12-31"));
        Assert.Equal(1, (await Get(schedule.Id)).PostedCount);
    }

    [Fact]
    public async Task Stopping_at_the_same_moment_as_the_job_always_stops_it()
    {
        for (var round = 0; round < 5; round++) // either one can win, so try a few times
        {
            var (schedule, _) = await NewSchedule(Today);
            await Collide<object>("RecurringEntries", 2, async i => i == 0
                ? await Poster.PostDueAsync(Today, default)
                : await Read<RecurringEntryResponse>(
                    await Client.PostAsync($"/api/recurring-entries/{schedule.Id}/stop", null), HttpStatusCode.OK));

            var after = await Get(schedule.Id);
            Assert.Null(after.NextDate);
            Assert.NotNull(after.StoppedAt);
            Assert.Equal(after.PostedCount, (await Entries()).Count(e => e.RecurringEntryId == schedule.Id));
        }
    }

    [Fact]
    public async Task Stopped_schedule_posts_nothing_more_and_keeps_what_it_posted()
    {
        var (schedule, _) = await NewSchedule(Today);
        await Poster.PostDueAsync(Today, default);
        var url = $"/api/recurring-entries/{schedule.Id}/stop";
        var stopped = await Read<RecurringEntryResponse>(await Client.PostAsync(url, null), HttpStatusCode.OK);
        var again = await Read<RecurringEntryResponse>(await Client.PostAsync(url, null), HttpStatusCode.OK);
        await Poster.PostDueAsync(Today.AddDays(30), default);

        Assert.Equal(stopped, again);
        Assert.Single(await Entries());
        var log = await Client.GetFromJsonAsync<AuditLogPage>($"/api/audit-log?entityId={schedule.Id}", LedgerApi.Json);
        Assert.Equal([AuditAction.RecurringStopped, AuditAction.RecurringCreated], log!.Items.Select(e => e.Action));
    }

    [Fact]
    public async Task One_broken_schedule_does_not_block_the_others()
    {
        var (broken, _) = await NewSchedule(Today.AddDays(-1)); // due first
        var (healthy, _) = await NewSchedule(Today);
        await using (var connection = new NpgsqlConnection(Api.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                """UPDATE "RecurringEntries" SET "Amount" = -1 WHERE "Id" = $1""", connection);
            command.Parameters.Add(new() { Value = broken.Id });
            await command.ExecuteNonQueryAsync();
        }

        await Poster.PostDueAsync(Today, default);

        Assert.Equal(healthy.Id, Assert.Single(await Entries()).RecurringEntryId);
        Assert.Equal(0, (await Get(broken.Id)).PostedCount);
        await Client.PostAsync($"/api/recurring-entries/{broken.Id}/stop", null); // tidy up for other tests
    }

    [Fact]
    public async Task Worker_posts_as_soon_as_the_app_starts()
    {
        await NewSchedule(Today);
        using var worker = ActivatorUtilities.CreateInstance<RecurringEntryWorker>(Api.Services);
        await worker.StartAsync(default);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while ((await Entries()).Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(50);
        await worker.StopAsync(default);
        Assert.Single(await Entries());
    }

    [Fact]
    public async Task Creating_with_the_same_key_at_once_makes_one_schedule()
    {
        var (gym, checking) = (await CreateAccount(AccountType.Expense), await CreateAccount(AccountType.Asset));
        var body = Weekly(gym, checking, Today.AddDays(9));
        var responses = await Collide("RecurringEntries", 5, _ => Send(body, "one"));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Single(responses, r => !r.Headers.Contains("Idempotency-Replayed"));
        Assert.Single((await Client.GetFromJsonAsync<List<RecurringEntryResponse>>("/api/recurring-entries", LedgerApi.Json))!);

        await Read<ProblemDetails>(
            await Send(Weekly(gym, checking, Today.AddDays(9), 11m), "one"), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Another_users_account_is_refused()
    {
        var (mine, theirs) = (await CreateAccount(AccountType.Expense), await CreateAccount(AccountType.Asset));
        var (stranger, _) = await SignInAsNewUser();
        var response = await stranger.SendAsync(new(HttpMethod.Post, "/api/recurring-entries")
        {
            Headers = { { "Idempotency-Key", "1" } },
            Content = JsonContent.Create(Weekly(mine, theirs, Today)),
        });
        Assert.Contains("No such account", (await Read<ProblemDetails>(response, HttpStatusCode.UnprocessableEntity)).Detail);
    }

    [Fact]
    public void A_request_can_never_act_as_another_user()
    {
        var duringRequest = new CurrentUser(new HttpContextAccessor { HttpContext = new DefaultHttpContext() });
        Assert.Throws<InvalidOperationException>(() => duringRequest.ActAs(Guid.NewGuid()));
    }
}
