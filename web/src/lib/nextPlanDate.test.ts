import { describe, expect, it } from "vite-plus/test";
import { nextPlanDate } from "./nextPlanDate";

describe("nextPlanDate", () => {
  it("moves a monthly plan past this month's date", () => {
    expect(nextPlanDate("2026-10-26T00:00:00", 2, "2026-12-28")).toBe("2027-01-26");
  });

  it("counts today, and keeps a start still ahead", () => {
    expect(nextPlanDate("2026-10-28", 2, "2026-12-28")).toBe("2026-12-28");
    expect(nextPlanDate("2027-03-05", 2, "2026-12-28")).toBe("2027-03-05");
  });

  it("handles weekly, fortnightly and annual plans", () => {
    expect(nextPlanDate("2026-12-01", 0, "2026-12-28")).toBe("2026-12-29");
    expect(nextPlanDate("2026-12-01", 1, "2026-12-28")).toBe("2026-12-29");
    expect(nextPlanDate("2025-06-10", 3, "2026-12-28")).toBe("2027-06-10");
  });

  it("uses the month end for short months, then returns to the start day", () => {
    expect(nextPlanDate("2026-01-31", 2, "2027-02-01")).toBe("2027-02-28");
    expect(nextPlanDate("2026-01-31", 2, "2027-03-01")).toBe("2027-03-31");
  });
});
