"use client";

import { useEffect } from "react";
import { create } from "zustand";
import type { User } from "../data/models";

export interface AuthResponse {
  token: string;
  user: User;
}

export function discardLegacyStorage() {
  try {
    window.localStorage.removeItem("auth-storage");
  } catch {
    // Browsers can block storage. Sessions work entirely in memory.
  }
}

export const useAuthStore = create<{ session: AuthResponse | null }>(() => ({
  session: null,
}));

export function LegacyAuthCleanup() {
  useEffect(discardLegacyStorage, []);
  return null;
}
