import { expect, test, type Page } from "@playwright/test";

/** Needle angle in degrees. Rest is -47. It is driven by an analyser on the real output, so movement means sound. */
const needle = (page: Page) =>
  page.evaluate(() => Number(/rotate\((-?[\d.]+)/.exec(document.querySelector<SVGGElement>(".vu-hand:last-of-type")!.style.transform)?.[1] ?? -47));
const loudest = async (page: Page, ms = 2500) => {
  let max = -47;
  for (const end = Date.now() + ms; Date.now() < end; await page.waitForTimeout(40)) max = Math.max(max, await needle(page));
  return max;
};

const planSwitch = (page: Page) => page.getByRole("switch", { name: /week plan/i });

test.beforeEach(async ({ page }) => {
  const errors: string[] = [];
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("console", (m) => m.type() === "error" && errors.push(m.text()));
  (page as Page & { errors?: string[] }).errors = errors;
  await page.goto("/");
});
test.afterEach(({ page }) => expect((page as Page & { errors?: string[] }).errors).toEqual([]));

test("a real station makes the meters move, and switching off stops them", async ({ page }) => {
  expect(await loudest(page, 400)).toBeLessThan(-46);
  await planSwitch(page).click();
  await page.getByRole("button", { name: "Switch on" }).click();
  await page.getByRole("button", { name: "Radio 10", exact: true }).focus();
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Radio 10");
  await expect.poll(() => loudest(page, 500), { timeout: 15_000 }).toBeGreaterThan(-35);
  await page.getByRole("button", { name: "Listening" }).click();
  await page.waitForTimeout(1500);
  expect(await loudest(page, 400)).toBeLessThan(-46);
});

test("the week plan is strict: empty block is silent, stations are locked, a planned block plays", async ({ page }) => {
  // Tuesday 2026-12-15. Amsterdam is UTC+1, the example plan has Sky Radio until 18:00.
  await page.clock.setFixedTime(new Date("2026-12-15T17:59:00Z"));
  await page.getByRole("button", { name: "Switch on" }).click();
  const title = page.getByRole("heading", { level: 1 });
  await expect(title).toHaveText("Silence");
  await page.getByRole("button", { name: "Radio 10", exact: true }).focus();
  await page.keyboard.press("Enter");
  await expect(page.getByText(/The week plan decides what plays/)).toBeVisible();
  await expect(title).toHaveText("Silence");
  expect(await loudest(page, 3000)).toBeLessThan(-46);
  await page.clock.setFixedTime(new Date("2026-12-15T16:30:00Z"));
  await expect(title).toHaveText("Sky Radio");
  await expect.poll(() => loudest(page, 500), { timeout: 15_000 }).toBeGreaterThan(-35);
  await page.clock.setFixedTime(new Date("2026-12-15T17:00:30Z"));
  await expect(title).toHaveText("Silence");
  await page.waitForTimeout(2000);
  expect(await loudest(page, 400)).toBeLessThan(-46);
  await page.getByRole("button", { name: "Switch the plan off" }).click();
  await expect.poll(() => loudest(page, 500), { timeout: 15_000 }).toBeGreaterThan(-40);
});

test("pause silences the music and resume brings it back", async ({ page }) => {
  await planSwitch(page).click();
  await page.getByRole("button", { name: "Switch on" }).click();
  await expect.poll(() => loudest(page, 500), { timeout: 15_000 }).toBeGreaterThan(-40);
  await page.getByRole("button", { name: "Pause" }).click();
  await page.waitForTimeout(2000);
  expect(await loudest(page, 500)).toBeLessThan(-46);
  await page.getByRole("button", { name: "Resume" }).click();
  await expect.poll(() => loudest(page, 500), { timeout: 15_000 }).toBeGreaterThan(-40);
});

test("sound settings and own presets survive a reload", async ({ page }) => {
  const band = page.getByLabel("1k hertz");
  await band.focus();
  for (let i = 0; i < 5; i++) await page.keyboard.press("ArrowUp");
  await expect(band).toHaveValue("5");
  await page.getByLabel("Preset name").fill("Canteen");
  await page.getByRole("button", { name: "Save" }).click();
  await page.reload();
  await expect(band).toHaveValue("5");
  await page.getByRole("button", { name: "Flat" }).click();
  await expect(band).toHaveValue("0");
  await page.getByRole("button", { name: "Canteen", exact: true }).click();
  await expect(band).toHaveValue("5");
});

test("week plan: add for several days, refuse an overlap, delete", async ({ page }) => {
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
  await expect(page.getByRole("button", { name: /^Sunday 22:00 to 00:00/ })).toBeVisible();
  await pick(["Monday"], "09:00", "10:00");
  await expect(sheet.getByRole("alert")).toContainText("NPO Radio 2 already plays on Monday from 08:00 to 12:00.");
  await page.keyboard.press("Escape");
  await page.getByRole("button", { name: /^Sunday 22:00/ }).click();
  await sheet.getByRole("button", { name: "Delete block" }).click();
  await expect(page.getByRole("button", { name: /^Sunday 22:00/ })).toHaveCount(0);
});

test("week plan: drag a block to another day, and a bad drop goes back", async ({ page }) => {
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
  await expect(page.getByRole("button", { name: /^Saturday 15:00 to 18:00, Radio 538/ })).toBeVisible();
});

test("hold to talk: records while held, plays it, then returns to idle", async ({ page }) => {
  await page.getByRole("button", { name: "Switch on" }).click();
  await page.locator("h1").click();
  await page.keyboard.down("Space");
  await expect(page.locator(".talk")).toHaveAttribute("data-talk", "recording");
  await page.waitForTimeout(900);
  await page.keyboard.up("Space");
  await expect(page.locator(".talk")).toHaveAttribute("data-talk", "sending");
  await expect(page.locator(".talk")).toHaveAttribute("data-talk", "idle", { timeout: 15_000 });
});

test("meters do not re-render React", async ({ page }) => {
  await planSwitch(page).click();
  await page.getByRole("button", { name: "Switch on" }).click();
  await expect.poll(() => loudest(page, 500), { timeout: 15_000 }).toBeGreaterThan(-40);
  const structural = await page.evaluate(async () => {
    let n = 0;
    const o = new MutationObserver((list) => (n += list.filter((m) => m.type !== "attributes").length));
    o.observe(document.querySelector(".levels")!, { subtree: true, childList: true, characterData: true });
    await new Promise((r) => setTimeout(r, 2000));
    return n;
  });
  expect(structural).toBe(0);
});

test("phone: no sideways scroll, talk button in reach", async ({ browser }) => {
  const ctx = await browser.newContext({ viewport: { width: 375, height: 667 }, isMobile: true, hasTouch: true });
  const page = await ctx.newPage();
  await page.goto("/");
  for (const tab of ["Announce", "Week", "Sound"]) {
    await page.locator(".tabs").getByRole("button", { name: tab }).tap();
    await page.waitForTimeout(300);
    expect(await page.evaluate(() => [innerWidth, document.documentElement.scrollWidth])).toEqual([375, 375]);
    const b = (await page.locator(".talk > button").boundingBox())!;
    expect(b.y + b.height).toBeLessThanOrEqual(667);
    expect(b.height).toBeGreaterThan(70);
  }
  await ctx.close();
});
