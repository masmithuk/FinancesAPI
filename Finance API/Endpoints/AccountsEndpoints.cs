using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Finance_API.Persistence.Entities;
using Finance_API.Persistence;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Account management endpoints.
///
/// These minimal endpoints demonstrate a per-user account model and
/// dated balances. Endpoints are protected and enforce ownership by
/// comparing the current user's id (from the JWT) with the Account.OwnerId.
/// </summary>

namespace Finance_API.Endpoints;

public static class AccountsEndpoints
{
    public static IEndpointRouteBuilder MapAccountsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Create a new account owned by the authenticated caller.
        endpoints.MapPost("/api/accounts", CreateAccountAsync)
            .RequireAuthorization()
            .WithName("CreateAccount")
            .WithTags("Accounts");

        // List accounts belonging to the authenticated caller.
        endpoints.MapGet("/api/accounts", ListAccountsAsync)
            .RequireAuthorization()
            .WithName("ListAccounts")
            .WithTags("Accounts");

        // Get a single account by id if it belongs to the caller.
        endpoints.MapGet("/api/accounts/{id}", GetAccountAsync)
            .RequireAuthorization()
            .WithName("GetAccount")
            .WithTags("Accounts");

        // Delete (hide) an account and everything belonging to it.
        endpoints.MapDelete("/api/accounts/{id}", DeleteAccountAsync)
            .RequireAuthorization()
            .WithName("DeleteAccount")
            .WithTags("Accounts")
            .WithSummary("Delete an account, keeping its data hidden");

        // What deleting an account would pay back to other accounts, for the confirmation.
        endpoints.MapGet("/api/accounts/{id}/deletion-preview", PreviewDeletionAsync)
            .RequireAuthorization()
            .WithName("PreviewAccountDeletion")
            .WithTags("Accounts");

        // Add a dated balance to an account the caller owns.
        endpoints.MapPost("/api/accounts/{id}/balances", AddBalanceAsync)
            .RequireAuthorization()
            .WithName("AddBalance")
            .WithTags("Accounts");

        // Record the balance the bank shows: the difference from the app's figure is added as one entry.
        endpoints.MapPost("/api/accounts/{id}/balances/actual", SetActualBalanceAsync)
            .RequireAuthorization()
            .WithName("SetActualBalance")
            .WithTags("Accounts")
            .WithSummary("Update an account to the balance shown by the bank");

        // List balances for a specific account (caller must own the account).
        endpoints.MapPut("/api/accounts/{id}/plan-settings", SetPlanSettingsAsync)
            .RequireAuthorization()
            .WithName("SetAccountPlanSettings")
            .WithTags("Accounts")
            .WithSummary("Mark an account as everyday, spending or savings for the payday plan");

        endpoints.MapGet("/api/accounts/{id}/balances", ListBalancesAsync)
            .RequireAuthorization()
            .WithName("ListBalances")
            .WithTags("Accounts");

        // Paged balance history, newest first, so large accounts don't load every row at once.
        endpoints.MapGet("/api/accounts/{id}/balances/history", ListBalanceHistoryAsync)
            .RequireAuthorization()
            .WithName("ListBalanceHistory")
            .WithTags("Accounts")
            .WithSummary("List balance entries a page at a time (skip/take), newest first");

        endpoints.MapPut("/api/accounts/{id}/balances/{balanceId}", UpdateBalanceAsync)
            .RequireAuthorization()
            .WithName("UpdateBalance")
            .WithTags("Accounts")
            .WithSummary("Update a dated account balance");

        endpoints.MapDelete("/api/accounts/{id}/balances/{balanceId}", DeleteBalanceAsync)
            .RequireAuthorization()
            .WithName("DeleteBalance")
            .WithTags("Accounts")
            .WithSummary("Delete a dated account balance");

