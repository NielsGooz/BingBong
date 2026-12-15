import { defineConfig } from "@playwright/test";

// CHANNEL=msedge uses the Edge on this PC. Without it, Playwright's own Chromium is needed.
// BASE_URL points at the containers (see verify.sh). Without it the tests start the dev server.
const live = process.env.BASE_URL;
export default defineConfig({
  testDir: "e2e",
  testIgnore: live ? undefined : "live.spec.ts",
  timeout: 45_000,
  workers: 1,
  use: {
    baseURL: live ?? "http://localhost:3000",
    ignoreHTTPSErrors: true,
    channel: process.env.CHANNEL,
    viewport: { width: 1440, height: 1060 },
    permissions: ["microphone"],
    launchOptions: { args: ["--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream", "--mute-audio", "--host-resolver-rules=MAP radio.test 127.0.0.1"] },
  },
  webServer: live ? undefined : { command: "pnpm dev", url: "http://localhost:3000", reuseExistingServer: true },
});
