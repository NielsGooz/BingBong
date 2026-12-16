import { mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { expect, test, type APIRequestContext, type Page } from "@playwright/test";
import { ADMIN, api, level, listener, listenOnConsole, pitch, put, reset, SECRET, timeUntil } from "./help";

/** The microphone of the test browser: 1 kHz in four "syllables" a second, because browsers filter a steady tone out as noise. */
function voice() {
  const rate = 48000;
  const wav = Buffer.alloc(44 + rate * 20);
  wav.write("RIFF", 0);
  wav.writeUInt32LE(wav.length - 8, 4);
  wav.write("WAVEfmt ", 8);
  wav.writeUInt32LE(16, 16);
  [1, 1].forEach((x, i) => wav.writeUInt16LE(x, 20 + i * 2));
  wav.writeUInt32LE(rate, 24);
  wav.writeUInt32LE(rate * 2, 28);
  [2, 16].forEach((x, i) => wav.writeUInt16LE(x, 32 + i * 2));
  wav.write("data", 36);
  wav.writeUInt32LE(wav.length - 44, 40);
  for (let i = 0; i < rate * 10; i++) wav.writeInt16LE(12000 * Math.sin((2 * Math.PI * 1000 * i) / rate) * Math.max(0, Math.sin((2 * Math.PI * 4 * i) / rate)), 44 + i * 2);
  const file = join(mkdtempSync(join(tmpdir(), "bingbong-")), "voice.wav");
  writeFileSync(file, wav);
  return file;
}
test.use({
  storageState: ADMIN,
  launchOptions: { args: ["--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream", "--mute-audio", `--use-file-for-fake-audio-capture=${voice()}`] },
});

let admin: APIRequestContext;
test.beforeAll(async () => void (admin = await api(ADMIN)));
test.beforeEach(() => reset(admin));
const button = (page: Page) => page.locator(".talk > button");
const state = (page: Page, is: string, timeout = 5000) => expect(page.locator(".talk")).toHaveAttribute("data-talk", is, { timeout });

test("hold to talk: everyone hears the chime within 700 ms and then the voice, and sees who talks", async ({ page, browser }) => {
  test.setTimeout(120_000); // Five messages, with the waiting time after each.
  // The listener has no account and the music is paused, so every sound is the intercom.
  const other = await (await browser.newContext({ ignoreHTTPSErrors: true, storageState: undefined, viewport: { width: 1280, height: 900 } })).newPage();
  await other.goto(process.env.BASE_URL!);
  await page.goto("/");
  await page.getByRole("button", { name: "Listen here" }).click();
  await expect(page.getByRole("button", { name: "Listening" })).toBeVisible({ timeout: 10_000 });
  await listenOnConsole(other);
  await expect(button(other)).toContainText("needs an account");
  const ear = await listener(browser);
  expect(await put(admin, "radio/paused", { paused: true })).toBe(200);
  await expect.poll(() => level(other)).toBeLessThan(0.001);

  const times: number[] = [];
  for (let i = 0; i < 5; i++) {
    await button(page).hover();
    times.push(await timeUntil(ear, 0.02, "above", () => page.mouse.down()));
    await state(page, "recording");
    expect(await page.evaluate(() => document.querySelector("audio")!.muted)).toBe(true);
    await expect(button(other)).toContainText("Admin is talking");
    if (i === 0) {
      // "Attention please" fits on a small phone.
      await other.setViewportSize({ width: 320, height: 667 });
      const [right, width] = await other.getByRole("heading", { level: 1 }).evaluate((h) => {
        const range = document.createRange();
        range.selectNodeContents(h);
        return [range.getBoundingClientRect().right, innerWidth];
      });
      expect(right).toBeLessThan(width - 16);
      await other.setViewportSize({ width: 1280, height: 900 });
    }
    await page.waitForTimeout(1500);
    await page.mouse.up();
    await state(page, "sending");
    // All that was said comes after the chime, so most of it is still to be heard.
    await expect.poll(() => pitch(other), { timeout: 3000, intervals: [50] }).toBeGreaterThan(980);
    expect(await pitch(other)).toBeLessThan(1020);
    await state(page, "idle", 8000);
    await expect.poll(() => level(other), { timeout: 3000 }).toBeLessThan(0.001);
    await expect(button(other)).toContainText("needs an account");
    await expect.poll(() => page.evaluate(() => document.querySelector("audio")!.muted)).toBe(false);
    if (i === 0) {
      // Nobody can keep the channel: the same person waits five seconds.
      await page.mouse.down();
      await expect(page.locator(".notice")).toContainText(/You can talk again in \d seconds/);
      await page.mouse.up();
    }
    await page.waitForTimeout(5200);
  }
  const first = times[0]; // The microphone opens during this one.
  times.sort((a, b) => a - b);
  console.log(`MEASURED talk button to the chime on another device: first ${first} ms, median ${times[2]} ms, worst ${times[4]} ms`);
  expect(times[4]).toBeLessThan(700);
});

test("the chime does not wait for a slow microphone, and a broken one gives the channel back", async ({ page, browser }) => {
  await page.addInitScript(() => {
    const open = navigator.mediaDevices.getUserMedia.bind(navigator.mediaDevices);
    navigator.mediaDevices.getUserMedia = async (what) => {
      await new Promise((ok) => setTimeout(ok, 1000));
      if (sessionStorage.broken) throw new Error("broken");
      return open(what);
    };
  });
  const ear = await listener(browser);
  expect(await put(admin, "radio/paused", { paused: true })).toBe(200);
  await expect.poll(() => level(ear)).toBeLessThan(0.001);
  await page.goto("/");
  await expect(button(page)).toContainText("everyone hears you");
  await button(page).hover();
  expect(await timeUntil(ear, 0.02, "above", () => page.mouse.down())).toBeLessThan(700);
  await state(page, "asking", 500); // The button does not say "Speak now" too early.
  await state(page, "recording");
  await page.waitForTimeout(1500);
  await page.mouse.up();
  await expect.poll(() => pitch(ear), { timeout: 3000, intervals: [50] }).toBeGreaterThan(980);
  await state(page, "idle", 8000);

  await page.evaluate(() => (sessionStorage.broken = "yes"));
  await page.reload();
  await expect(button(page)).toContainText("everyone hears you");
  await page.waitForTimeout(5200);
  await button(page).hover();
  await page.mouse.down();
  await expect(page.locator(".notice")).toContainText("The microphone is blocked");
  await page.mouse.up();
  await state(page, "idle");
  await expect.poll(() => level(ear), { timeout: 5000 }).toBeLessThan(0.001);
  await page.waitForTimeout(5200); // The waiting time of the same person, before the next test.
});

test("the music goes down under a message and comes back", async ({ page, browser }) => {
  const other = await (await browser.newContext({ ignoreHTTPSErrors: true, storageState: undefined, viewport: { width: 1280, height: 900 } })).newPage();
  await other.goto(process.env.BASE_URL!);
  await listenOnConsole(other);
  await page.goto("/");
  await expect(button(page)).toContainText("everyone hears you");
  const before = await level(other);
  // With the space bar this time.
  await page.locator("h1").click();
  await page.keyboard.down("Space");
  await state(page, "recording");
  await page.waitForTimeout(2000);
  await expect.poll(() => pitch(other), { timeout: 3000, intervals: [50] }).toBeGreaterThan(980); // No longer the music at 440 Hz.
  await page.keyboard.up("Space");
  await state(page, "idle", 10_000);
  await expect.poll(async () => Math.abs((await level(other)) / before - 1), { timeout: 5000 }).toBeLessThan(0.1);
  expect(await pitch(other)).toBeLessThan(450);
  // A short press is a mistake. Nobody hears it.
  await page.keyboard.press("Space");
  await expect(page.locator(".notice")).toContainText("Too short");
  await page.waitForTimeout(600);
  expect(await pitch(other)).toBeLessThan(450);
});

test("an announcement is spoken to everyone, the next ones wait for their turn, and one can be stopped", async ({ page, browser }) => {
  test.setTimeout(120_000); // Three voices are made, and that is slow on a small computer.
  const long = "Goedemorgen! Vandaag wordt het een zonnige dag met temperaturen rond de 21 graden.";
  const other = await (await browser.newContext({ ignoreHTTPSErrors: true, storageState: undefined, viewport: { width: 1280, height: 900 } })).newPage();
  await other.goto(process.env.BASE_URL!);
  await listenOnConsole(other);
  await expect(other.getByRole("textbox", { name: "Announcement" })).toBeDisabled();
  expect(await put(admin, "radio/paused", { paused: true })).toBe(200);
  await expect.poll(() => level(other)).toBeLessThan(0.001);
  await page.goto("/");
  await page.getByRole("textbox", { name: "Announcement" }).fill(long);
  const ms = await timeUntil(other, 0.02, "above", () => page.getByRole("button", { name: "Announce", exact: true }).click());
  const list = page.getByRole("list", { name: "Announcements" }).getByRole("listitem");
  console.log(`MEASURED announcement of 6 seconds, from the click to the chime: ${ms} ms`);
  await expect(other.getByText("Announcement by Admin.")).toBeVisible();
  await expect(page.getByRole("textbox", { name: "Announcement" })).toHaveValue("");
  // The chime takes 1.25 s and the sentence 6.2 s. It is speech, so there are short pauses in it.
  await other.waitForTimeout(1500);
  let loud = 0;
  for (let i = 0; i < 40; i++) {
    if ((await level(other)) > 0.02) loud++;
    await other.waitForTimeout(100);
  }
  expect(loud).toBeGreaterThan(20);
  await expect(list).toHaveCount(0, { timeout: 8000 });

  // Someone talks until two more are ready. Both wait, and then they play one after the other.
  await button(page).hover();
  await page.mouse.down();
  await state(page, "recording");
  for (const text of ["De lunch staat klaar.", long]) expect((await admin.post("/api/announcements", { data: { text, voice: "noor", shittiness: 50 }, timeout: 60_000 })).ok()).toBe(true);
  await expect(list).toHaveText([/De lunch staat klaar/, /Goedemorgen/]);
  await expect(button(other)).toContainText("Admin is talking");
  expect(await page.evaluate(() => [innerWidth, document.documentElement.scrollWidth])).toEqual([1440, 1440]);
  await page.mouse.up();
  await expect(other.getByText("Announcement by Admin.")).toBeVisible({ timeout: 10_000 });
  await expect(list).toHaveText([/Goedemorgen/], { timeout: 10_000 });
  await expect.poll(() => level(other), { timeout: 5000 }).toBeGreaterThan(0.02);
  await page.getByRole("button", { name: /^Stop: Goedemorgen/ }).click();
  await expect(list).toHaveCount(0);
  await expect.poll(() => level(other), { timeout: 1500 }).toBeLessThan(0.001);
});

test("without the permission the button does nothing, and neither does the address behind it", async ({ browser }) => {
  expect((await admin.post("/api/users", { data: { name: "Quiet", password: SECRET, permissions: ["music", "effects"] } })).status()).toBe(200);
  const context = await browser.newContext({ ignoreHTTPSErrors: true, storageState: undefined, viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  await page.goto(process.env.BASE_URL!);
  await page.evaluate((password) => fetch("/api/login", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ name: "Quiet", password }) }), SECRET);
  await page.reload();
  await expect(button(page)).toContainText("your account may not talk");
  await button(page).hover();
  await page.mouse.down();
  await expect(page.locator(".notice")).toContainText("Your account may not use the intercom.");
  await page.mouse.up();
  const opened = await page.evaluate(
    () =>
      new Promise((done) => {
        const s = new WebSocket(`wss://${location.host}/api/talk?rate=48000&shittiness=50`);
        s.onopen = () => done(true);
        s.onerror = () => done(false);
      }),
  );
  expect(opened).toBe(false);
});
