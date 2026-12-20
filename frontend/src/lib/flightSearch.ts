export type Filters = {
  cabin?: string;
  minPrice?: string;
  maxPrice?: string;
  sort: "departure" | "priceAsc" | "priceDesc";
};

export type Trip = Filters & {
  from: string;
  to: string;
  date: string;
  passengers: number;
  fromLabel?: string;
  toLabel?: string;
  page: number;
  pageSize: number;
};

export function paramsFor(trip: Trip, includeLabels = true) {
  const params = new URLSearchParams();
  for (const key of [
    "from",
    "to",
    "date",
    "passengers",
    "cabin",
    "minPrice",
    "maxPrice",
    "sort",
    "page",
    "pageSize",
  ] as const) {
    const value = trip[key];
    if (value !== undefined) params.set(key, String(value));
  }
  if (includeLabels && trip.fromLabel) params.set("fromLabel", trip.fromLabel);
  if (includeLabels && trip.toLabel) params.set("toLabel", trip.toLabel);
  return params;
}

export function refine(trip: Trip, filters: Filters): Trip {
  return { ...trip, ...filters, page: 1 };
}

export const todayUtc = () => new Date().toISOString().slice(0, 10);
const placeId = /^[A-Za-z0-9_-]{42}[AEIMQUYcgkosw048]$/;
const keys = new Set([
  "from",
  "to",
  "date",
  "passengers",
  "cabin",
  "minPrice",
  "maxPrice",
  "sort",
  "page",
  "pageSize",
  "fromLabel",
  "toLabel",
]);

function minorUnits(value: string) {
  const [whole, fraction = ""] = value.split(".");
  return BigInt(whole + fraction.padEnd(2, "0"));
}

export function fareTotal(unitPrice: string, passengers: number) {
  const total = (minorUnits(unitPrice) * BigInt(passengers))
    .toString()
    .padStart(3, "0");
  return total.slice(0, -2) + "." + total.slice(-2);
}

export function parseTrip(params: URLSearchParams): Trip | null {
  for (const key of params.keys())
    if (!keys.has(key) || params.getAll(key).length !== 1) return null;
  const {
    from = "",
    to = "",
    date = "",
    passengers = "",
    cabin,
    minPrice,
    maxPrice,
    sort = "departure",
    page = "1",
    pageSize = "20",
    fromLabel,
    toLabel,
  } = Object.fromEntries(params);
  if (!placeId.test(from) || !placeId.test(to) || from === to) return null;
  const day = new Date(date);
  if (
    !/^\d{4}-\d{2}-\d{2}$/.test(date) ||
    date < todayUtc() ||
    isNaN(day.getTime()) ||
    day.toISOString().slice(0, 10) !== date
  )
    return null;
  if (
    !/^[1-9]$/.test(passengers) ||
    !/^\d+$/.test(page) ||
    !/^\d+$/.test(pageSize) ||
    +page < 1 ||
    +pageSize < 1 ||
    +pageSize > 50 ||
    +page * +pageSize > 1000
  )
    return null;
  if (cabin !== undefined && !/^[012]$/.test(cabin)) return null;
  if (sort !== "departure" && sort !== "priceAsc" && sort !== "priceDesc")
    return null;
  for (const value of [minPrice, maxPrice]) {
    if (value !== undefined && !/^0*\d{1,16}(\.\d{1,2})?$/.test(value))
      return null;
  }
  if (minPrice && maxPrice && minorUnits(minPrice) > minorUnits(maxPrice))
    return null;
  return {
    from,
    to,
    date,
    passengers: +passengers,
    fromLabel,
    toLabel,
    cabin,
    minPrice,
    maxPrice,
    sort,
    page: +page,
    pageSize: +pageSize,
  };
}
