"use client";

import { ApiError, ApiInstance } from "../../lib/ApiInstance";
import { useAuthStore } from "../../stores/userAuthStore";
import { getApiBaseUrl } from "../services/settings";
import type { CreateFlightInput, UpdateFlightInput } from "../models";

const gateway = new ApiInstance(getApiBaseUrl(process.env.NEXT_PUBLIC_API_BASE_URL));

function headers() {
  const session = useAuthStore.getState().session;
  if (!session) throw new ApiError(401);
  return { Authorization: "Bearer " + session.token };
}

export const createFlight = async (flight: CreateFlightInput) =>
  gateway.post<void, CreateFlightInput>("/flight/create", flight, headers());

export const updateFlight = async (id: number, flight: UpdateFlightInput) =>
  gateway.patch<void, UpdateFlightInput>(`/flight/update/${id}`, flight, headers());

export const deleteFlight = async (id: number) =>
  gateway.delete<void>(`/flight/delete/${id}`, headers());
