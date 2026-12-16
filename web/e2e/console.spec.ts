import { expect, test, type APIRequestContext, type Page } from "@playwright/test";
import { ADMIN, amsterdam, api, level, listenOnConsole, pitch, put, reset, SECRET, setSlots, timeUntil } from "./help";

test.use({ storageState: ADMIN });
let admin: APIRequestContext;
let errors: string[];
const watch = (page: Page) => {
  page.on("pageerror", (e) => errors.push(e.message));
  // A refused request is part of several tests, so the browser's own line about it does not count.
  page.on("console", (m) => m.type() === "error" && !/Failed to load resource/.test(m.text()) && errors.push(m.text()));
};
test.beforeAll(async () => void (admin = await api(ADMIN)));
test.beforeEach(async ({ page }) => {
  errors = [];
  watch(page);
  await reset(admin);
});
test.afterEach(() => expect(errors).toEqual([]));

const title = (page: Page) => page.getByRole("heading", { level: 1 });
const station = async (page: Page, name: string) => {
  await page.getByRole("button", { name, exact: true }).focus();
  await page.keyboard.press("Enter");
};
async function visitor(page: Page) {
  const context = await page.context().browser()!.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1280, height: 900 }, storageState: undefined });
  const other = await context.newPage();
  watch(other);
  return other;
}
/** Makes an account and signs in with it through the screens. */
async function person(page: Page, name: string, permissions: string[]) {
  const made = await admin.post("/api/users", { data: { name, password: SECRET, permissions } });
  expect(made.status()).toBe(200);
  const other = await visitor(page);
  await other.goto(process.env.BASE_URL!);
  await other.getByRole("button", { name: "Sign in" }).click();
  await other.getByLabel("Name", { exact: true }).fill(name);
  await other.getByLabel("Password").fill(SECRET);
  await other.getByRole("dialog").getByRole("button", { name: "Sign in" }).click();
  await expect(other.getByRole("button", { name, exact: true })).toBeVisible();
  return { page: other, id: (await made.json()).id as number };
}

test("a change by one person is seen and heard by another", async ({ page }) => {
  const other = await visitor(page);
  await other.goto(process.env.BASE_URL!);
  await other.getByRole("button", { name: "Listen here" }).click();
  await page.goto("/");
  await listenOnConsole(page);
  await expect.poll(() => pitch(page), { timeout: 10_000 }).toBeGreaterThan(430);
  expect(await pitch(page)).toBeLessThan(450);
  await station(page, "Tone A5");
  await expect(title(other)).toHaveText("Tone A5");
  await expect.poll(() => pitch(page), { timeout: 10_000 }).toBeGreaterThan(870);
  await page.getByRole("button", { name: "Pause" }).click();
  await expect(other.getByText("Paused for everyone.")).toBeVisible();
  await expect.poll(() => level(page)).toBeLessThan(0.001);
  const knob = page.getByRole("slider", { name: "Volume" });
  await knob.focus();
  await knob.press("End");
  await expect(other.getByRole("slider", { name: "Volume" })).toHaveAttribute("aria-valuenow", "100");
});

test("equaliser and volume are heard within 500 ms", async ({ page }) => {
  await listenOnConsole(page);
  await page.waitForTimeout(800);
  const full = await level(page);
  const cut = [0, 0, 0, -12, -12, -12, 0, 0, 0, 0];
  const times: number[] = [];
  for (let i = 0; i < 5; i++) {
    times.push(await timeUntil(page, full * 0.6, "below", () => put(admin, "radio/eq", { gains: cut })));
    await page.waitForTimeout(400);
    times.push(await timeUntil(page, full * 0.6, "above", () => put(admin, "radio/eq", { gains: Array(10).fill(0) })));
    await page.waitForTimeout(400);
  }
  times.sort((a, b) => a - b);
  console.log(`MEASURED equaliser to audible: median ${times[5]} ms, worst ${times[9]} ms`);
  expect(times[9]).toBeLessThan(500);
  // The three lowered bands take a 440 Hz tone down by 15.6 dB, worked out with eqResponse in lib/dsp.ts.
  await put(admin, "radio/eq", { gains: cut });
  await page.waitForTimeout(700);
  const drop = 20 * Math.log10((await level(page)) / full);
  console.log(`MEASURED equaliser drop at 440 Hz: ${drop.toFixed(1)} dB`);
  expect(Math.abs(drop + 15.6)).toBeLessThan(1);
});

