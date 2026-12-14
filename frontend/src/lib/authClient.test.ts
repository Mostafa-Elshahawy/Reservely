import { afterEach, beforeEach, expect, it, vi } from "vitest";

const gateway = "https://gateway.example/api";
const user = {
  id: "1", firstName: "A", lastName: "B", fullName: "A B",
  email: "a@example.com", roles: ["Admin"],
};
const session = { token: "fresh", user };
const request = vi.fn<typeof fetch>();
const storage = { removeItem: vi.fn(), setItem: vi.fn() };

beforeEach(() => {
  vi.resetModules();
  vi.clearAllMocks();
  request.mockReset();
  vi.stubEnv("INTERNAL_API_BASE_URL", "http://internal/api");
  vi.stubEnv("NEXT_PUBLIC_API_BASE_URL", gateway);
  vi.stubGlobal("window", { localStorage: storage });
  vi.stubGlobal("fetch", request);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
});

it("OldStorageIsDiscarded", async () => {
  const { useAuthStore, discardLegacyStorage } = await import("../stores/userAuthStore");
  discardLegacyStorage();
  expect(storage.removeItem).toHaveBeenCalledWith("auth-storage");
  expect(useAuthStore.getState().session).toBeNull();
});

it("RefreshIsSingleFlight", async () => {
  const { refresh, me } = await import("./authClient");
  request.mockResolvedValueOnce(Response.json(session));
  await expect(Promise.all([refresh(), refresh()])).resolves.toEqual([session, session]);
  expect(fetch).toHaveBeenCalledTimes(1);
  expect(request).toHaveBeenCalledWith(gateway + "/auth/refresh",
    expect.objectContaining({ method: "POST", credentials: "include" }));
  expect(new Headers(request.mock.calls[0][1]?.headers).get("X-Reservely-Request")).toBe("1");
  request.mockResolvedValueOnce(Response.json(user));
  await expect(me()).resolves.toEqual(user);
  expect(request.mock.calls[1][0]).toBe(gateway + "/auth/me");
  expect(new Headers(request.mock.calls[1][1]?.headers).get("Authorization")).toBe("Bearer fresh");
  expect(storage.setItem).not.toHaveBeenCalled();
});

it.each([["refresh", "login"], ["logout", "register"]] as const)(
  "waits for pending %s before sending %s", async (first, next) => {
    const auth = await import("./authClient");
    const { useAuthStore } = await import("../stores/userAuthStore");
    let finish!: (response: Response) => void;
    const pending = new Promise<Response>(resolve => { finish = resolve; });
    request.mockReturnValueOnce(pending).mockResolvedValueOnce(Response.json(session));

    const previous = auth[first]();
    const started = auth[next]({ firstName: "A", lastName: "B", email: user.email, password: "example" });
    await Promise.resolve();
    expect(request.mock.calls.map(([url]) => url)).toEqual([gateway + "/auth/" + first]);
    finish(first === "refresh" ? Response.json({ ...session, token: "old" }) : new Response(null, { status: 204 }));
    await Promise.all([previous, started]);
    expect(request.mock.calls[1][0]).toBe(gateway + "/auth/" + next);
    expect(useAuthStore.getState().session).toEqual(session);
  },
);

it("rejects server-side session access", async () => {
  vi.stubGlobal("window", undefined);
  const { refresh } = await import("./authClient");
  await expect(refresh()).rejects.toThrow(/browser/);
  expect(request).not.toHaveBeenCalled();
});

it.each([["login", "logout"], ["register", "revoke"]] as const)(
  "%s establishes a session and %s clears it", async (start, end) => {
    const auth = await import("./authClient");
    const { useAuthStore } = await import("../stores/userAuthStore");
    const input = { firstName: "A", lastName: "B", email: user.email, password: "example" };
    request.mockResolvedValueOnce(Response.json(session))
      .mockResolvedValueOnce(new Response(null, { status: 204 }));
    await auth[start](input);
    expect(useAuthStore.getState().session).toEqual(session);
    await auth[end]();
    expect(useAuthStore.getState().session).toBeNull();
    for (const [index, path] of [start, end].entries()) {
      const [url, init] = request.mock.calls[index];
      expect(url).toBe(gateway + "/auth/" + path);
      expect(init).toMatchObject({ method: "POST", credentials: "include" });
      expect(new Headers(init?.headers).get("X-Reservely-Request")).toBe("1");
    }
  },
);

it.each([
  ["/users/users", async () => (await import("../data/actions/userActions")).getUsers(), [user]],
  ["/admin/reservations", async () => (await import("../data/actions/reservationActions")).getReservations(), [{ id: 5 }]],
] as const)("restores once and handles 403 and expired sessions on %s", async (path, load, rows) => {
  request.mockResolvedValueOnce(Response.json(session))
    .mockResolvedValueOnce(Response.json(rows))
    .mockResolvedValueOnce(new Response(null, { status: 403 }))
    .mockResolvedValueOnce(new Response(null, { status: 401 }))
    .mockResolvedValueOnce(new Response(null, { status: 401 }));
  await expect(load()).resolves.toEqual(rows);
  expect(request.mock.calls[1][0]).toBe(gateway + path);
  expect(new Headers(request.mock.calls[1][1]?.headers).get("Authorization")).toBe("Bearer fresh");
  await expect(load()).rejects.toMatchObject({ status: 403 });
  expect(request).toHaveBeenCalledTimes(3);
  await expect(load()).rejects.toMatchObject({ status: 401 });
  expect(request.mock.calls[4][0]).toBe(gateway + "/auth/refresh");
  const { useAuthStore } = await import("../stores/userAuthStore");
  expect(useAuthStore.getState().session).toBeNull();
});

it("does not rotate twice when a newly restored bearer is rejected", async () => {
  const { getUsers } = await import("../data/actions/userActions");
  request.mockResolvedValueOnce(Response.json(session))
    .mockResolvedValueOnce(new Response(null, { status: 401 }));
  await expect(getUsers()).rejects.toMatchObject({ status: 401 });
  expect(request).toHaveBeenCalledTimes(2);
});

it("shares one rotation between expired reads and retries each GET with the new bearer", async () => {
  const { me, login } = await import("./authClient");
  request.mockResolvedValueOnce(Response.json({ ...session, token: "old" }))
    .mockResolvedValueOnce(new Response(null, { status: 401 }))
    .mockResolvedValueOnce(new Response(null, { status: 401 }))
    .mockResolvedValueOnce(Response.json(session))
    .mockResolvedValueOnce(Response.json(user))
    .mockResolvedValueOnce(Response.json(user));
  await login({ email: user.email, password: "example" });
  await expect(Promise.all([me(), me()])).resolves.toEqual([user, user]);
  expect(request).toHaveBeenCalledTimes(6);
  for (const [, init] of request.mock.calls.slice(4)) {
    expect(new Headers(init?.headers).get("Authorization")).toBe("Bearer fresh");
  }
});

it("does not repeat a lost restore POST on dashboard remount", async () => {
  const { getUsers } = await import("../data/actions/userActions");
  request.mockRejectedValue(new TypeError("Connection lost"));
  await expect(getUsers()).rejects.toThrow("Connection lost");
  await expect(getUsers()).rejects.toThrow();
  expect(request).toHaveBeenCalledTimes(1);
});
