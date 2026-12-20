import type { Locale } from "../../i18n/config";
import { paramsFor, type Trip } from "../../lib/flightSearch";
import { getApiBaseUrl } from "./settings";

export type City = { id: string; city: string; country: string; label: string };
export type Cabin = {
  classType: number;
  availableSeats: number;
  unitPrice: string;
};
export type Flight = {
  flightId: number;
  revision: number;
  airline: string;
  flightNumber: string;
  departureAirport: string;
  arrivalAirport: string;
  departureUtc: string;
  arrivalUtc: string;
  cabins: Cabin[];
};
export type FlightPage = {
  items: Flight[];
  page: number;
  pageSize: number;
  hasNext: boolean;
  projectionAsOfUtc: string;
  cacheDegraded: boolean;
};

export class SearchError extends Error {
  constructor(readonly status: number) {
    super("Search failed");
  }
}

async function request<T>(
  path: string,
  params: URLSearchParams,
  signal: AbortSignal,
): Promise<T> {
  const base = getApiBaseUrl(process.env.NEXT_PUBLIC_API_BASE_URL);
  const response = await fetch(base + "/search/" + path + "?" + params, {
    signal,
    credentials: "omit",
    cache: "no-store",
  });
  if (!response.ok) throw new SearchError(response.status);
  const data = await response.json();
  signal.throwIfAborted();
  return data;
}

export async function suggestCities(
  q: string,
  lang: Locale,
  signal: AbortSignal,
) {
  return (
    await request<{ items: City[] }>(
      "cities",
      new URLSearchParams({ q, lang }),
      signal,
    )
  ).items;
}

export function searchFlights(query: Trip, signal: AbortSignal) {
  return request<FlightPage>("flights", paramsFor(query, false), signal);
}
