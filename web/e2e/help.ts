import { expect, request, type APIRequestContext, type Browser, type Page } from "@playwright/test";

/** The session of the first account, kept by setup.spec.ts. */
export const ADMIN = "test-results/admin.json";
export const SECRET = "only for this test";
export const TONES = [
  { id: "a4", name: "Tone A4", url: "http://tones/440.mp3", color: "#6aa5ff" },
  { id: "a5", name: "Tone A5", url: "http://tones/880.mp3", color: "#ff9a4a" },
  { id: "dead", name: "Dead", url: "http://tones/nothing.mp3", color: "#ffd84f" },
];

export const api = (storageState?: string) => request.newContext({ baseURL: process.env.BASE_URL, ignoreHTTPSErrors: true, storageState });
export const put = async (who: APIRequestContext, path: string, data: unknown) => (await who.put(`/api/${path}`, { data })).status();
/** Everything back to a known start: tone A4, flat, plan off and empty, no music or sounds of our own. */
export async function reset(admin: APIRequestContext) {
  const ok = async (path: string, data: unknown) => {
    const r = await admin.put(`/api/${path}`, { data });
    expect(r.status(), `${path}: ${await r.text()}`).toBe(200);
    return r.json();
  };
  const library = await (await admin.get("/api/library")).json();
  for (const p of library.playlists) expect((await admin.delete(`/api/library/playlists/${p.id}`)).status()).toBe(200);
  const now = await ok("radio/plan", { on: false });
  await ok("radio/stations", { stations: TONES, version: now.radio.planVersion });
  await ok("radio/slots", { slots: [], version: now.radio.planVersion + 1 });
  await ok("radio/alarms", { alarms: [], version: now.radio.planVersion + 2 });
  for (const s of library.sounds.filter((x: { builtIn: boolean }) => !x.builtIn)) expect((await admin.delete(`/api/library/${s.id}`)).status()).toBe(200);
  await ok("radio/paused", { paused: false });
  await admin.delete("/api/effects");
  await ok("radio/eq", { gains: Array(10).fill(0) });
  await ok("radio/volume", { volume: 0.7 });
  await ok("radio/station", { id: "a4" });
}
export async function setSlots(admin: APIRequestContext, slots: object[]) {
  const { radio } = await (await admin.put("/api/radio/paused", { data: { paused: false } })).json();
  expect(await put(admin, "radio/slots", { slots, version: radio.planVersion })).toBe(200);
}

/** Day and minute in Amsterdam, as the week plan counts them. */
export function amsterdam() {
  const p = Object.fromEntries(
    new Intl.DateTimeFormat("en-GB", { timeZone: "Europe/Amsterdam", weekday: "short", hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" })
      .formatToParts(new Date())
      .map((x) => [x.type, x.value]),
  );
  return { day: ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"].indexOf(p.weekday), minute: Number(p.hour) * 60 + Number(p.minute), second: Number(p.second) };
}

type Ears = { level: () => number; pitch: () => number; longest: number };
/** Analysers of our own on the received sound, so the page cannot vouch for itself. */
export async function tap(page: Page) {
  await page.evaluate(() => {
    const ctx = new AudioContext();
    const quick = new AnalyserNode(ctx, { fftSize: 1024 });
    const fine = new AnalyserNode(ctx, { fftSize: 16384, smoothingTimeConstant: 0 });
    let from: unknown = null;
    const data = new Float32Array(1024);
    const bins = new Float32Array(8192);
    const follow = () => {
      const stream = document.querySelector("audio")?.srcObject as MediaStream | null | undefined;
      if (!stream || stream === from) return;
      from = stream;
      const node = ctx.createMediaStreamSource(stream);
      node.connect(quick);
      node.connect(fine);
    };
    const ears: Ears = {
      level: () => {
        follow();
        quick.getFloatTimeDomainData(data);
        return Math.sqrt(data.reduce((s, x) => s + x * x, 0) / data.length);
      },
      pitch: () => {
        fine.getFloatFrequencyData(bins);
        return (bins.indexOf(Math.max(...bins)) * ctx.sampleRate) / 16384;
      },
      longest: 0,
    };
    Object.assign(window, { ears });
    let quiet = 0;
    let last = performance.now();
    setInterval(() => {
      const now = performance.now();
      quiet = ears.level() < 0.01 ? quiet + now - last : 0;
      ears.longest = Math.max(ears.longest, quiet);
      last = now;
    }, 10);
  });
}
export type WithEars = { ears: Ears };
export const level = (page: Page) => page.evaluate(() => (window as unknown as WithEars).ears.level());
export const pitch = (page: Page) => page.evaluate(() => Math.round((window as unknown as WithEars).ears.pitch()));
/** Milliseconds from sending a command until this page hears the level cross a line. */
export async function timeUntil(page: Page, line: number, goal: "above" | "below", command: () => Promise<unknown>) {
  const heard = page.evaluate(
    ([line, above]) =>
      new Promise<number>((done) => {
        const t = setInterval(() => {
          if ((window as unknown as WithEars).ears.level() > (line as number) !== above) return;
          clearInterval(t);
          done(Date.now());
        }, 5);
      }),
    [line, goal === "above"],
  );
  const sent = Date.now();
  await command();
  return (await heard) - sent;
}

/**
 * Someone who listens on a page that draws nothing. Delays are timed here. GitHub's computers have no graphics card:
 * drawing the console there holds its page up for 170 ms at times, and that says nothing about the sound.
 */
export async function listener(browser: Browser) {
  const page = await (await browser.newContext({ ignoreHTTPSErrors: true, storageState: undefined, baseURL: process.env.BASE_URL })).newPage();
  await page.route("**/blank", (r) => r.fulfill({ contentType: "text/html", body: "<button>Listen</button><audio></audio>" }));
  await page.goto("/blank");
  await page.getByRole("button").click(); // Without a click there is no sound.
  await page.evaluate(async () => {
    const pc = new RTCPeerConnection();
    pc.addTransceiver("audio", { direction: "recvonly" });
    pc.ontrack = (e) => {
      const el = document.querySelector("audio")!;
      el.srcObject = e.streams[0];
      void el.play();
    };
    await pc.setLocalDescription(await pc.createOffer());
    while (pc.iceGatheringState !== "complete") await new Promise((ok) => setTimeout(ok, 20));
    const answer = await fetch("/live/everywhere/whep", { method: "POST", headers: { "Content-Type": "application/sdp" }, body: pc.localDescription!.sdp });
    await pc.setRemoteDescription({ type: "answer", sdp: await answer.text() });
    Object.assign(window, { pc }); // Or the browser may clean it up.
  });
  await tap(page);
  await expect.poll(() => level(page), { timeout: 20_000 }).toBeGreaterThan(0.02);
  return page;
}

/** Opens the console and listens on it. */
export async function listenOnConsole(page: Page) {
  await page.goto("/");
  await page.getByRole("button", { name: "Listen here" }).click();
  await expect(page.getByRole("button", { name: "Listening" })).toBeVisible({ timeout: 10_000 });
  await tap(page);
  await expect.poll(() => level(page), { timeout: 20_000 }).toBeGreaterThan(0.02);
}
