import { afterEach, expect, test, vi } from "vitest";
import { searchFlights, suggestCities } from "./search";
afterEach(() => {
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
});

test.each([429, 503])(
  "reports %i without sending credentials or display labels",
  async (status) => {
    vi.stubEnv("NEXT_PUBLIC_API_BASE_URL", "https://gateway.test/api/");
    const fetch = vi.fn().mockResolvedValue(new Response(null, { status }));
    vi.stubGlobal("fetch", fetch);
    await expect(
      searchFlights(
        {
          from: "A".repeat(43),
          to: "B".repeat(42) + "A",
          date: "2099-01-01",
          passengers: 2,
          fromLabel: "Private",
          sort: "departure",
          page: 1,
          pageSize: 20,
        },
        new AbortController().signal,
      ),
    ).rejects.toMatchObject({ status });
    const [url, init] = fetch.mock.calls[0];
    expect(String(url)).toMatch(
      /^https:\/\/gateway.test\/api\/search\/flights\?/,
    );
    expect(String(url)).not.toContain("Private");
    expect(init.credentials).toBe("omit");
    expect(init.headers).toBeUndefined();
  },
);
test("rejects a superseded suggestion even when transport ignores cancellation", async () => {
  const controller = new AbortController();
  vi.stubGlobal(
    "fetch",
    vi.fn().mockResolvedValue(Response.json({ items: [] })),
  );
  const result = suggestCities("ca", "en", controller.signal);
  controller.abort();
  await expect(result).rejects.toMatchObject({ name: "AbortError" });
});
