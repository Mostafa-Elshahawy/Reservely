"use server";

import { api } from "@/lib/ApiInstance";
import type { Flight, PagedResult } from "@/data/models";

export const getFlights = async () => api.get<PagedResult<Flight>>("/flight/all");

export const getFlight = async (id: number) => api.get<Flight>(`/flight/get/${id}`);
