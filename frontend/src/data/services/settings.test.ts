import { describe, expect, it } from "vitest";

import { getApiBaseUrl, resolveApiBaseUrl } from "./settings";

describe("getApiBaseUrl", () => {
  it.each([undefined, "", "   "])(
    "uses the local API URL when the configured value is %p",
    (value) => {
      expect(getApiBaseUrl(value)).toBe("http://localhost:5185/api");
    },
  );

  it("removes every trailing slash", () => {
    expect(getApiBaseUrl("http://localhost:5185/api///")).toBe(
      "http://localhost:5185/api",
    );
  });

  it("preserves an HTTPS origin and path", () => {
    expect(getApiBaseUrl("https://api.reservely.example/v1")).toBe(
      "https://api.reservely.example/v1",
    );
  });

  it("rejects an invalid URL", () => {
    expect(() => getApiBaseUrl("reservely-api")).toThrow(
      "Invalid API base URL",
    );
  });
});

describe("resolveApiBaseUrl", () => {
  it("prefers the container-internal API URL for server-side requests", () => {
    expect(
      resolveApiBaseUrl(
        "http://backend:8080/api/",
        "http://localhost:5185/api",
      ),
    ).toBe("http://backend:8080/api");
  });

  it("uses the public API URL outside containers", () => {
    expect(resolveApiBaseUrl(undefined, "https://api.reservely.test/api/"))
      .toBe("https://api.reservely.test/api");
  });

  it("uses the local API URL when neither environment variable is set", () => {
    expect(resolveApiBaseUrl(undefined, undefined)).toBe(
      "http://localhost:5185/api",
    );
  });
});