test("dragging a fader keeps up, and ends on the same value everywhere", async ({ page }) => {
  const other = await visitor(page);
  await other.goto(process.env.BASE_URL!);
  await page.goto("/");
  const band = page.getByLabel("1k hertz");
  await expect(band).toBeEnabled();
  await band.focus();
  for (let i = 0; i < 12; i++) await page.keyboard.press("ArrowUp", { delay: 8 });
  for (let i = 0; i < 5; i++) await page.keyboard.press("ArrowDown", { delay: 8 });
  await expect(band).toHaveValue("7");
  await expect(other.getByLabel("1k hertz")).toHaveValue("7");
  // Nothing jumps back after the last answer.
  await page.waitForTimeout(600);
  await expect(band).toHaveValue("7");
});

test("own presets are shared and survive a reload", async ({ page }) => {
  await page.goto("/");
  const band = page.getByLabel("1k hertz");
  await expect(band).toBeEnabled();
  await band.focus();
  for (let i = 0; i < 5; i++) await page.keyboard.press("ArrowUp");
  await page.getByLabel("Preset name").fill("Canteen & bar");
  await page.getByRole("button", { name: "Save" }).click();
  const own = page.getByRole("button", { name: "Canteen & bar", exact: true });
  await expect(own).toBeVisible();
  await page.reload();
  await expect(band).toHaveValue("5");
  await page.getByRole("button", { name: "Flat" }).click();
  await expect(band).toHaveValue("0");
  await own.click();
  await expect(band).toHaveValue("5");
  await page.getByRole("button", { name: "Delete preset Canteen & bar" }).click();
  await expect(own).toHaveCount(0);
});

