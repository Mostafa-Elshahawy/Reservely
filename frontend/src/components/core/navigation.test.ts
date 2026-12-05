import { describe, expect, it } from "vitest";

import { getNavigationLinks } from "./navigation";

describe("getNavigationLinks", () => {
  it("keeps every route in the active locale", () => {
    expect(getNavigationLinks("en")).toEqual({
      home: "/en",
      destinations: "/en#destinations",
      about: "/en/about-us",
      contact: "/en/contact-us",
    });

    expect(getNavigationLinks("ar")).toEqual({
      home: "/ar",
      destinations: "/ar#destinations",
      about: "/ar/about-us",
      contact: "/ar/contact-us",
    });
  });
});
