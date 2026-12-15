import { expect, test } from "@playwright/test";
import { ADMIN, api, put, reset, SECRET } from "./help";

test("a fresh install opens with setup, and the first account closes it for good", async ({ page, browser }) => {
  const stranger = await api();
  expect(await put(stranger, "radio/paused", { paused: true })).toBe(401);

  await page.goto("/");
  await expect(page.getByText("First-time setup")).toBeVisible();
  // Someone else has the same screen open.
  const late = await (await browser.newContext({ ignoreHTTPSErrors: true })).newPage();
  await late.goto(process.env.BASE_URL!);
  await expect(late.getByText("First-time setup")).toBeVisible();

  await page.getByLabel("Your name").fill("Admin");
  await page.getByLabel("Password, at least 8 characters").fill(SECRET);
  await page.getByLabel("The same password again").fill("something else");
  const make = page.getByRole("button", { name: "Make admin account" });
  await make.click();
  await expect(page.locator("p[role=alert]")).toHaveText("The two passwords are not the same.");
  await page.getByLabel("The same password again").fill(SECRET);
  await make.click();
  await expect(page.getByRole("button", { name: "Admin" })).toBeVisible();

  // The other screen changes by itself, and the door is closed for direct requests too.
  await expect(late.getByRole("button", { name: "Sign in" })).toBeVisible();
  expect((await stranger.post("/api/setup", { data: { name: "Thief", password: SECRET } })).status()).toBe(409);

  await page.context().storageState({ path: ADMIN });
  const cookie = (await page.context().cookies()).find((c) => c.name === "__Host-bingbong")!;
  expect(cookie).toMatchObject({ httpOnly: true, secure: true, sameSite: "Strict", path: "/" });
  await reset(await api(ADMIN));
});
