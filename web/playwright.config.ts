import { defineConfig } from "@playwright/test";

// Runs against the real containers on an empty database. Started by verify.sh.
// CHANNEL=msedge uses the Edge on this PC. Without it, Playwright's own Chromium is needed.
export default defineConfig({
  testDir: "e2e",
  timeout: 45_000,
  workers: 1,
  projects: [
    { name: "setup", testMatch: "setup.spec.ts" },
    { name: "radio", testIgnore: "setup.spec.ts", dependencies: ["setup"] },
  ],
  use: {
    baseURL: process.env.BASE_URL,
    ignoreHTTPSErrors: true,
    channel: process.env.CHANNEL,
    viewport: { width: 1440, height: 1060 },
    permissions: ["microphone"],
    launchOptions: { args: ["--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream", "--mute-audio", "--host-resolver-rules=MAP radio.test 127.0.0.1"] },
  },
});
