import { expect, test } from "vitest";
import { fareTotal, parseTrip, paramsFor, refine } from "./flightSearch";

const trip = {
  from: "A".repeat(43),
  to: "B".repeat(42) + "A",
  date: "2099-12-17",
  passengers: 3,
  fromLabel: "القاهرة، مصر",
  toLabel: "London, UK",
  sort: "departure",
  page: 2,
  pageSize: 20,
} as const;

test("direct links preserve labels and filters, changing filters resets paging", () => {
  const filtered = refine(trip, {
    cabin: "0",
    sort: "priceDesc",
    minPrice: "0.10",
  });
  expect(filtered.page).toBe(1);
  expect(parseTrip(paramsFor(filtered))).toEqual(filtered);
});
test.each([
  { from: "" },
  { to: trip.from },
  { to: "B".repeat(43) },
  { date: "2000-01-01" },
  { date: "2099-02-29" },
  { passengers: 0 },
  { passengers: 10 },
  { page: 51 },
  { minPrice: "1", maxPrice: "0.90" },
  { minPrice: "0.001" },
])("rejects invalid links %j", (bad) => {
  const params = paramsFor(trip);
  for (const [key, value] of Object.entries(bad))
    params.set(key, String(value));
  expect(parseTrip(params)).toBeNull();
});
test("multiplies in minor units beyond Number precision", () => {
  expect(fareTotal("0.10", 3)).toBe("0.30");
  expect(fareTotal("9999999999999999.99", 9)).toBe("89999999999999999.91");
});
