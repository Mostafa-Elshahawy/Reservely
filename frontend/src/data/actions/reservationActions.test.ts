import { afterEach, expect, it, vi } from "vitest";
import { useAuthStore } from "../../stores/userAuthStore";
import { createReservation, resumeReservation } from "./reservationActions";

afterEach(() => {
  useAuthStore.setState({ session: null });
  vi.unstubAllGlobals();
});

it("resumes uncertain requests only for their original account and key", async () => {
  const entries = new Map<string, string>();
  vi.stubGlobal("window", { localStorage: {
    getItem: (key: string) => entries.get(key) ?? null,
    setItem: (key: string, value: string) => entries.set(key, value),
    removeItem: (key: string) => entries.delete(key),
  } });
  const fetcher = vi.fn().mockRejectedValueOnce(new Error("lost"))
    .mockResolvedValueOnce(new Response(null, { status: 201 }));
  vi.stubGlobal("fetch", fetcher);
  const login = (id: string) => useAuthStore.setState({ session: { token: "private-token",
    user: { id, email: "test@example.test", firstName: "A", lastName: "B", fullName: "A B", roles: ["User"] } } });
  login("1");
  await expect(createReservation({ flightId: 3, numberOfSeats: 1, flightClassType: 0, expectedPrice: 5 })).rejects.toThrow("lost");
  expect([...entries.values()].join("")).not.toContain("private-token");
  login("2");
  await expect(resumeReservation()).resolves.toBeNull();
  login("1");
  await expect(resumeReservation()).resolves.toMatchObject({ status: 201 });
  expect(fetcher.mock.calls[0][1].headers.get("Idempotency-Key")).toBe(fetcher.mock.calls[1][1].headers.get("Idempotency-Key"));
  expect(entries.size).toBe(0);
});

it("resumes a saved cancellation on the new route and retains uncertain results", async () => {
  const slot = "reservely.pending.a%2Fb";
  const saved = { key: crypto.randomUUID(), action: { cancel: 7 } };
  const entries = new Map([[slot, JSON.stringify(saved)]]);
  vi.stubGlobal("window", { localStorage: {
    getItem: (key: string) => entries.get(key) ?? null,
    setItem: (key: string, value: string) => entries.set(key, value),
    removeItem: (key: string) => entries.delete(key),
  } });
  useAuthStore.setState({ session: { token: "token",
    user: { id: "a/b", email: "a@example.test", firstName: "A", lastName: "B", fullName: "A B", roles: ["User"] } } });
  const fetcher = vi.fn();
  vi.stubGlobal("fetch", fetcher);
  for (const status of [401, 403, 404, 429, 503]) {
    fetcher.mockResolvedValueOnce(Response.json({}, { status }));
    await expect(resumeReservation()).rejects.toThrow();
    expect(entries.get(slot)).toBe(JSON.stringify(saved));
  }
  expect(fetcher.mock.calls[0][0]).toMatch(/\/api\/reservations\/7\/cancel$/);
  expect(fetcher.mock.calls[0][1].headers.get("Idempotency-Key")).toBe(saved.key);
  fetcher.mockResolvedValueOnce(new Response(null, { status: 202, headers: { "Retry-After": "10" } }));
  await resumeReservation();
  await resumeReservation();
  expect(fetcher).toHaveBeenCalledTimes(6);
  entries.set(slot, JSON.stringify(saved));
  fetcher.mockImplementationOnce(async () => {
    entries.set(slot, JSON.stringify({ ...saved, key: "replacement" }));
    return new Response(null, { status: 204 });
  });
  await resumeReservation();
  expect(entries.get(slot)).toContain("replacement");
});
