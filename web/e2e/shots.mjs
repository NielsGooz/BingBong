// Screenshots for judging the design by eye: node e2e/shots.mjs <output folder>
import { chromium } from "@playwright/test";

const out = process.argv[2];
const url = process.env.BASE_URL ?? "http://localhost:3000";
const browser = await chromium.launch({
  channel: process.env.CHANNEL ?? "msedge",
  args: ["--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream", "--mute-audio"],
});

async function open(viewport, extra = {}) {
  const ctx = await browser.newContext({ viewport, permissions: ["microphone"], ...extra });
  const page = await ctx.newPage();
  page.on("console", (m) => m.type() === "error" && console.log("console error:", m.text()));
  page.on("pageerror", (e) => console.log("page error:", e.message));
  // A Tuesday afternoon in the example plan, so a planned station plays.
  await page.clock.setFixedTime(new Date("2026-12-15T14:20:00Z"));
  await page.goto(url);
  await page.addStyleTag({ content: "nextjs-portal { display: none }" });
  await page.waitForTimeout(800);
  return page;
}
const shot = (page, name) => page.screenshot({ path: `${out}/${name}.png` });

const desk = await open({ width: 1440, height: 1060 });
await shot(desk, "1-standby");
await desk.getByRole("button", { name: "Switch on" }).click();
await desk.waitForTimeout(6000);
await desk.getByRole("button", { name: "Punch" }).click();
await desk.waitForTimeout(700);
await shot(desk, "2-playing");
const talk = desk.locator(".talk > button");
await talk.hover();
await desk.mouse.down();
await desk.waitForTimeout(1300);
await shot(desk, "3-talking");
await desk.mouse.up();
await desk.waitForTimeout(700);
await shot(desk, "4-sending");
await desk.waitForTimeout(4500);
await desk.locator(".plan").scrollIntoViewIfNeeded();
await desk.evaluate(() => scrollTo(0, document.body.scrollHeight));
await desk.waitForTimeout(500);
await shot(desk, "5-week");
await desk.getByRole("button", { name: "Add block" }).click();
await desk.waitForTimeout(400);
await shot(desk, "6-block");
await desk.keyboard.press("Escape");
await desk.getByRole("button", { name: "Edit stations" }).click();
await desk.waitForTimeout(400);
await shot(desk, "7-stations");

const phone = await open({ width: 390, height: 844 }, { deviceScaleFactor: 2, hasTouch: true, isMobile: true });
await phone.getByRole("button", { name: "Switch on" }).tap();
await phone.waitForTimeout(4500);
await shot(phone, "8-phone-sound");
await phone.getByRole("button", { name: "Announce", exact: true }).first().tap();
await phone.waitForTimeout(500);
await shot(phone, "9-phone-announce");
await phone.getByRole("button", { name: "Week", exact: true }).tap();
await phone.waitForTimeout(500);
await shot(phone, "10-phone-week");
for (const p of [desk, phone]) {
  console.log(await p.evaluate(() => ({ width: innerWidth, scrollWidth: document.documentElement.scrollWidth })));
}
await browser.close();
