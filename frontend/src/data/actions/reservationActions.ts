"use server";

import { api } from "@/lib/ApiInstance";
import type { Reservation, ReservationInput } from "@/data/models";

export const getReservations = async () =>
  api.get<Reservation[]>("/reservations");

export const getReservation = async (id: string) =>
  api.get<Reservation>(`/reservations/${id}`);

export const createReservation = async (reservation: ReservationInput) =>
  api.post<Reservation, ReservationInput>("/reservations", reservation);

export const updateReservation = async (id: string, reservation: ReservationInput) =>
  api.put<Reservation, ReservationInput>(`/reservations/${id}`, reservation);

export const deleteReservation = async (id: string) =>
  api.delete<void>(`/reservations/${id}`);
