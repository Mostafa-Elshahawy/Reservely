import { afterEach, describe, expect, it, vi } from "vitest";

import { ApiInstance } from "./ApiInstance";

describe("ApiInstance", () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("joins the base URL and endpoint with one slash", async () => {
    const fetchStub = vi
      .fn<typeof fetch>()
      .mockResolvedValue(new Response(JSON.stringify({ id: 42 }), { status: 200 }));
    vi.stubGlobal("fetch", fetchStub);
    const api = new ApiInstance("http://localhost:5185/api/", undefined, 0);

    await api.get<{ id: number }>("/flight/all");

    expect(fetchStub).toHaveBeenCalledWith(
      "http://localhost:5185/api/flight/all",
      expect.objectContaining({ method: "GET" }),
    );
  });

  it("returns a parsed JSON response", async () => {
    vi.stubGlobal(
      "fetch",
      vi
        .fn<typeof fetch>()
        .mockResolvedValue(
          new Response(JSON.stringify({ flightNumber: "RV100" }), {
            status: 200,
          }),
        ),
    );
    const api = new ApiInstance("http://localhost:5185/api", undefined, 0);

    await expect(api.get<{ flightNumber: string }>("/flight/1")).resolves.toEqual({
      flightNumber: "RV100",
    });
  });

  it("merges Headers instances without losing default or request headers", async () => {
    const fetchStub = vi
      .fn<typeof fetch>()
      .mockResolvedValue(new Response(JSON.stringify({ ok: true }), { status: 200 }));
    vi.stubGlobal("fetch", fetchStub);
    const api = new ApiInstance(
      "http://localhost:5185/api",
      new Headers({ "Content-Type": "application/json", "X-Default": "yes" }),
      0,
    );

    await api.get("/flight/all", new Headers({ Authorization: "Bearer token" }));

    const request = fetchStub.mock.calls[0]?.[1];
    const headers = new Headers(request?.headers);
    expect(headers.get("content-type")).toBe("application/json");
    expect(headers.get("x-default")).toBe("yes");
    expect(headers.get("authorization")).toBe("Bearer token");
  });

  it("returns undefined for a no-content response", async () => {
    vi.stubGlobal(
      "fetch",
      vi.fn<typeof fetch>().mockResolvedValue(new Response(null, { status: 204 })),
    );
    const api = new ApiInstance("http://localhost:5185/api", undefined, 0);

    await expect(api.delete("/flight/1")).resolves.toBeUndefined();
  });

  it("returns undefined for a successful response with an empty body", async () => {
    vi.stubGlobal(
      "fetch",
      vi.fn<typeof fetch>().mockResolvedValue(new Response(null, { status: 201 })),
    );
    const api = new ApiInstance("http://localhost:5185/api", undefined, 0);

    await expect(api.post("/flight/create", {})).resolves.toBeUndefined();
  });

  it("does not retry a client error", async () => {
    const fetchStub = vi
      .fn<typeof fetch>()
      .mockImplementation(async () =>
        new Response("Invalid request", { status: 400 })
      );
    vi.stubGlobal("fetch", fetchStub);
    const api = new ApiInstance("http://localhost:5185/api", undefined, 3);

    await expect(api.post("/reservations", {})).rejects.toThrow("status 400");
    expect(fetchStub).toHaveBeenCalledTimes(1);
  });

  it("retries a server error up to the configured count", async () => {
    const fetchStub = vi
      .fn<typeof fetch>()
      .mockImplementation(async () =>
        new Response("Unavailable", { status: 500 })
      );
    vi.stubGlobal("fetch", fetchStub);
    const api = new ApiInstance("http://localhost:5185/api", undefined, 2);

    await expect(api.get("/flight/all")).rejects.toThrow("status 500");
    expect(fetchStub).toHaveBeenCalledTimes(3);
  });
});

it("LostPostIsNotRetried", async () => {
  vi.stubGlobal("fetch", vi.fn().mockRejectedValue(new TypeError("Connection lost")));
  try {
    const api = new ApiInstance("http://localhost:5000/api");
    await expect(api.post("/auth/refresh", undefined)).rejects.toThrow("Connection lost");
    expect(fetch).toHaveBeenCalledTimes(1);
  } finally {
    vi.unstubAllGlobals();
  }
});
