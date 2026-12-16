import { execFileSync } from "node:child_process";
import { expect, test, type APIRequestContext, type Page } from "@playwright/test";
import { ADMIN, api, level, listener, pitch, put, reset, tap, timeUntil, type WithEars } from "./help";

// The speaker page against engine, ffmpeg, MediaMTX, WHEP and this browser, with things breaking on the way.
const ENGINE = "http://127.0.0.1:18080";
const compose = (...args: string[]) =>
  execFileSync("docker", ["compose", "-f", "../compose.yaml", "-f", "../compose.verify.yaml", ...args], { stdio: "pipe" }).toString();

const title = (p: Page) => p.getByRole("heading", { level: 1 });
async function open(p: Page, url: string) {
  await p.goto(url);
  await expect(title(p)).toHaveText(/On air|Ready/, { timeout: 20_000 });
  const start = p.getByRole("button", { name: "Start speaker" });
  if (await start.isVisible()) await start.click();
  await expect(title(p)).toHaveText("On air");
  await tap(p);
  await expect.poll(() => level(p), { timeout: 10_000 }).toBeGreaterThan(0.02);
}
const longest = (p: Page) => p.evaluate(() => (window as unknown as WithEars).ears.longest);
const forget = (p: Page) => p.evaluate(() => void ((window as unknown as WithEars).ears.longest = 0));

test.describe.configure({ mode: "serial" });
let page: Page;
let admin: APIRequestContext;
test.beforeAll(async ({ browser }) => {
  admin = await api(ADMIN);
  await reset(admin);
  page = await (await browser.newContext({ ignoreHTTPSErrors: true })).newPage();
  await open(page, "/speaker");
});
test.afterAll(() => page?.close());

test("the engine's sound reaches the speaker, and it is the right sound", async () => {
  await expect.poll(() => pitch(page)).toBeGreaterThan(434);
  expect(await pitch(page)).toBeLessThan(446);
  // The needle needs a moment to swing up after the page opens.
  const angle = () => page.evaluate(() => Number(/rotate\((-?[\d.]+)/.exec(document.querySelector<SVGGElement>(".vu-hand:last-of-type")!.style.transform)![1]));
  await expect.poll(angle).toBeGreaterThan(-35);
});

test("a phone without the certificate can listen over plain HTTP", async ({ browser }) => {
  // Browsers treat localhost as secure, so this uses a name they do not trust.
  const phone = await (await browser.newContext()).newPage();
  await open(phone, `http://radio.test:${process.env.HTTP_PORT}/speaker`);
  expect(await phone.evaluate(() => isSecureContext)).toBe(false);
  await phone.close();
});

test("pause is heard within 500 ms, and resume brings the sound back", async ({ browser }) => {
  const ear = await listener(browser);
  const times: number[] = [];
  for (let i = 0; i < 5; i++) {
    for (const paused of [true, false]) {
      times.push(await timeUntil(ear, 0.01, paused ? "below" : "above", () => put(admin, "radio/paused", { paused })));
      await page.waitForTimeout(700);
    }
  }
  times.sort((a, b) => a - b);
  console.log(`MEASURED pause to audible: median ${times[5]} ms, worst ${times[9]} ms`);
  expect(times[9]).toBeLessThan(500);
});

test("changing the station leaves no hole in the sound", async () => {
  await forget(page);
  for (const [id, hz] of [["a5", 880], ["a4", 440], ["a5", 880]] as const) {
    expect(await put(admin, "radio/station", { id })).toBe(200);
    await expect.poll(async () => Math.abs((await pitch(page)) - hz), { timeout: 10_000 }).toBeLessThan(8);
  }
  const hole = await longest(page);
  console.log(`MEASURED longest silence during station changes: ${Math.round(hole)} ms`);
  expect(hole).toBeLessThan(100);
});

test("the sound plays on while the API restarts, and everyone stays signed in", async () => {
  await forget(page);
  const began = Date.now();
  compose("restart", "api");
  console.log(`MEASURED API restart: ${Date.now() - began} ms`);
  await page.waitForTimeout(3000);
  expect(await longest(page)).toBeLessThan(100);
  await expect(title(page)).toHaveText("On air", { timeout: 15_000 });
  await expect.poll(() => put(admin, "radio/volume", { volume: 0.7 }), { timeout: 15_000 }).toBe(200);
});

test("the sound comes back by itself after the encoder is killed", async () => {
  compose("exec", "-T", "engine", "sh", "-c", "for p in /proc/[0-9]*; do grep -qa [l]ibopus $p/cmdline 2>/dev/null && kill -9 ${p#/proc/}; done; true");
  const began = Date.now();
  await expect.poll(() => level(page), { timeout: 5000, intervals: [50] }).toBeLessThan(0.01);
  await expect.poll(() => level(page), { timeout: 20_000, intervals: [100] }).toBeGreaterThan(0.02);
  console.log(`MEASURED back after encoder crash: ${Date.now() - began} ms`);
});

test("the audio thread did not allocate, skip or drop", async () => {
  const s = await (await fetch(`${ENGINE}/healthz`)).json();
  console.log(`MEASURED engine: ${s.frames} frames, slowest ${s.slowestFrameMs} ms, skipped ${s.skipped}, underruns ${s.underruns}`);
  expect(s.audioThreadAllocated).toBe(0);
  expect(s.skipped).toBe(0);
  expect(s.underruns).toBe(0);
});

test("the engine remembers what to play: it restarts without the API", async () => {
  compose("stop", "api");
  compose("restart", "engine");
  const began = Date.now();
  await forget(page);
  await expect.poll(() => level(page), { timeout: 30_000, intervals: [100] }).toBeGreaterThan(0.02);
  await expect.poll(async () => Math.abs((await pitch(page)) - 880), { timeout: 10_000 }).toBeLessThan(8);
  console.log(`MEASURED sound after an engine restart without API: ${Date.now() - began} ms`);
  compose("start", "api");
  await expect(title(page)).toHaveText("On air", { timeout: 30_000 });
});
