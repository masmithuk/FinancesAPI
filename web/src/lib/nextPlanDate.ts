/**
 * The first date of a plan on or after `from` (both `YYYY-MM-DD`, the start optionally with a time).
 * Frequency: 0 weekly, 1 fortnightly, 2 monthly, 3 annual. Matches the server's payday plan: each date
 * is counted from the start, and a day the month doesn't have becomes that month's last day.
 */
export function nextPlanDate(startDate: string, frequency: number, from: string): string {
  const [year, month, day] = startDate.slice(0, 10).split("-").map(Number);
  const dateAt = (index: number) => {
    if (frequency < 2) return toIso(year, month - 1, day + index * (frequency === 0 ? 7 : 14));
    const months = month - 1 + index * (frequency === 2 ? 1 : 12);
    const lastDay = new Date(Date.UTC(year, months + 1, 0)).getUTCDate();
    return toIso(year, months, Math.min(day, lastDay));
  };

  let index = 0;
  while (dateAt(index) < from) index++;
  return dateAt(index);
}

// UTC so that no clock change can move the date; out-of-range months and days roll over.
function toIso(year: number, monthIndex: number, day: number) {
  return new Date(Date.UTC(year, monthIndex, day)).toISOString().slice(0, 10);
}
