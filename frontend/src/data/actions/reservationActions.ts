"use client";

import { authenticatedGet } from "../../lib/authClient";
import { useAuthStore } from "../../stores/userAuthStore";
import { getApiBaseUrl } from "../services/settings";
import { ApiError } from "../../lib/ApiInstance";
import type { Reservation, ReservationInput as Booking } from "../models";

export const getReservations = () => authenticatedGet<Reservation[]>("/admin/reservations");

type Action = { create: Booking } | { cancel: number };
type Pending = { key: string; action: Action; retryAt?: number };
type Outcome = { status: number; code?: string; retryAt?: number };

async function submit(action?: Action): Promise<Outcome | null> {
  const session = useAuthStore.getState().session;
  if (!session) throw new ApiError(401);
  const user = encodeURIComponent(session.user.id);
  const slot = "reservely.pending." + user;
  const storage = window.localStorage;
  const stored = storage.getItem(slot);
  if (action && stored) throw new Error("Resume the pending reservation first");
  if (!action && !stored) return null;
  const pending: Pending = stored ? JSON.parse(stored) : { key: crypto.randomUUID(), action: action! };
  if (pending.retryAt && Date.now() < pending.retryAt) return { status: 202, retryAt: pending.retryAt };
  const command = pending.action;
  const path = "create" in command ? "/reservations" : "/reservations/" + encodeURIComponent(String(command.cancel)) + "/cancel";
  storage.setItem(slot, JSON.stringify(pending));
  const base = getApiBaseUrl(process.env.NEXT_PUBLIC_API_BASE_URL).replace(/\/+$/, "");
  const response = await fetch(base + path, {
    method: "create" in command ? "POST" : "PATCH",
    headers: new Headers({ Authorization: "Bearer " + session.token,
      "Content-Type": "application/json", "Idempotency-Key": pending.key }),
    body: "create" in command ? JSON.stringify(command.create) : undefined,
    redirect: "error",
  });
  const current = () => JSON.parse(storage.getItem(slot) ?? "null")?.key === pending.key;
  const status = response.status;
  if (status === 202) {
    const retryAt = Date.now() + (Number(response.headers.get("Retry-After")) || 2) * 1000;
    if (current()) storage.setItem(slot, JSON.stringify({ ...pending, retryAt }));
    return { status, retryAt };
  }
  if (status === ("create" in command ? 201 : 204)) {
    if (current()) storage.removeItem(slot);
    return { status };
  }
  if ([400, 404, 409].includes(status)) {
    const { code } = await response.json();
    const terminal = status === 400 ? ["invalid", "invalid_key"] : status === 404 ? ["not_found"] :
      ["sold_out", "price_changed", "key_conflict", "not_confirmed", "cutoff", "unavailable",
        "request_expired", "expired", "released"];
    if (!terminal.includes(code)) throw new ApiError(status);
    if (current()) storage.removeItem(slot);
    return { status, code };
  }
  throw new ApiError(status);
}

export const createReservation = (create: Booking) => submit({ create });
export const cancelReservation = (cancel: number) => submit({ cancel });
export const resumeReservation = () => submit();
