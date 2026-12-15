import { execFileSync } from "node:child_process";
import { expect, test, type Page } from "@playwright/test";

// Runs against the real containers: engine, ffmpeg, MediaMTX, WHEP and this browser. Started by verify.sh.
const ENGINE = "http://127.0.0.1:18080";
const compose = (...args: string[]) =>
  execFileSync("docker", ["compose", "-f", "../compose.yaml", "-f", "../compose.verify.yaml", ...args], { stdio: "pipe" }).toString();
const pause = (paused: boolean) =>
  fetch(`${ENGINE}/paused`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ paused }) });

/** An analyser of our own on the received sound, so the page cannot vouch for itself. */
async function tap(page: Page) {
  await page.evaluate(() => {
    const w = window as unknown as { level: () => number; quiet: number; longest: number };
    const el = document.querySelector("audio")!;
    const ctx = new AudioContext();
    const a = ctx.createAnalyser();
    a.fftSize = 1024;
    let from: MediaStream | null = null;
    const data = new Float32Array(1024);
    w.level = () => {
      if (el.srcObject !== from) {
        from = el.srcObject as MediaStream;
        ctx.createMediaStreamSource(from).connect(a);
      }
      a.getFloatTimeDomainData(data);
      return Math.sqrt(data.reduce((s, x) => s + x * x, 0) / data.length);
    };
    w.quiet = 0;
    w.longest = 0;
    let last = performance.now();
    setInterval(() => {
      const now = performance.now();
      w.quiet = w.level() < 0.02 ? w.quiet + now - last : 0;
      w.longest = Math.max(w.longest, w.quiet);
      last = now;
    }, 10);
  });
}
const level = (page: Page) => page.evaluate(() => (window as unknown as { level: () => number }).level());

test.describe.configure({ mode: "serial" });
let page: Page;
test.beforeAll(async ({ browser }) => {
  await pause(false);
  page = await (await browser.newContext({ ignoreHTTPSErrors: true })).newPage();
  await page.goto("/speaker");
  await expect(page.getByRole("heading", { level: 1 })).toHaveText(/On air|Ready/, { timeout: 20_000 });
  const start = page.getByRole("button", { name: "Start speaker" });
  if (await start.isVisible()) await start.click();
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("On air");
  await tap(page);
});
test.afterAll(async () => {
  await pause(false);
  await page?.close();
});

test("the engine's sound reaches the browser, and it is the right sound", async () => {
  await expect.poll(() => level(page), { timeout: 10_000 }).toBeGreaterThan(0.1);
  const hz = await page.evaluate(async () => {
    const ctx = new AudioContext();
    const a = ctx.createAnalyser();
    a.fftSize = 16384;
    ctx.createMediaStreamSource(document.querySelector("audio")!.srcObject as MediaStream).connect(a);
    await new Promise((r) => setTimeout(r, 1200));
    const d = new Float32Array(a.frequencyBinCount);
    a.getFloatFrequencyData(d);
    return (d.indexOf(Math.max(...d)) * ctx.sampleRate) / a.fftSize;
  });
  expect(Math.abs(hz - 440)).toBeLessThan(6);
});

test("the meters on the page move with the engine", async () => {
  const angle = await page.evaluate(() => Number(/rotate\((-?[\d.]+)/.exec(document.querySelector<SVGGElement>(".vu-hand:last-of-type")!.style.transform)![1]));
  expect(angle).toBeGreaterThan(-30);
});

test("a phone without the certificate can listen over plain HTTP", async ({ browser }) => {
  // Browsers treat localhost as secure, so this uses a name they do not trust.
  const phone = await (await browser.newContext()).newPage();
  await phone.goto(`http://radio.test:${process.env.HTTP_PORT}/speaker`);
  expect(await phone.evaluate(() => isSecureContext)).toBe(false);
  const start = phone.getByRole("button", { name: "Start speaker" });
  const title = phone.getByRole("heading", { level: 1 });
  await expect(title).toHaveText(/On air|Ready/, { timeout: 20_000 });
  if (await start.isVisible()) await start.click();
  await expect(title).toHaveText("On air");
  await tap(phone);
  await expect.poll(() => level(phone), { timeout: 10_000 }).toBeGreaterThan(0.1);
  await phone.close();
});

test("pause is heard within 500 ms, and resume brings the sound back", async () => {
  const times: number[] = [];
  for (let i = 0; i < 5; i++) {
    for (const paused of [true, false]) {
      const heard = page.evaluate(
        (goal) =>
          new Promise<number>((done) => {
            const w = window as unknown as { level: () => number };
            const t = setInterval(() => {
              if (w.level() < 0.02 !== goal) return;
              clearInterval(t);
              done(Date.now());
            }, 5);
          }),
        paused,
      );
      const sent = Date.now();
      await pause(paused);
      times.push((await heard) - sent);
      await page.waitForTimeout(700);
    }
  }
  times.sort((a, b) => a - b);
  console.log(`MEASURED change to audible: median ${times[5]} ms, worst ${times[9]} ms`);
  expect(times[9]).toBeLessThan(500);
});

test("the sound plays on while the API restarts", async () => {
  await page.evaluate(() => void ((window as unknown as { longest: number }).longest = 0));
  const began = Date.now();
  compose("restart", "api");
  console.log(`MEASURED API restart: ${Date.now() - began} ms`);
  await page.waitForTimeout(3000);
  expect(await page.evaluate(() => (window as unknown as { longest: number }).longest)).toBeLessThan(100);
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("On air", { timeout: 15_000 });
});

test("the sound comes back by itself after the encoder is killed", async () => {
  compose("exec", "-T", "engine", "sh", "-c", "for p in /proc/[0-9]*; do grep -qa [l]ibopus $p/cmdline 2>/dev/null && kill -9 ${p#/proc/}; done; true");
  const began = Date.now();
  await expect.poll(() => level(page), { timeout: 5000, intervals: [50] }).toBeLessThan(0.02);
  await expect.poll(() => level(page), { timeout: 20_000, intervals: [100] }).toBeGreaterThan(0.1);
  console.log(`MEASURED back after encoder crash: ${Date.now() - began} ms`);
});

test("the audio thread did not allocate, skip or drop", async () => {
  const s = await (await fetch(`${ENGINE}/healthz`)).json();
  console.log(`MEASURED engine: ${s.frames} frames, slowest ${s.slowestFrameMs} ms, skipped ${s.skipped}, underruns ${s.underruns}`);
  expect(s.audioThreadAllocated).toBe(0);
  expect(s.skipped).toBe(0);
  expect(s.underruns).toBe(0);
});
