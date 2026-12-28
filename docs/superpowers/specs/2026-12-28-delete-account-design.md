# Delete a bank account (soft delete)

## Intent
Users can delete one of their bank accounts, and everything belonging to it disappears from the app.
This is about bank accounts, not Northstar sign-ins.

## Goals
- A Delete account button on the Accounts page, with a confirmation naming the account and any money returned.
- A deleted account and its plans, balances, activity, pots and goals are absent from every list, total, forecast and the payday plan.
- Nothing can be recorded against it, including transfers to or from it.
- Only the owner can delete it.

## Rules
- Soft delete: the account is marked with the time of deletion. Linked rows are not erased.
- Money paid from another live account into a pot on the deleted account is returned as a new balance entry on
  that account, dated today. No history is removed.
- Past transfers, and money the deleted account paid into pots elsewhere, stay as they are.
- If it was the spending account, its role is reset so another can be chosen.

## Non-goals
- Restore (the data is kept, so it can be added later).
- Permanent erasure, e.g. for a privacy request.
- Deleting a sign-in.

## Approaches
1. Delete permanently: simplest, the database already cascades; history is lost.
2. Soft delete (chosen by the user): keeps data; every read has to exclude deleted accounts.

For hiding: one EF global query filter on Account (chosen, one place) rather than a check in each endpoint.

## Calls left to the builder
- A contribution from a deleted account into a live pot shows no account name.
