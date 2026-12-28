import { money } from "../shared/format";

/** The confirmation shown before deleting an account. */
export function deleteAccountMessage(
  name: string,
  returns: Array<{ accountName: string; amount: number }>,
) {
  const lines = [
    `Delete “${name}”?`,
    "Its plans, balances, activity, pots and goals will be removed from Northstar. This can't be undone in the app.",
  ];
  if (returns.length) {
    const amounts = returns.map((item) => `${money(item.amount)} to ${item.accountName}`);
    lines.push(`Money in its pots will be returned: ${amounts.join(", ")}.`);
  }
  return lines.join("\n\n");
}
