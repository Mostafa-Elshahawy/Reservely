"use client";

import type { User, UserInput } from "../data/models";
import { getApiBaseUrl } from "../data/services/settings";
import { useAuthStore, type AuthResponse } from "../stores/userAuthStore";
import { ApiError, ApiInstance } from "./ApiInstance";

const gateway = new ApiInstance(
  getApiBaseUrl(process.env.NEXT_PUBLIC_API_BASE_URL), undefined, 0, "include",
);
const sessionHeaders = { "X-Reservely-Request": "1" };
let renewal: Promise<AuthResponse> | undefined;
let writes: Promise<void> = Promise.resolve();

// Serialize HTTP responses as well as store updates because each POST can change the cookie.
function writeSession<T>(action: () => Promise<T>): Promise<T> {
  const result = writes.then(action);
  writes = result.then(() => undefined, () => undefined);
  return result;
}

// A remount must not replay a possibly consumed cookie after a lost response.
// Only an explicit session request or page reload should try again.
let restoreFailure: Error | undefined;

function clearSession(error: Error) {
  restoreFailure = error;
  useAuthStore.setState({ session: null });
}

function requireBrowser() {
  if (typeof window === "undefined") throw new Error("Sessions require a browser");
}

type Credentials = { email: string; password: string };

async function start(path: string, input?: Credentials): Promise<AuthResponse> {
  requireBrowser();
  const session = await gateway.post<AuthResponse, typeof input>(path, input, sessionHeaders);
  if (!session?.token || !session.user) throw new Error("Invalid session response");
  restoreFailure = undefined;
  useAuthStore.setState({ session });
  return session;
}

export const register = (input: Required<UserInput>) => writeSession(() => start("/auth/register", input));
export const login = (input: Credentials) => writeSession(() => start("/auth/login", input));

export async function refresh(): Promise<AuthResponse> {
  requireBrowser();
  renewal ??= writeSession(async () => {
    try {
      return await start("/auth/refresh");
    } catch (error) {
      clearSession(error instanceof Error ? error : new Error("Session refresh failed"));
      throw error;
    } finally {
      renewal = undefined;
    }
  });
  return renewal;
}

async function end(path: string) {
  requireBrowser();
  await writeSession(async () => {
    clearSession(new ApiError(401));
    await gateway.post(path, undefined, sessionHeaders);
  });
}

export const logout = () => end("/auth/logout");
export const revoke = () => end("/auth/revoke");

export async function authenticatedGet<T>(path: string): Promise<T> {
  requireBrowser();
  const cached = useAuthStore.getState().session;

  if (!cached && restoreFailure) throw restoreFailure;

  async function read(session: AuthResponse, canRenew: boolean): Promise<T> {
    try {
      const result = await gateway.get<T>(path, { Authorization: "Bearer " + session.token });
      if (result === undefined) throw new Error("Missing response");
      return result;
    } catch (error) {
      if (!(error instanceof ApiError && error.status === 401)) throw error;
      const current = useAuthStore.getState().session;
      if (!current) throw error;
      if (!canRenew) {
        if (current === session) clearSession(error);
        throw error;
      }
      // A concurrent read may already have renewed the rejected bearer.
      return read(current === session ? await refresh() : current, false);
    }
  }

  return cached ? read(cached, true) : read(await refresh(), false);
}

export const me = () => authenticatedGet<User>("/auth/me");
