import { describe, expect, it } from "vitest";

import { getApiBaseUrl } from "./settings";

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