test("a visitor can look and listen but change nothing, also not with direct requests", async ({ page }) => {
  const guest = await visitor(page);
  await guest.goto(process.env.BASE_URL!);
  await expect(title(guest)).toHaveText("Tone A4");
  await expect(guest.getByRole("button", { name: "Pause" })).toBeDisabled();
  await expect(guest.getByLabel("1k hertz")).toBeDisabled();
  await expect(guest.getByRole("switch", { name: /week plan/i })).toBeDisabled();
  await expect(guest.getByRole("button", { name: "Edit stations" })).toHaveCount(0);
  await expect(guest.getByRole("button", { name: "Add block" })).toHaveCount(0);
  await station(guest, "Tone A5");
  await expect(guest.getByText("Sign in to change this.")).toBeVisible();
  const answers = await guest.evaluate(async () => {
    const tries: [string, string, unknown][] = [
      ["PUT", "radio/paused", { paused: true }], ["PUT", "radio/station", { id: "a5" }], ["PUT", "radio/eq", { gains: Array(10).fill(9) }],
      ["PUT", "radio/plan", { on: true }], ["PUT", "radio/slots", { slots: [], version: 1 }], ["GET", "users", null], ["GET", "activity", null],
      ["POST", "users", { name: "Thief", password: "let me in please", permissions: ["users"] }], ["DELETE", "users/1", null],
    ];
    return Promise.all(tries.map(async ([method, path, body]) => (await fetch(`/api/${path}`, { method, headers: { "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined })).status));
  });
  expect(answers).toEqual(answers.map(() => 401));
  await expect(title(guest)).toHaveText("Tone A4");
});

test("someone with only the volume permission can turn the knob and nothing else", async ({ page }) => {
  const { page: vic } = await person(page, "Vic", ["volume"]);
  const knob = vic.getByRole("slider", { name: "Volume", exact: true });
  await expect(knob).toHaveAttribute("aria-disabled", "false");
  await knob.press("End");
  await page.goto("/");
  await expect(page.getByRole("slider", { name: "Volume", exact: true })).toHaveAttribute("aria-valuenow", "100");
  await expect(vic.getByRole("button", { name: "Pause" })).toBeDisabled();
  await expect(vic.getByLabel("1k hertz")).toBeDisabled();
  await expect(vic.getByRole("switch", { name: /week plan/i })).toBeDisabled();
});

test("permissions count at once on an open page, and a block signs out", async ({ page }) => {
  const { page: bob, id } = await person(page, "Bob", ["music"]);
  await expect(bob.getByRole("button", { name: "Pause" })).toBeEnabled();
  await expect(bob.getByLabel("1k hertz")).toBeDisabled();
  const asBob = (path: string, body: object) =>
    bob.evaluate(async ([p, b]) => (await fetch(`/api/${p}`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify(b) })).status, [path, body] as const);
  expect(await asBob("radio/paused", { paused: false })).toBe(200);
  expect(await asBob("radio/volume", { volume: 0.5 })).toBe(403);
  expect(await asBob("radio/eq", { gains: Array(10).fill(3) })).toBe(403);
  expect(await asBob(`users/${id}`, { permissions: ["users"], blocked: false })).toBe(403);

  // The admin changes it on screen. Bob's open page follows without a reload.
  await page.goto("/");
  await page.getByRole("button", { name: "Admin" }).click();
  await page.getByRole("button", { name: "Users" }).click();
  await page.getByText("Bob", { exact: true }).click();
  const bobs = page.locator("details[open]");
  await bobs.getByRole("switch", { name: "Music" }).click();
  await expect(bob.getByRole("button", { name: "Pause" })).toBeDisabled();
  await bobs.getByRole("switch", { name: "Sound" }).click();
  await expect(bob.getByLabel("1k hertz")).toBeEnabled();
  await bobs.getByRole("button", { name: "Block" }).click();
  await expect(bob.getByRole("button", { name: "Sign in" })).toBeVisible();
  expect(await asBob("radio/eq", { gains: Array(10).fill(3) })).toBe(401);
  await bob.getByRole("button", { name: "Sign in" }).click();
  await bob.getByLabel("Name", { exact: true }).fill("Bob");
  await bob.getByLabel("Password").fill(SECRET);
  await bob.getByRole("dialog").getByRole("button", { name: "Sign in" }).click();
  await expect(bob.locator("p[role=alert]")).toHaveText("This account is blocked. Ask a user manager.");

  await bobs.getByRole("button", { name: "Delete account" }).click();
  await bobs.getByRole("button", { name: "Really delete Bob?" }).click();
  await expect(page.getByRole("status").filter({ hasText: "The account of Bob is gone." })).toBeVisible();
});

test("accounts on screen: add, own password, activity log", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Admin" }).click();
  await page.getByRole("button", { name: "Users" }).click();
  await page.getByText("Add someone").click();
  const form = page.locator("details[open]");
  await form.getByLabel("Name", { exact: true }).fill("Eva");
  await form.getByLabel("First password").fill(SECRET);
  await form.getByRole("switch", { name: "Week plan" }).click();
  await form.getByRole("button", { name: "Add account" }).click();
  await expect(page.getByText("Eva can sign in now.")).toBeVisible();
  await expect(page.locator("summary", { hasText: "Eva" })).toContainText("Music, Volume, Week plan");

  const eva = await visitor(page);
  await eva.goto(process.env.BASE_URL!);
  const signIn = async (password: string) => {
    await eva.getByRole("button", { name: "Sign in" }).first().click();
    await eva.getByLabel("Name", { exact: true }).fill("eva");
    await eva.getByLabel("Password").fill(password);
    await eva.getByRole("dialog").getByRole("button", { name: "Sign in" }).click();
  };
  await signIn(SECRET);
  await eva.getByRole("button", { name: "Eva" }).click();
  await eva.getByLabel("Current password").fill(SECRET);
  await eva.getByLabel("New password").fill("a better secret");
  await eva.getByRole("button", { name: "Change password" }).click();
  await expect(eva.getByText(/Password changed/)).toBeVisible();
  await eva.getByRole("button", { name: "Sign out" }).click();
  await signIn("a better secret");
  await station(eva, "Tone A5");
  await expect(title(eva)).toHaveText("Tone A5");

  await page.keyboard.press("Escape");
  await page.getByRole("button", { name: "Admin" }).click();
  await page.getByRole("button", { name: "Activity" }).click();
  await expect(page.locator(".activity li").first()).toContainText("Eva chose Tone A5");
  await expect(page.locator(".activity li", { hasText: "Admin made an account for Eva" })).toBeVisible();
});

test("the week plan is strict, and the sound follows it to the minute", async ({ page }) => {
  test.setTimeout(150_000);
  await listenOnConsole(page);
  // Keep clear of the end of a minute, so the plan below does not start in the past.
  if (amsterdam().second > 45) await page.waitForTimeout(16_000);
  const { day, minute } = amsterdam();
  test.skip(minute > 1437, "midnight is too close for this test");
  await setSlots(admin, [{ id: "now", day, start: Math.max(0, minute - 5), end: minute + 1, stationId: "a5" }]);
  await page.getByRole("switch", { name: /week plan/i }).click();
  await expect(title(page)).toHaveText("Tone A5");
  await expect.poll(() => pitch(page), { timeout: 10_000 }).toBeGreaterThan(870);

  // Nobody can play something else, also not with a direct request.
  await station(page, "Tone A4");
  await expect(page.getByText(/The week plan decides what plays/)).toBeVisible();
  expect(await put(admin, "radio/station", { id: "a4" })).toBe(409);
  await expect(title(page)).toHaveText("Tone A5");

  await expect(title(page)).toHaveText("Silence", { timeout: 65_000 });
  const late = amsterdam();
  expect(late.minute).toBe(minute + 1);
  expect(late.second).toBeLessThan(4);
  await expect.poll(() => level(page)).toBeLessThan(0.001);
  await page.waitForTimeout(3000);
  expect(await level(page)).toBeLessThan(0.001);
  await station(page, "Tone A4");
  await expect(title(page)).toHaveText("Silence");
  await page.getByRole("button", { name: "Switch the plan off" }).click();
  await expect.poll(() => level(page), { timeout: 10_000 }).toBeGreaterThan(0.02);
});

test("week plan: add for several days, refuse an overlap, delete", async ({ page }) => {
  await setSlots(admin, [{ id: "mon", day: 0, start: 480, end: 720, stationId: "a5" }]);
  await page.goto("/");
  const add = page.getByRole("button", { name: "Add block" });
  const sheet = page.getByRole("dialog");
  const pick = async (days: string[], from: string, until: string) => {
    await add.click();
    for (const d of await sheet.locator(".days .key[aria-pressed=true]").all()) await d.click();
    for (const d of days) await sheet.getByRole("button", { name: d }).click();
    await sheet.getByLabel("From").fill(from);
    await sheet.getByLabel("Until").fill(until);
    await sheet.getByRole("button", { name: "Add block" }).click();
  };
  await pick(["Saturday", "Sunday"], "22:00", "00:00");
  const sunday = page.getByRole("button", { name: /^Sunday 22:00 to 00:00/ });
  await expect(sunday).toBeVisible();
  await pick(["Monday"], "09:00", "10:00");
  await expect(sheet.getByRole("alert")).toContainText("Tone A5 already plays on Monday from 08:00 to 12:00.");
  await page.keyboard.press("Escape");
  await page.reload();
  await sunday.click();
  await sheet.getByRole("button", { name: "Delete block" }).click();
  await expect(sunday).toHaveCount(0);
});

test("week plan: drag a block to another day, and a bad drop goes back", async ({ page }) => {
  await setSlots(admin, [
    { id: "thu", day: 3, start: 840, end: 1080, stationId: "a4" },
    { id: "fri", day: 4, start: 900, end: 1080, stationId: "a5" },
  ]);
  await page.goto("/");
  const friday = page.getByRole("button", { name: /^Friday 15:00/ });
  await friday.scrollIntoViewIfNeeded();
  const box = (await friday.boundingBox())!;
  const drag = async (rows: number) => {
    const x = box.x + box.width / 2;
    const y = box.y + box.height / 2;
    await page.mouse.move(x, y);
    await page.mouse.down();
    await page.mouse.move(x, y + rows * 42, { steps: 6 });
    await page.mouse.up();
  };
  await drag(-1);
  // The block springs back in 250 ms.
  await expect.poll(async () => Math.round((await friday.boundingBox())!.y)).toBe(Math.round(box.y));
  await drag(1);
  await page.reload();
  await expect(page.getByRole("button", { name: /^Saturday 15:00 to 18:00, Tone A5/ })).toBeVisible();
});

test("a station is tested for real sound before it is added", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Edit stations" }).click();
  const sheet = page.getByRole("dialog");
  await sheet.getByLabel("Name").fill("Canteen FM");
  await sheet.getByLabel("Stream address").fill("http://tones/nothing.mp3");
  await sheet.getByRole("button", { name: "Test and add" }).click();
  await expect(sheet.getByRole("status")).toContainText("No playable stream", { timeout: 15_000 });
  await sheet.getByLabel("Stream address").fill("http://tones/880.mp3");
  await sheet.getByRole("button", { name: "Test and add" }).click();
  await expect(sheet.getByRole("listitem").filter({ hasText: "Canteen FM" })).toBeVisible({ timeout: 15_000 });
});

test("a dead station says so, and the next one plays", async ({ page }) => {
  await listenOnConsole(page);
  await station(page, "Dead");
  await expect(page.getByText(/No signal/)).toBeVisible({ timeout: 20_000 });
  await station(page, "Tone A5");
  await expect.poll(() => pitch(page), { timeout: 10_000 }).toBeGreaterThan(870);
});

test("hold to talk: records while held, plays it here, then returns to idle", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByText("preview, only you hear it")).toBeVisible();
  await page.locator("h1").click();
  await page.keyboard.down("Space");
  await expect(page.locator(".talk")).toHaveAttribute("data-talk", "recording");
  await page.waitForTimeout(900);
  await page.keyboard.up("Space");
  await expect(page.locator(".talk")).toHaveAttribute("data-talk", "sending");
  await expect(page.locator(".talk")).toHaveAttribute("data-talk", "idle", { timeout: 15_000 });
});

test("meters show the engine's sound without listening, and do not re-render React", async ({ page }) => {
  await page.goto("/");
  const needle = () => page.evaluate(() => Number(/rotate\((-?[\d.]+)/.exec(document.querySelector<SVGGElement>(".vu-hand:last-of-type")!.style.transform)?.[1] ?? -47));
  await expect.poll(needle, { timeout: 15_000 }).toBeGreaterThan(-35);
  const structural = await page.evaluate(async () => {
    let n = 0;
    const o = new MutationObserver((list) => (n += list.filter((m) => m.type !== "attributes").length));
    o.observe(document.querySelector(".levels")!, { subtree: true, childList: true, characterData: true });
    await new Promise((r) => setTimeout(r, 2000));
    return n;
  });
  expect(structural).toBe(0);
});

for (const width of [375, 320]) test(`phone of ${width} wide: no sideways scroll, talk button in reach`, async ({ browser }) => {
  const ctx = await browser.newContext({ viewport: { width, height: 667 }, isMobile: true, hasTouch: true, ignoreHTTPSErrors: true, storageState: ADMIN });
  const page = await ctx.newPage();
  await page.goto(process.env.BASE_URL!);
  await expect(page.getByRole("button", { name: "Admin" })).toBeVisible();
  for (const tab of ["Announce", "Week", "Sound"]) {
    await page.locator(".tabs").getByRole("button", { name: tab }).tap();
    await page.waitForTimeout(300);
    expect(await page.evaluate(() => [innerWidth, document.documentElement.scrollWidth])).toEqual([width, width]);
    const b = (await page.locator(".talk > button").boundingBox())!;
    expect(b.y + b.height).toBeLessThanOrEqual(667);
    expect(b.height).toBeGreaterThan(70);
  }
  await ctx.close();
});
