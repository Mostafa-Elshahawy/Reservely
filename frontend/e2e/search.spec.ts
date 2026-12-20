import { expect, test } from "@playwright/test";

const from = "A".repeat(43);
const to = "B".repeat(42) + "A";
const url =
  "/ar/flights?from=" + from + "&to=" + to + "&date=2099-12-17&passengers=3";

test("keyboard selection, editing, fare preview, filters and back", async ({
  page,
}) => {
  const unexpected: string[] = [];
  await page.route("**/_next/image?*", (route) => route.abort());
  await page.route("**/api/**", (route) => {
    const request = route.request();
    const { pathname, searchParams } = new URL(request.url());
    if (request.method() !== "GET" || !pathname.startsWith("/api/search/"))
      unexpected.push(pathname);
    if (pathname.endsWith("cities")) {
      const cairo = searchParams.get("q") === "ca";
      const city = cairo ? "Cairo" : "London",
        country = cairo ? "Egypt" : "UK";
      return route.fulfill({
        json: {
          items: [
            {
              id: cairo ? from : to,
              city,
              country,
              label: city + ", " + country,
            },
          ],
        },
      });
    }
    return route.fulfill({
      json: {
        items: [
          {
            flightId: 1,
            revision: 2,
            airline: "Air Test",
            flightNumber: "AT123",
            departureAirport: "CAI",
            arrivalAirport: "LHR",
            departureUtc: "2099-12-17T10:00:00Z",
            arrivalUtc: "2099-12-17T15:00:00Z",
            cabins: [{ classType: 0, availableSeats: 5, unitPrice: "0.10" }],
          },
        ],
        projectionAsOfUtc: "2099-12-16T11:00:00Z",
        page: 1,
        pageSize: 20,
        hasNext: false,
        cacheDegraded: false,
      },
    });
  });
  await page.goto("/en");
  await page.getByRole("link", { name: "Search Flights" }).first().click();
  async function pick(name: string, q: string) {
    const field = page.getByRole("combobox", { name, exact: true });
    await field.fill(q);
    await expect(
      page.getByRole("listbox").getByRole("option").first(),
    ).toBeVisible({ timeout: 15000 });
    await field.press("ArrowDown");
    await field.press("Enter");
  }
  await pick("From", "ca");
  await pick("To", "lo");
  await page.locator("input[type=date]").fill("2099-12-17");
  await page.getByRole("combobox", { name: "Passengers" }).selectOption("3");
  await page.getByRole("combobox", { name: "From", exact: true }).fill("Cairo");
  await page.locator("form button[type=submit]").click();
  await expect(page.locator("form").getByRole("alert")).toBeVisible();
  await pick("From", "ca");
  await page.locator("form button[type=submit]").click();
  await expect(page).toHaveURL(/en\/flights\?.*passengers=3/);
  await page.getByRole("button", { name: /Economy/ }).click();
  await expect(page.getByText("0.30")).toBeVisible();
  const sort = page.getByRole("combobox", { name: "Sort by" });
  await sort.selectOption("priceAsc");
  await page.getByRole("button", { name: "Apply filters" }).click();
  await expect(page).toHaveURL(/sort=priceAsc/);
  await expect(page.getByText("0.30")).toHaveCount(0);
  await page.goBack();
  await expect(sort).toHaveValue("departure");
  expect(unexpected).toEqual([]);
});

test("Arabic mobile retries failures and shows an empty page", async ({
  page,
}) => {
  await page.setViewportSize({ width: 360, height: 780 });
  let fail = true;
  await page.route("**/api/search/flights?*", (route) =>
    fail
      ? route.fulfill({ status: 503 })
      : route.fulfill({
          json: {
            items: [],
            projectionAsOfUtc: "2099-12-16T11:00:00Z",
            page: 33,
            pageSize: 30,
            hasNext: true,
          },
        }),
  );
  await page.goto(url + "&page=33&pageSize=30");
  await expect(page.locator("html")).toHaveAttribute("dir", "rtl");
  await expect(
    page.getByRole("button", { name: "إعادة المحاولة" }),
  ).toBeVisible();
  fail = false;
  await page.getByRole("button", { name: "إعادة المحاولة" }).click();
  await expect(page.getByText("لا توجد رحلات مطابقة")).toBeVisible();
  await expect(page.getByRole("button", { name: "التالي" })).toBeDisabled();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(
    360,
  );
});

test("city lookup counts normalized characters and reports rejected input", async ({
  page,
}) => {
  const queries: string[] = [];
  await page.route("**/_next/image?*", (route) => route.abort());
  await page.route("**/api/search/cities?*", (route) => {
    queries.push(new URL(route.request().url()).searchParams.get("q")!);
    return route.fulfill({ status: 400 });
  });
  await page.goto("/en");
  await page.getByRole("link", { name: "Search Flights" }).first().click();
  const field = page.getByRole("combobox", { name: "From" });
  const status = page.locator("form").getByRole("status");
  await field.fill("e\u0301");
  await expect(status).toContainText("Type at least two letters");
  await field.fill("  e\u0301   x ");
  await expect(status).toContainText("Enter 2–64 characters");
  expect(queries).toEqual(["é x"]);
});
