import { defineConfig } from "@playwright/test";

const port = 5189;
const baseURL = "http://127.0.0.1:" + port;
export default defineConfig({
  testDir: "./tests",
  fullyParallel: false,
  workers: 1,
  expect: { timeout: 10000 },
  use: {
    baseURL, locale: "da-DK", timezoneId: "Europe/Copenhagen",
    launchOptions: { executablePath: process.env.PLAYWRIGHT_EXECUTABLE_PATH || undefined },
  },
  webServer: {
    command: "npm run dev -- --host 127.0.0.1 --port " + port + " --strictPort",
    url: baseURL,
    env: { VITE_API_URL: "/api", VITE_MERCANTEC_ISSUER: "https://auth.example.invalid",
      VITE_MERCANTEC_CLIENT_ID: "browser-test", VITE_PUBLIC_HOST: "uptime.example.invalid" },
  },
});