        return endpoints;
    }

    /// <summary>
    /// Payload to create a new account.
    /// </summary>
    public sealed record CreateAccountRequest([Required, MaxLength(100)] string Name);

    /// <summary>
    /// Public representation of an account returned by the API.
    /// </summary>
    public sealed record AccountResponse(Guid Id, string Name, string Role = AccountRoles.Everyday, decimal? SavePerPayday = null);

    /// <summary>
    /// How the payday plan treats an account: "everyday", "spending" or "savings". SavePerPayday is
    /// what to pay into a savings account each payday; it is ignored for other roles.
    /// </summary>
    public sealed record PlanSettingsRequest(string Role, decimal? SavePerPayday = null);

    /// <summary>
    /// Payload to add a dated balance to an account.
    /// </summary>
    public sealed record AddBalanceRequest(DateTime Date, [Range(typeof(decimal), "-999999999", "999999999")] decimal Amount, [MaxLength(1000)] string? Note = null);

    /// <summary>
    /// Payload to update a dated account balance.
    /// </summary>
    public sealed record UpdateBalanceRequest(DateTime Date, [Range(typeof(decimal), "-999999999", "999999999")] decimal Amount, [MaxLength(1000)] string? Note = null);

    /// <summary>
    /// Public representation of a balance returned by the API.
    /// </summary>
    public sealed record BalanceResponse(Guid Id, DateTime Date, decimal Amount, string? Note = null);

    /// <summary>The balance the bank shows; Date defaults to today.</summary>
    public sealed record SetActualBalanceRequest([Range(typeof(decimal), "-999999999", "999999999")] decimal Amount, DateTime? Date = null);

    /// <summary>The difference recorded (no entry when it is zero) and the date the balance was checked.</summary>
    public sealed record ActualBalanceResponse(decimal Difference, Guid? BalanceId, DateTime BalanceCheckedOn);

    /// <summary>
    /// Sets an account's role in the payday plan. Only one account can be the spending account, so
    /// choosing a new one makes the old one everyday. Caller must own the account.
    /// </summary>
    private static async Task<IResult> SetPlanSettingsAsync(Guid id, PlanSettingsRequest request, FinanceDbContext db, ClaimsPrincipal user, Finance_API.Services.IUserContextService userContext)
    {
        var ownerId = userContext.GetUserId(user);
        if (string.IsNullOrEmpty(ownerId)) return Results.Unauthorized();
        var account = await db.Accounts.FindAsync(id);
        if (account is null || account.OwnerId != ownerId) return Results.NotFound();
        var role = request.Role?.Trim().ToLowerInvariant();
        if (!AccountRoles.IsValid(role))
            return Results.BadRequest(new { detail = "Role must be everyday, spending or savings." });
        if (request.SavePerPayday is < 0 or > 999999999)
            return Results.BadRequest(new { detail = "The amount to save each payday can't be negative." });

        if (role == AccountRoles.Spending)
        {
            var others = await db.Accounts
                .Where(other => other.OwnerId == ownerId && other.Id != id && other.Role == AccountRoles.Spending)
                .ToListAsync();
            others.ForEach(other => other.Role = AccountRoles.Everyday);
        }

        account.Role = role!;
        account.SavePerPayday = role == AccountRoles.Savings && request.SavePerPayday > 0 ? request.SavePerPayday : null;
        await db.SaveChangesAsync();
        return Results.Ok(new AccountResponse(account.Id, account.Name, account.Role, account.SavePerPayday));
    }

    /// <summary>Money that goes back to another account when an account is deleted.</summary>
    public sealed record DeletionReturn(Guid AccountId, string AccountName, decimal Amount);

    public sealed record DeletionPreview(List<DeletionReturn> Returns);

    private sealed record PotMoney(Guid AccountId, string AccountName, string PotName, decimal Amount, DateTime PaidOn);

    // Money another live account paid into a pot on this account, and that was taken off its balance.
    private static Task<List<PotMoney>> PotMoneyToReturnAsync(Guid id, FinanceDbContext db, CancellationToken cancellationToken) =>
        db.PotContributions
            .Where(item => item.Pot!.AccountId == id && item.AccountId != id && item.BalanceId != null && item.Account != null)
            .Select(item => new PotMoney(item.Account!.Id, item.Account.Name, item.Pot!.Name, item.Amount, item.Date))
            .ToListAsync(cancellationToken);

    private static async Task<IResult> PreviewDeletionAsync(Guid id, FinanceDbContext db, ClaimsPrincipal user, Finance_API.Services.IUserContextService userContext, CancellationToken cancellationToken)
    {
        var ownerId = userContext.GetUserId(user);
        if (string.IsNullOrEmpty(ownerId)) return Results.Unauthorized();
        var account = await db.Accounts.FindAsync([id], cancellationToken);
        if (account is null || account.OwnerId != ownerId) return Results.NotFound();

        var returns = (await PotMoneyToReturnAsync(id, db, cancellationToken))
            .GroupBy(item => (item.AccountId, item.AccountName))
            .Select(group => new DeletionReturn(group.Key.AccountId, group.Key.AccountName, group.Sum(item => item.Amount)))
            .OrderBy(item => item.AccountName)
            .ToList();
        return Results.Ok(new DeletionPreview(returns));
    }

    /// <summary>
    /// Soft deletes an account the caller owns, returning other accounts' money held in its pots.
    /// </summary>
    private static async Task<IResult> DeleteAccountAsync(Guid id, FinanceDbContext db, ClaimsPrincipal user, Finance_API.Services.IUserContextService userContext, CancellationToken cancellationToken)
    {
        var ownerId = userContext.GetUserId(user);
        if (string.IsNullOrEmpty(ownerId)) return Results.Unauthorized();
        var account = await db.Accounts.FindAsync([id], cancellationToken);
        if (account is null || account.OwnerId != ownerId) return Results.NotFound();

        foreach (var money in await PotMoneyToReturnAsync(id, db, cancellationToken))
        {
            var note = $"Returned from pot {money.PotName} (account deleted)";
            db.Balances.Add(new Balance
            {
                AccountId = money.AccountId,
                // A contribution dated ahead has not left the account yet, so neither does its return.
                Date = money.PaidOn > DateTime.UtcNow.Date ? money.PaidOn : DateTime.UtcNow.Date,
                Amount = money.Amount,
                Note = note.Length > MaxNoteLength ? note[..MaxNoteLength] : note
            });
        }

        account.DeletedAt = DateTime.UtcNow;
        account.Role = AccountRoles.Everyday;
        await db.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private const string BankBalanceNote = "Bank balance update";

    /// <summary>
    /// Brings the account's balance to the figure the bank shows on the given date by adding the
    /// difference as one entry, and records that the balance was checked. Caller must own the account.
    /// </summary>
    private static async Task<IResult> SetActualBalanceAsync(Guid id, SetActualBalanceRequest request, FinanceDbContext db, ClaimsPrincipal user, Finance_API.Services.IUserContextService userContext)
    {
        var ownerId = userContext.GetUserId(user);
        var account = await db.Accounts.FindAsync(id);
        if (account is null || account.OwnerId != ownerId) return Results.NotFound();

        var date = (request.Date ?? DateTime.UtcNow).Date;
        if (date > DateTime.UtcNow.Date)
            return Results.BadRequest(new { errors = new[] { "The bank balance date can't be in the future." } });

        var current = (await db.Balances
                .Where(b => b.AccountId == id && b.Date <= date.AddDays(1).AddTicks(-1))
                .Select(b => b.Amount)
                .ToListAsync())
            .Sum();
        var difference = request.Amount - current;
        Balance? entry = null;
        if (difference != 0)
        {
            entry = new Balance { AccountId = id, Date = date, Amount = difference, Note = BankBalanceNote };
            db.Balances.Add(entry);
        }

        account.BalanceCheckedOn = date;
        await db.SaveChangesAsync();

        return Results.Ok(new ActualBalanceResponse(difference, entry?.Id, date));
    }

    private const int MaxNoteLength = 200;

    private static string? NormalizeNote(string? note)
    {
        var trimmed = note?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// Extracts the current user's id from the ClaimsPrincipal. We prefer
    /// ClaimTypes.NameIdentifier but fall back to the JWT "sub" claim.
    /// </summary>
    // User id extraction handled by IUserContextService

    /// <summary>
    /// Creates a new account for the authenticated user.
    /// </summary>
    private static async Task<IResult> CreateAccountAsync(CreateAccountRequest request, FinanceDbContext db, ClaimsPrincipal user, Finance_API.Services.IUserContextService userContext)
    {
        var ownerId = userContext.GetUserId(user);
        if (string.IsNullOrEmpty(ownerId)) return Results.Unauthorized();

        var account = new Account { Name = request.Name, OwnerId = ownerId };
        db.Accounts.Add(account);
        await db.SaveChangesAsync();

        return Results.Created($"/api/accounts/{account.Id}", new AccountResponse(account.Id, account.Name, account.Role, account.SavePerPayday));
    }

    /// <summary>
    /// Lists accounts that belong to the authenticated user.
    /// </summary>
    private static async Task<IResult> ListAccountsAsync(FinanceDbContext db, ClaimsPrincipal user, Finance_API.Services.IUserContextService userContext)
    {
        var ownerId = userContext.GetUserId(user);
        var accounts = await db.Accounts
            .Where(a => a.OwnerId == ownerId)
            .Select(a => new AccountResponse(a.Id, a.Name, a.Role, a.SavePerPayday))
            .ToListAsync();

        return Results.Ok(accounts);
    }

    /// <summary>
    /// Retrieves a single account by id if it belongs to the caller.
    /// </summary>
    private static async Task<IResult> GetAccountAsync(Guid id, FinanceDbContext db, ClaimsPrincipal user, Finance_API.Services.IUserContextService userContext)
    {
        var ownerId = userContext.GetUserId(user);
        var account = await db.Accounts.FindAsync(id);
        if (account is null || account.OwnerId != ownerId) return Results.NotFound();

        return Results.Ok(new AccountResponse(account.Id, account.Name, account.Role, account.SavePerPayday));
    }

    /// <summary>
    /// Adds a dated balance entry to the specified account. Caller must own
    /// the account. The date component of the request is used (time ignored).
    /// </summary>
    private static async Task<IResult> AddBalanceAsync(Guid id, AddBalanceRequest request, FinanceDbContext db, ClaimsPrincipal user, Finance_API.Services.IUserContextService userContext)
    {
        var ownerId = userContext.GetUserId(user);
        var account = await db.Accounts.FindAsync(id);
        if (account is null || account.OwnerId != ownerId) return Results.NotFound();

        var note = NormalizeNote(request.Note);
        if (note is { Length: > MaxNoteLength })
            return Results.BadRequest(new { errors = new[] { $"Note must be {MaxNoteLength} characters or fewer." } });

        var balance = new Balance { AccountId = id, Date = request.Date.Date, Amount = request.Amount, Note = note };
        db.Balances.Add(balance);
        await db.SaveChangesAsync();

        return Results.Created($"/api/accounts/{id}/balances/{balance.Id}", new BalanceResponse(balance.Id, balance.Date, balance.Amount, balance.Note));
    }

    /// <summary>
    /// Lists balances for the account, ordered by date (newest first).
    /// </summary>
    private static async Task<IResult> ListBalancesAsync(Guid id, FinanceDbContext db, ClaimsPrincipal user, Finance_API.Services.IUserContextService userContext)
    {
        var ownerId = userContext.GetUserId(user);
        var account = await db.Accounts.FindAsync(id);
        if (account is null || account.OwnerId != ownerId) return Results.NotFound();

        var balances = await db.Balances
            .Where(b => b.AccountId == id)
            .OrderByDescending(b => b.Date)
            .Select(b => new BalanceResponse(b.Id, b.Date, b.Amount, b.Note))
            .ToListAsync();

        return Results.Ok(balances);
    }

    private const int DefaultHistoryPageSize = 25;
    private const int MaxHistoryPageSize = 100;

    /// <summary>A page of balance entries plus the total number of entries for the account.</summary>
    public sealed record BalanceHistoryPage(List<BalanceResponse> Items, int Total);

    /// <summary>
    /// Lists one page of balances (newest first). <c>take</c> defaults to 25 and is capped at 100.
    /// </summary>
    private static async Task<IResult> ListBalanceHistoryAsync(Guid id, int? skip, int? take, FinanceDbContext db, ClaimsPrincipal user, Finance_API.Services.IUserContextService userContext, CancellationToken cancellationToken)
    {
        var ownerId = userContext.GetUserId(user);
        var account = await db.Accounts.FindAsync([id], cancellationToken);
        if (account is null || account.OwnerId != ownerId) return Results.NotFound();

        var offset = Math.Max(0, skip ?? 0);
        var size = Math.Clamp(take ?? DefaultHistoryPageSize, 1, MaxHistoryPageSize);

        var query = db.Balances.Where(b => b.AccountId == id);
        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(b => b.Date)
            .ThenByDescending(b => b.Id)
            .Skip(offset)
            .Take(size)
            .Select(b => new BalanceResponse(b.Id, b.Date, b.Amount, b.Note))
            .ToListAsync(cancellationToken);

        return Results.Ok(new BalanceHistoryPage(items, total));
    }

    /// <summary>
    /// Updates a dated balance entry for an account owned by the caller.
    /// </summary>
    private static async Task<IResult> UpdateBalanceAsync(
        Guid id,
        Guid balanceId,
        UpdateBalanceRequest request,
        FinanceDbContext db,
        ClaimsPrincipal user,
        Finance_API.Services.IUserContextService userContext,
        CancellationToken cancellationToken)
    {
        var ownerId = userContext.GetUserId(user);
        if (string.IsNullOrEmpty(ownerId)) return Results.Unauthorized();

        var account = await db.Accounts.FindAsync([id], cancellationToken);
        if (account is null || account.OwnerId != ownerId) return Results.NotFound();

        var balance = await db.Balances.FirstOrDefaultAsync(
            item => item.Id == balanceId && item.AccountId == id,
            cancellationToken);
        if (balance is null) return Results.NotFound();
        if (await db.PotContributions.AnyAsync(item => item.BalanceId == balanceId, cancellationToken))
            return Results.Conflict(new { detail = "Update this balance through its linked pot contribution." });

        var note = NormalizeNote(request.Note);
        if (note is { Length: > MaxNoteLength })
            return Results.BadRequest(new { errors = new[] { $"Note must be {MaxNoteLength} characters or fewer." } });

        balance.Date = request.Date.Date;
        balance.Amount = request.Amount;
        balance.Note = note;
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(new BalanceResponse(balance.Id, balance.Date, balance.Amount, balance.Note));
    }

    /// <summary>
    /// Deletes a dated balance entry from an account owned by the caller.
    /// </summary>
    private static async Task<IResult> DeleteBalanceAsync(
        Guid id,
        Guid balanceId,
        FinanceDbContext db,
        ClaimsPrincipal user,
        Finance_API.Services.IUserContextService userContext,
        CancellationToken cancellationToken)
    {
        var ownerId = userContext.GetUserId(user);
        if (string.IsNullOrEmpty(ownerId)) return Results.Unauthorized();

        var account = await db.Accounts.FindAsync([id], cancellationToken);
        if (account is null || account.OwnerId != ownerId) return Results.NotFound();

        var balance = await db.Balances.FirstOrDefaultAsync(
            item => item.Id == balanceId && item.AccountId == id,
            cancellationToken);
        if (balance is null) return Results.NotFound();
        if (await db.PotContributions.AnyAsync(item => item.BalanceId == balanceId, cancellationToken))
            return Results.Conflict(new { detail = "Delete this balance through its linked pot contribution." });

        db.Balances.Remove(balance);
        await db.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }
}
