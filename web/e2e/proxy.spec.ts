import { expect, test } from "@playwright/test";
import { ADMIN, api, level, listenOnConsole, reset } from "./help";

// The same server once more, now behind deploy/proxy/bingbong.conf.
const PROXY = process.env.PROXY_URL!;
test.use({ storageState: ADMIN, baseURL: PROXY });

test("behind a proxy of your own: live state, sound, commands, uploads and the intercom", async ({ page, request }) => {
  await reset(await api(ADMIN));
  const errors: string[] = [];
  page.on("pageerror", (e) => errors.push(e.message));
  const sockets: string[] = [];
  page.on("websocket", (s) => sockets.push(s.url()));
  await page.goto("/");
  await listenOnConsole(page);
  expect(page.url().startsWith(PROXY)).toBe(true);
  expect(sockets.some((s) => s.startsWith(PROXY.replace("https", "wss") + "/hub"))).toBe(true);

  await page.getByRole("button", { name: "Pause" }).click();
  await expect.poll(() => level(page)).toBeLessThan(0.001);

  // Far over the 1 MB that nginx takes by default. It is no sound, so BingBong itself must be the one to refuse it.
  const upload = await request.post("/api/library?name=big.wav&effect=false", { data: Buffer.alloc(20_000_000), timeout: 30_000 });
  expect(upload.status()).toBe(400);
  expect((await upload.json()).error).toBeTruthy();

  await page.locator(".talk > button").hover();
  await page.mouse.down();
  await expect(page.locator(".talk")).toHaveAttribute("data-talk", "recording");
  await expect(page.getByText("You're on")).toBeVisible();
  await page.waitForTimeout(1000);
  await page.mouse.up();
  await expect(page.locator(".talk")).toHaveAttribute("data-talk", "idle", { timeout: 8000 });
  await expect(page.locator(".notice")).toHaveCount(0); // It was played, and nobody refused it.
  const said = (await (await request.get("/api/activity")).json())[0].what;
  expect(said).toContain("talked over the intercom");
  expect(errors).toEqual([]);
});
