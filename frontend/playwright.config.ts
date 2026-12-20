import { defineConfig } from "@playwright/test";

const baseURL = "http://127.0.0.1:3197";
export default defineConfig({
  testDir: "e2e",
  timeout: 60000,
  expect: { timeout: 15000 },
  outputDir: "../.superpowers/playwright-results",
  use: {
    baseURL,
    launchOptions: { executablePath: process.env.PLAYWRIGHT_EXECUTABLE_PATH },
  },
  webServer: {
    command: "pnpm exec next dev --webpack --hostname 127.0.0.1 --port 3197",
    url: baseURL + "/en",
    timeout: 120000,
    env: { NEXT_PUBLIC_API_BASE_URL: baseURL + "/api" },
  },
});
