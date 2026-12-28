# Delete Account Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let a user soft delete a bank account so it and its linked data disappear from the app.

**Architecture:** `Account.DeletedAt` plus an EF global query filter on `Account`. All dependent data is reached through an account ownership check or a list of account ids, so filtering accounts hides it.

**Tech Stack:** ASP.NET Core 10 minimal APIs, EF Core 10 + SQLite, xUnit, React 19 + TypeScript (vite-plus).

**Spec:** docs/superpowers/specs/2026-12-28-delete-account-design.md

## Global Constraints
- No balance, schedule, activity, pot, goal or contribution row is erased.
- Someone else's account, a deleted one or an unknown id returns 404.
- Return entry note: `Returned from pot {pot name} (account deleted)`, truncated to 200 characters.
- Work on branch `feat/delete-account`.

## Review Focus
- Deleted account still counted in the payday plan or overview totals: it must not appear anywhere (Task 1).
- Two contributions from one account, or from two accounts: each amount is returned once (Task 2).
- Source account already deleted: nothing is added to it (Task 2).
- Delete sent twice: second call is 404 and no second return entry (Task 2).
- The original pot debit on the other account stays locked (409 on delete), so it cannot be refunded twice (Task 2).

---

### Task 1: Soft delete and hide

**Files:**
- Modify: `Finance API/Persistence/Entities/Account.cs`, `Finance API/Persistence/FinanceDbContext.cs`, `Finance API/Endpoints/AccountsEndpoints.cs`
- Create: migration `AddAccountDeletedAt` (`dotnet ef migrations add AddAccountDeletedAt --project "Finance API"`)
- Test: `Finance API.Tests/AccountDeletionTests.cs`

**Interfaces:**
- Produces: `DateTime? Account.DeletedAt`; `DELETE /api/accounts/{id:guid}` -> 204 / 404.

- [ ] **Step 1: Write failing tests** (register/login as in `PotsTests`)
  - `Delete_HidesAccountAndItsData`: after 204, `GET /api/accounts` omits it; GET account, balances, schedules, occurrences, pots, forecast, and goals of its pot are all 404; the rows still exist via `db.Accounts.IgnoreQueryFilters()`, `db.Balances`, `db.ScheduledItems`, `db.Pots`.
  - `Delete_RemovesAccountFromPaydayPlanAndOverview`: with income and a bill on the deleted account, neither response mentions its id or amounts.
  - `Delete_BlocksNewRecords`: posting a balance, or a transfer to or from it, is 404.
  - `Delete_AnotherUsersAccount_Returns404` and account still listed for its owner.
  - `Delete_SpendingAccount_ResetsRole`: stored `Role == "everyday"`.
- [ ] **Step 2:** `dotnet test "Finance API.Tests" --filter AccountDeletionTests` -> FAIL (405).
- [ ] **Step 3:** Add `DeletedAt`; `builder.Entity<Account>().HasQueryFilter(a => a.DeletedAt == null)`; add `DeleteAccountAsync` setting `DeletedAt = DateTime.UtcNow` and `Role = AccountRoles.Everyday`; generate the migration.
- [ ] **Step 4:** `dotnet test "Finance API.Tests"` -> all PASS.
- [ ] **Step 5:** Commit `feat: soft delete accounts`.

### Task 2: Return pot money and preview it

**Files:** Modify `Finance API/Endpoints/AccountsEndpoints.cs`; test `Finance API.Tests/AccountDeletionTests.cs`

**Interfaces:**
- Produces: `GET /api/accounts/{id:guid}/deletion-preview` -> `{ returns: [{ accountId, accountName, amount }] }`, one item per source account.

**Returned contributions:** pot belongs to the deleted account, `AccountId` is another live account, `BalanceId` is not null. One positive `Balance` per contribution, dated `DateTime.UtcNow.Date`, saved in the same `SaveChangesAsync` as the deletion. Preview and delete share one query.

- [ ] **Step 1: Write failing tests**
  - `Delete_ReturnsPotMoneyToSourceAccounts`: contributions 100 and 50 from A, 25 from B; A and B totals rise by exactly 150 and 25; preview reported the same.
  - `Delete_SkipsDeletedSourceAccount`: no entry added to it.
  - `Delete_Twice_ReturnsMoneyOnce`: second call 404, one entry per contribution.
  - `Delete_KeepsOriginalDebitLocked`: `DELETE` of that balance entry stays 409.
  - `Delete_KeepsMoneyPaidIntoOtherPots`: the other pot's contribution total is unchanged.
- [ ] **Step 2:** Run the filter above -> FAIL.
- [ ] **Step 3:** Implement the query, entries and preview endpoint.
- [ ] **Step 4:** Check `PaydayPlanService` savings "paid in" logic: a return entry into a savings account must not count as a payday saving. Add `Delete_ReturnIsNotCountedAsSaving`; exclude these entries if it fails.
- [ ] **Step 5:** `dotnet test "Finance API.Tests"` -> all PASS. Commit `feat: return pot money when an account is deleted`.

### Task 3: Delete button

**Files:**
- Modify: `web/src/api.ts`, `web/src/pages/AccountsPage.tsx`
- Create: `web/src/lib/accountDeletion.ts`, `web/src/lib/accountDeletion.test.ts`

**Interfaces:**
- Produces: `api.deletionPreview(token, accountId)`, `api.deleteAccount(token, accountId)` (follow `deleteBalance`); `deleteAccountMessage(name: string, returns: { accountName: string; amount: number }[]): string`.

- [ ] **Step 1: Write failing tests** (imports as in `accountRoles.test.ts`): message contains the account name, "plans, balances, activity, pots and goals", "can't be undone in the app", and each returned amount with its account name; with no returns it has no money line.
- [ ] **Step 2:** `npm run test` in `web` -> FAIL.
- [ ] **Step 3:** Implement. Button `variant="danger"` below the account panels: preview, `window.confirm`, delete, `loadAccounts()`. Disable while running; show failures with `setError`.
- [ ] **Step 4:** `npm run test && npm run check` -> PASS.
- [ ] **Step 5:** Verify in the running app with the `verify-northstar` skill. Commit `feat: delete account button`.
