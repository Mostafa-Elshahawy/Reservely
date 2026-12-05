"use server";

import { api } from "@/lib/ApiInstance";
import type {
  CreateFlightInput,
  Flight,
  PagedResult,
  UpdateFlightInput,
} from "@/data/models";

export const getFlights = async () => api.get<PagedResult<Flight>>("/flight/all");

export const getFlight = async (id: number) => api.get<Flight>(`/flight/get/${id}`);

export const createFlight = async (flight: CreateFlightInput) =>
  api.post<void, CreateFlightInput>("/flight/create", flight);

export const updateFlight = async (id: number, flight: UpdateFlightInput) =>
  api.patch<void, UpdateFlightInput>(`/flight/update/${id}`, flight);

export const deleteFlight = async (id: number) =>
  api.delete<void>(`/flight/delete/${id}`);
