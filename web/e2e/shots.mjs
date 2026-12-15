// Screenshots for judging the design by eye. Needs a fresh server, because it starts with the first-time setup:
//   BASE_URL=https://localhost:18443 node e2e/shots.mjs <output folder>
import { chromium } from "@playwright/test";

const out = process.argv[2];
const url = process.env.BASE_URL;
const browser = await chromium.launch({
  channel: process.env.CHANNEL ?? "msedge",
  args: ["--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream", "--mute-audio"],
});
const wide = { viewport: { width: 1440, height: 1060 } };
const small = { viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, hasTouch: true, isMobile: true };
const SECRET = "only for pictures";

async function open(extra, path = "/") {
  const ctx = await browser.newContext({ permissions: ["microphone"], ignoreHTTPSErrors: true, ...extra });
  const page = await ctx.newPage();
  page.on("pageerror", (e) => console.log("page error:", e.message));
  await page.goto(url + path);
  await page.waitForTimeout(1500);
  return page;
}
const shot = async (page, name) => {
  await page.waitForTimeout(600);
  await page.screenshot({ path: `${out}/${name}.png` });
  const [w, s] = await page.evaluate(() => [innerWidth, document.documentElement.scrollWidth]);
  if (s > w) console.log(`${name}: the page is ${s} wide in a window of ${w}`);
};

await shot(await open(small), "0-phone-setup");
const desk = await open(wide);
await shot(desk, "1-setup");
await desk.getByLabel("Your name").fill("Alex");
await desk.getByLabel("Password, at least 8 characters").fill(SECRET);
await desk.getByLabel("The same password again").fill(SECRET);
await desk.getByRole("button", { name: "Make admin account" }).click();
await desk.getByRole("button", { name: "Edit stations" }).waitFor();
await shot(desk, "2-fresh");

const send = (method, path, data) =>
  desk.evaluate(async ([m, p, d]) => (await fetch(`/api/${p}`, { method: m, headers: { "Content-Type": "application/json" }, body: JSON.stringify(d) })).json(), [method, path, data]);
const slots = [0, 1, 2, 3, 4, 5, 6].flatMap((day) => [
  { id: `a${day}`, day, start: 480, end: 720, stationId: "npo2" },
  { id: `b${day}`, day, start: 720, end: 780, stationId: "npo1" },
  { id: `c${day}`, day, start: 780, end: 1080, stationId: day === 4 ? "538" : "sky" },
  { id: `d${day}`, day, start: 1080, end: 1440, stationId: "slam" },
]);
const { radio } = await send("PUT", "radio/plan", { on: false });
await send("PUT", "radio/slots", { slots, version: radio.planVersion });
await send("PUT", "radio/plan", { on: true });
for (const [name, permissions] of [["Reception", ["music"]], ["Sanne", ["music", "sound", "plan"]], ["Workshop", ["music", "sound"]]])
  await send("POST", "users", { name, password: SECRET, permissions });

await desk.getByRole("button", { name: "Listen here" }).click();
await desk.getByRole("button", { name: "Punch" }).click();
await desk.waitForTimeout(5000);
await shot(desk, "3-playing");
await desk.locator(".talk > button").hover();
await desk.mouse.down();
await desk.waitForTimeout(1300);
await shot(desk, "4-talking");
await desk.mouse.up();
await desk.waitForTimeout(5500);
await desk.evaluate(() => scrollTo(0, document.body.scrollHeight));
await shot(desk, "5-week");
await desk.evaluate(() => scrollTo(0, 0));
await desk.getByRole("button", { name: "Alex" }).click();
await shot(desk, "6-account");
await desk.getByRole("button", { name: "Users" }).click();
await desk.getByText("Sanne", { exact: true }).click();
await shot(desk, "7-users");
await desk.getByText("Add someone").click();
await shot(desk, "8-add-user");
await desk.keyboard.press("Escape");
await desk.getByRole("button", { name: "Alex" }).click();
await desk.getByRole("button", { name: "Activity" }).click();
await shot(desk, "9-activity");

const guest = await open(wide);
await guest.waitForTimeout(2000);
await shot(guest, "10-visitor");
await guest.getByRole("button", { name: "Sign in" }).click();
await shot(guest, "11-sign-in");

const phone = await open({ ...small, storageState: await desk.context().storageState() });
await phone.waitForTimeout(2500);
await shot(phone, "12-phone-sound");
const tab = (name) => phone.locator(".tabs").getByRole("button", { name }).tap();
await tab("Announce");
await shot(phone, "13-phone-announce");
await tab("Week");
await shot(phone, "14-phone-week");
await phone.getByRole("button", { name: "Alex" }).tap();
await phone.getByRole("button", { name: "Users" }).tap();
await phone.getByText("Sanne", { exact: true }).tap();
await shot(phone, "15-phone-users");

const speaker = await open(wide, "/speaker");
const start = speaker.getByRole("button", { name: "Start speaker" });
if (await start.isVisible()) await start.click();
await speaker.waitForTimeout(2500);
await shot(speaker, "16-speaker");
await browser.close();
