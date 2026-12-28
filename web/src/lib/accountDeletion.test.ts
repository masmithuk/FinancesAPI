import { describe, expect, it } from "vite-plus/test";
import { deleteAccountMessage } from "./accountDeletion";

describe("deleteAccountMessage", () => {
  it("names the account and says what goes", () => {
    const message = deleteAccountMessage("Old saver", []);
    expect(message).toContain("Old saver");
    expect(message).toContain("plans, balances, activity, pots and goals");
    expect(message).toContain("can't be undone in the app");
    expect(message).not.toContain("returned");
  });

  it("lists money going back to other accounts", () => {
    const message = deleteAccountMessage("Old saver", [
      { accountName: "Monzo", amount: 150 },
      { accountName: "Nationwide", amount: 25.5 },
    ]);
    expect(message).toContain("£150.00 to Monzo");
    expect(message).toContain("£25.50 to Nationwide");
  });
});
