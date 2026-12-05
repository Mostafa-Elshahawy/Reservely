"use server";

import { api } from "@/lib/ApiInstance";
import type { Flight, FlightInput, PagedResult } from "@/data/models";

export const getFlights = async () => api.get<PagedResult<Flight>>("/flight/all");

export const getFlight = async (id: string) => api.get<Flight>(`/flights/${id}`);

export const createFlight = async (flight: FlightInput) =>
  api.post<Flight, FlightInput>("/flights", flight);

export const updateFlight = async (id: string, flight: FlightInput) =>
  api.put<Flight, FlightInput>(`/flights/${id}`, flight);

export const deleteFlight = async (id: string) =>
  api.delete<void>(`/flights/${id}`);
