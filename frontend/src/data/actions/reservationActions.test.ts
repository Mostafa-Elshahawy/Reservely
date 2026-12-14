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
