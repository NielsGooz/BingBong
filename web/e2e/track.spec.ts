import { expect, test, webkit, type APIRequestContext, type Page } from "@playwright/test";
import { ADMIN, api, listenOnConsole, pitch, put, reset, TONES } from "./help";

// A station that sends track text, see station.mjs. The tone tells which song really sounds.
const SONGS = [
  { hz: 440, title: "Fu gee la", artist: "Fugees" },
  { hz: 880, title: "Homewrecker", artist: "sombr" },
];
const headline = (p: Page) => p.locator(".readout h1");
let admin: APIRequestContext;

test.use({ storageState: ADMIN });
test.beforeEach(async () => {
  admin = await api(ADMIN);
  await reset(admin);
  const { radio } = await (await admin.put("/api/radio/paused", { data: { paused: false } })).json();
  const stations = [...TONES, { id: "songs", name: "Songs", url: "http://station:8000/", color: "#9be67c" }];
  expect(await put(admin, "radio/stations", { stations, version: radio.planVersion })).toBe(200);
});

test("title, artist and cover are shown, and change together with the sound", async ({ page, browser }) => {
  test.setTimeout(90_000); // A song lasts 12 s here.
  await listenOnConsole(page);
  await expect(headline(page)).toHaveText("Tone A4");
  const pixel = Buffer.from("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==", "base64");
  expect((await admin.put("/api/radio/stations/songs/logo", { data: pixel })).status()).toBe(200);
  expect(await put(admin, "radio/station", { id: "songs" })).toBe(200);
  // A phone without the certificate sees the same, cover included.
  const phone = await (await browser.newContext()).newPage();
  // Some browsers wait for a click before they play sound.
  await phone.addLocatorHandler(phone.getByRole("button", { name: "Start speaker" }), (b) => b.click());
  await phone.goto(`http://radio.test:${process.env.HTTP_PORT}/speaker`);

  await expect(headline(page)).toHaveText(/Fu gee la|Homewrecker/, { timeout: 15_000 });
  const gaps: number[] = [];
  for (let i = 0; i < 3; i++) {
    const before = (await headline(page).textContent())!;
    const next = SONGS.find((s) => s.title !== before)!;
    const heard = expect.poll(async () => Math.abs((await pitch(page)) - next.hz), { timeout: 20_000, intervals: [50] }).toBeLessThan(12).then(() => Date.now());
    const seen = expect(headline(page)).toHaveText(next.title, { timeout: 20_000 }).then(() => Date.now());
    gaps.push((await seen) - (await heard));
    await expect(page.locator(".readout .artist")).toHaveText(next.artist);
    await expect.poll(() => page.locator(".readout > .artwork").evaluate((x: HTMLImageElement) => x.naturalWidth)).toBeGreaterThan(0);
    await expect(phone.getByRole("heading", { level: 1 })).toHaveText(next.title);
    await expect.poll(() => phone.locator(".speaker-text > .artwork").evaluate((x: HTMLImageElement) => x.naturalWidth)).toBeGreaterThan(0);
  }
  // With a cover the logo is small, and nothing runs into the dial.
  const bottom = async (what: string) => page.locator(what).evaluate((x) => x.getBoundingClientRect().bottom);
  expect((await page.locator(".readout .station .artwork").boundingBox())!.height).toBeLessThan(40);
  const dial = (await page.locator(".dial").boundingBox())!.y;
  expect(await bottom(".readout > p")).toBeLessThan(dial);
  expect(await bottom(".readout > .artwork")).toBeLessThan(dial);
  // Every browser on an iPhone is Safari inside, and that lays out pictures differently.
  const safari = await webkit.launch({ args: [] }); // Without the options for Edge.
  const iphone = await safari.newPage({ ignoreHTTPSErrors: true, viewport: { width: 375, height: 667 }, isMobile: true, hasTouch: true, storageState: ADMIN });
  await iphone.goto(process.env.BASE_URL!);
  const cover = iphone.locator(".readout > .artwork:not([data-logo=true])");
  await expect.poll(() => cover.evaluate((x: HTMLImageElement) => x.naturalWidth)).toBeGreaterThan(0);
  await iphone.waitForTimeout(700); // The picture grows into place.
  const box = (await cover.boundingBox())!;
  expect(box.height).toBeCloseTo(box.width, 0);
  expect(box.y + box.height).toBeLessThanOrEqual((await iphone.locator(".readout > p").boundingBox())!.y);
  await safari.close();
  // The station sends its text 0.6 s after the start of a song, see station.mjs.
  console.log(`MEASURED title against sound: ${gaps.join(", ")} ms, of which 600 ms is the station itself`);
  for (const g of gaps) expect(Math.abs(g - 600)).toBeLessThan(700);
  expect(await page.evaluate(() => navigator.mediaSession.metadata?.artist)).toMatch(/Songs$/);

  // Another station, and the old song is gone at once.
  expect(await put(admin, "radio/station", { id: "a4" })).toBe(200);
  await expect(headline(page)).toHaveText("Tone A4");
  await expect(page.locator(".readout .artwork")).toHaveCount(0);
  await phone.close();
});

test("a logo is uploaded, shown to everyone and removed", async ({ page, browser }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Edit stations" }).click();
  const logo = page.getByLabel("Logo of Tone A4");
  await logo.setInputFiles({ name: "notes.png", mimeType: "image/png", buffer: Buffer.from("no picture") });
  await expect(page.locator("p[role=alert]")).toHaveText(/notes\.png is not a picture/);
  // Even a drawing works: the page turns it into a small picture first.
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="900" height="450"><rect width="900" height="450" fill="red"/></svg>`;
  await logo.setInputFiles({ name: "logo.svg", mimeType: "image/svg+xml", buffer: Buffer.from(svg) });
  const visitor = await (await browser.newContext({ ignoreHTTPSErrors: true })).newPage();
  await visitor.goto("/");
  const picture = visitor.locator(".readout > .artwork");
  await expect.poll(() => picture.evaluate((x: HTMLImageElement) => [x.naturalWidth, x.naturalHeight])).toEqual([320, 160]);
  await page.getByRole("button", { name: "Remove the logo of Tone A4" }).click();
  await expect(picture).toHaveCount(0);
  await visitor.close();
});

test("a station with another clock keeps its buffer", async () => {
  expect(await put(admin, "radio/station", { id: "songs" })).toBe(200);
  const state = async () => (await fetch("http://127.0.0.1:18080/healthz")).json();
  await expect.poll(async () => (await state()).sourceId).toBe("songs");
  await new Promise((r) => setTimeout(r, 15_000));
  const s = await state();
  console.log(`MEASURED buffer ${s.inHand} s, speed ${s.speedPpm} ppm, underruns ${s.underruns}`);
  expect(s.signal).toBe("on");
  expect(s.inHand).toBeGreaterThan(1.5);
  expect(s.audioThreadAllocated).toBe(0);
});
