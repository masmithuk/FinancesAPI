using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Finance_API.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Finance_API.Tests;

public sealed class AccountDeletionTests : IAsyncLifetime
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private FinanceApiFactory factory = null!;
    private HttpClient client = null!;
    private static DateTime Today => DateTime.UtcNow.Date;

    public async Task InitializeAsync()
    {
        await connection.OpenAsync();
        factory = new FinanceApiFactory(connection);
        client = factory.CreateClient();
        await SignInAsync("owner");
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await factory.DisposeAsync();
        await connection.DisposeAsync();
    }

    private async Task SignInAsync(string name)
    {
        await client.PostAsJsonAsync("/api/auth/register", new { UserName = name, Email = $"{name}@example.com", Password = "P@ssword1" });
        var login = await (await client.PostAsJsonAsync("/api/auth/login", new { UserName = name, Password = "P@ssword1" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.GetProperty("token").GetString());
    }

    private async Task<Guid> PostForIdAsync(string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode, $"{url} -> {response.StatusCode}");
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task<Guid> AccountAsync(string name) => PostForIdAsync("/api/accounts", new { Name = name });
    private Task<Guid> PotAsync(Guid account, string name = "Car") => PostForIdAsync($"/api/accounts/{account}/pots", new { Name = name });
    private Task<Guid> ContributeAsync(Guid pot, Guid from, decimal amount) =>
        PostForIdAsync($"/api/pots/{pot}/contributions", new { AccountId = from, Amount = amount, Date = Today });
    private Task<Guid> ScheduleAsync(Guid account, string name, decimal amount, bool income) =>
        PostForIdAsync($"/api/accounts/{account}/schedules", new { Name = name, Amount = amount, StartDate = Today.AddDays(1), Frequency = 2, IsIncome = income });

    private Task<HttpResponseMessage> DeleteAsync(Guid account) => client.DeleteAsync($"/api/accounts/{account}");

    private async Task<decimal> TotalAsync(Guid account) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/accounts/{account}/balances"))
            .EnumerateArray().Sum(item => item.GetProperty("amount").GetDecimal());

    private async Task<T> DbAsync<T>(Func<FinanceDbContext, Task<T>> query)
    {
        using var scope = factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<FinanceDbContext>());
    }

    [Fact]
    public async Task Delete_HidesAccountAndItsData()
    {
        var account = await AccountAsync("Old");
        await PostForIdAsync($"/api/accounts/{account}/balances", new { Date = Today, Amount = 10m });
        await ScheduleAsync(account, "Rent", 500m, false);
        var pot = await PotAsync(account);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(account)).StatusCode);

        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/accounts")).EnumerateArray());
        foreach (var url in new[]
        {
            $"/api/accounts/{account}", $"/api/accounts/{account}/balances", $"/api/accounts/{account}/schedules",
            $"/api/accounts/{account}/occurrences", $"/api/accounts/{account}/pots", $"/api/accounts/{account}/forecast",
            $"/api/pots/{pot}/goals"
        })
            Assert.Equal((url, HttpStatusCode.NotFound), (url, (await client.GetAsync(url)).StatusCode));

        Assert.Equal(1, await DbAsync(db => db.Accounts.IgnoreQueryFilters().CountAsync()));
        Assert.Equal(1, await DbAsync(db => db.Balances.IgnoreQueryFilters().CountAsync()));
        Assert.Equal(1, await DbAsync(db => db.ScheduledItems.IgnoreQueryFilters().CountAsync()));
        Assert.Equal(1, await DbAsync(db => db.Pots.IgnoreQueryFilters().CountAsync()));
    }

    [Fact]
    public async Task Delete_RemovesAccountFromPaydayPlanAndOverview()
    {
        var keep = await AccountAsync("Keep");
        var gone = await AccountAsync("Gone");
        await ScheduleAsync(keep, "Pay", 2000m, true);
        await ScheduleAsync(gone, "Gym", 321m, false);
        await PostForIdAsync($"/api/accounts/{gone}/balances", new { Date = Today, Amount = 4321m });

        await DeleteAsync(gone);

        foreach (var url in new[] { "/api/payday-plan", "/api/financialoverview" })
        {
            var response = await client.GetAsync(url);
            Assert.Equal((url, HttpStatusCode.OK), (url, response.StatusCode));
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(gone.ToString(), body);
            Assert.DoesNotContain("321", System.Text.RegularExpressions.Regex.Replace(body, "[0-9a-f]{8}-[0-9a-f-]{27}", ""));
        }
    }

    [Fact]
    public async Task Delete_BlocksNewRecords()
    {
        var keep = await AccountAsync("Keep");
        var gone = await AccountAsync("Gone");
        await DeleteAsync(gone);

        var balance = await client.PostAsJsonAsync($"/api/accounts/{gone}/balances", new { Date = Today, Amount = 1m });
        var from = await client.PostAsJsonAsync("/api/transfers", new { FromAccountId = gone, ToAccountId = keep, Amount = 1m });
        var to = await client.PostAsJsonAsync("/api/transfers", new { FromAccountId = keep, ToAccountId = gone, Amount = 1m });

        Assert.All(new[] { balance, from, to }, response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));
    }

    [Fact]
    public async Task Delete_AnotherUsersAccount_Returns404()
    {
        var account = await AccountAsync("Mine");
        await SignInAsync("intruder");
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(account)).StatusCode);
        await SignInAsync("owner");
        Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/accounts")).EnumerateArray());
    }

    [Fact]
    public async Task Delete_SpendingAccount_ResetsRole()
    {
        var account = await AccountAsync("Fun");
        await client.PutAsJsonAsync($"/api/accounts/{account}/plan-settings", new { Role = "spending" });
        await DeleteAsync(account);
        var stored = await DbAsync(db => db.Accounts.IgnoreQueryFilters().SingleAsync(a => a.Id == account));
        Assert.Equal("everyday", stored.Role);
    }

    private async Task<decimal[]> PreviewAsync(Guid account) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/accounts/{account}/deletion-preview"))
            .GetProperty("returns").EnumerateArray().Select(item => item.GetProperty("amount").GetDecimal()).Order().ToArray();

    [Fact]
    public async Task Delete_ReturnsPotMoneyToSourceAccounts()
    {
        var gone = await AccountAsync("Gone");
        var a = await AccountAsync("A");
        var b = await AccountAsync("B");
        var pot = await PotAsync(gone);
        await ContributeAsync(pot, a, 100m);
        await ContributeAsync(pot, a, 50m);
        await ContributeAsync(pot, b, 25m);

        Assert.Equal(new[] { 25m, 150m }, await PreviewAsync(gone));
        await DeleteAsync(gone);

        Assert.Equal(0m, await TotalAsync(a));
        Assert.Equal(0m, await TotalAsync(b));
        var entries = await client.GetStringAsync($"/api/accounts/{a}/balances");
        Assert.Contains("Returned from pot Car (account deleted)", entries);
    }

    [Fact]
    public async Task Delete_SkipsDeletedSourceAccount()
    {
        var gone = await AccountAsync("Gone");
        var source = await AccountAsync("Source");
        await ContributeAsync(await PotAsync(gone), source, 40m);
        await DeleteAsync(source);

        Assert.Empty(await PreviewAsync(gone));
        await DeleteAsync(gone);

        Assert.Equal(1, await DbAsync(db => db.Balances.IgnoreQueryFilters().CountAsync()));
    }

    [Fact]
    public async Task Delete_Twice_ReturnsMoneyOnce()
    {
        var gone = await AccountAsync("Gone");
        var source = await AccountAsync("Source");
        await ContributeAsync(await PotAsync(gone), source, 40m);

        await DeleteAsync(gone);
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(gone)).StatusCode);

        Assert.Equal(2, await DbAsync(db => db.Balances.IgnoreQueryFilters().CountAsync()));
        Assert.Equal(0m, await TotalAsync(source));
    }

    [Fact]
    public async Task Delete_KeepsOriginalDebitLocked()
    {
        var gone = await AccountAsync("Gone");
        var source = await AccountAsync("Source");
        await ContributeAsync(await PotAsync(gone), source, 40m);
        var debit = (await client.GetFromJsonAsync<JsonElement>($"/api/accounts/{source}/balances"))[0].GetProperty("id").GetGuid();

        await DeleteAsync(gone);

        var response = await client.DeleteAsync($"/api/accounts/{source}/balances/{debit}");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Delete_KeepsMoneyPaidIntoOtherPots()
    {
        var gone = await AccountAsync("Gone");
        var keep = await AccountAsync("Keep");
        var pot = await PotAsync(keep);
        await ContributeAsync(pot, gone, 60m);

        await DeleteAsync(gone);

        var contributions = await client.GetFromJsonAsync<JsonElement>($"/api/pots/{pot}/contributions");
        Assert.Equal(60m, contributions.EnumerateArray().Sum(item => item.GetProperty("amount").GetDecimal()));
    }

    [Fact]
    public async Task Delete_ReturnIsNotCountedAsSaving()
    {
        var gone = await AccountAsync("Gone");
        var saver = await AccountAsync("Saver");
        var everyday = await AccountAsync("Everyday");
        await client.PutAsJsonAsync($"/api/accounts/{saver}/plan-settings", new { Role = "savings", SavePerPayday = 100m });
        await PostForIdAsync($"/api/accounts/{everyday}/balances", new { Date = Today, Amount = 500m });
        await ScheduleAsync(everyday, "Pay", 2000m, true);
        await ContributeAsync(await PotAsync(gone), saver, 100m);
        var before = await SavingsTransfersAsync(saver);

        await DeleteAsync(gone);

        Assert.Equal(before, await SavingsTransfersAsync(saver));
    }

    private async Task<decimal> SavingsTransfersAsync(Guid account) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/payday-plan?period=next"))
            .GetProperty("transfers").EnumerateArray()
            .Where(item => item.GetProperty("toAccountId").GetGuid() == account)
            .Sum(item => item.GetProperty("amount").GetDecimal());

    [Fact]
    public async Task Delete_LeavesItsContributionsToOtherPotsEditable()
    {
        var gone = await AccountAsync("Gone");
        var keep = await AccountAsync("Keep");
        var pot = await PotAsync(keep);
        var contribution = await ContributeAsync(pot, gone, 60m);
        await DeleteAsync(gone);

        var response = await client.PutAsJsonAsync($"/api/pots/{pot}/contributions/{contribution}",
            new { AccountId = gone, Amount = 70m, Date = Today });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Delete_DatesAReturnNoEarlierThanItsDebit()
    {
        var gone = await AccountAsync("Gone");
        var source = await AccountAsync("Source");
        var pot = await PotAsync(gone);
        var later = Today.AddDays(18);
        await PostForIdAsync($"/api/pots/{pot}/contributions", new { AccountId = source, Amount = 200m, Date = later });

        await DeleteAsync(gone);

        var dates = await DbAsync(db => db.Balances.Where(b => b.AccountId == source).Select(b => b.Date).ToListAsync());
        Assert.Equal(new[] { later, later }, dates);
    }
}
