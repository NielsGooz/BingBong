import { execFileSync } from "node:child_process";
import { expect, test, type APIRequestContext, type Page } from "@playwright/test";
import { ADMIN, amsterdam, api, level, listener, listenOnConsole, pitch, put, reset, SECRET, timeUntil, type WithEars } from "./help";

// Own music, sound effects and alarms, with files made here: the pitch tells which one really sounds.
test.use({ storageState: ADMIN });
let admin: APIRequestContext;
test.beforeEach(async () => {
  admin = await api(ADMIN);
  await reset(admin);
});

/** A tone as a WAV file, with the tags a music program would write. */
function wav(hz: number, seconds: number, tags: Record<string, string> = {}) {
  const chunk = (id: string, body: Buffer) => {
    const head = Buffer.alloc(8);
    head.write(id, 0, "latin1");
    head.writeUInt32LE(body.length, 4);
    return Buffer.concat([head, body, Buffer.alloc(body.length % 2)]);
  };
  const format = Buffer.alloc(16);
  [1, 1].forEach((x, i) => format.writeUInt16LE(x, i * 2));
  format.writeUInt32LE(48000, 4);
  format.writeUInt32LE(96000, 8);
  [2, 16].forEach((x, i) => format.writeUInt16LE(x, 12 + i * 2));
  const sound = Buffer.alloc(48000 * seconds * 2);
  for (let i = 0; i < sound.length / 2; i++) sound.writeInt16LE(Math.round(9000 * Math.sin((2 * Math.PI * hz * i) / 48000)), i * 2);
  const info = Object.entries(tags).map(([id, text]) => chunk(id, Buffer.from(`${text}\0`)));
  const list = info.length ? [chunk("LIST", Buffer.concat([Buffer.from("INFO"), ...info]))] : [];
  return chunk("RIFF", Buffer.concat([Buffer.from("WAVE"), chunk("fmt ", format), ...list, chunk("data", sound)]));
}
const file = (name: string, buffer: Buffer) => ({ name, mimeType: "audio/wav", buffer });
const upload = (name: string, data: Buffer, effect: boolean) => admin.post(`/api/library?name=${encodeURIComponent(name)}&effect=${effect}`, { data, headers: { "Content-Type": "application/octet-stream" } });
const headline = (p: Page) => p.locator(".readout h1");
const sounds = async (p: Page, hz: number) => expect.poll(async () => Math.abs((await pitch(p)) - hz), { timeout: 10_000, intervals: [50] }).toBeLessThan(12);

test("own music: upload, make a playlist, play it, next song", async ({ page }) => {
  test.setTimeout(90_000);
  await listenOnConsole(page);
  await page.getByRole("button", { name: "Edit music and sounds" }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByRole("button", { name: "New playlist" }).click();
  await dialog.getByLabel("Name").fill("Christmas party");
  await dialog.getByRole("switch", { name: "Shuffle" }).click();
  await dialog.locator("input[type=file]").setInputFiles([
    file("Wham! - Last Christmas.wav", wav(660, 12)),
    file("holiday photo.wav", Buffer.from("not a sound")),
    file("track 02.wav", wav(990, 12, { INAM: "Jingle Bells", IART: "The Elves" })),
  ]);
  await expect(dialog.getByRole("alert")).toContainText("holiday photo.wav", { timeout: 20_000 });
  await expect(dialog.getByRole("alert").locator("p")).toHaveCount(1);
  // Uploaded with the playlist open, so both are ticked.
  await expect(dialog.getByRole("checkbox", { name: "Last Christmas in this playlist" })).toBeChecked();
  await expect(dialog.getByRole("checkbox", { name: "Jingle Bells in this playlist" })).toBeChecked();
  await dialog.getByRole("button", { name: "Save playlist" }).click();
  await expect(dialog.getByRole("button", { name: "Christmas party 2" })).toBeVisible();
  await page.keyboard.press("Escape");

  await page.getByRole("button", { name: "Christmas party", exact: true }).focus();
  await page.keyboard.press("Enter");
  await expect(headline(page)).toHaveText("Last Christmas", { timeout: 10_000 });
  await expect(page.locator(".readout .artist")).toHaveText("Wham!");
  await sounds(page, 660);
  await page.evaluate(() => void ((window as unknown as WithEars).ears.longest = 0));
  const pressed = Date.now();
  await page.getByRole("button", { name: "Next song" }).click();
  await sounds(page, 990);
  console.log(`MEASURED next song to the new tone: ${Date.now() - pressed} ms`);
  await expect(headline(page)).toHaveText("Jingle Bells");
  await expect(page.locator(".readout .artist")).toHaveText("The Elves");
  // At the end of the last song it starts again by itself.
  await expect(headline(page)).toHaveText("Last Christmas", { timeout: 20_000 });
  await sounds(page, 660);
  const gap = await page.evaluate(() => Math.round((window as unknown as WithEars).ears.longest));
  console.log(`MEASURED longest silence between own songs: ${gap} ms`);
  expect(gap).toBeLessThan(500);

  await page.getByRole("button", { name: "Edit music and sounds" }).click();
  await dialog.getByRole("button", { name: "Christmas party 2" }).click();
  await dialog.getByRole("button", { name: "Delete playlist" }).click();
  await dialog.getByRole("button", { name: "Delete, also from the week plan" }).click();
  await expect(dialog.getByRole("button", { name: "Christmas party 2" })).toHaveCount(0);
  await expect.poll(() => level(page), { timeout: 5000 }).toBeLessThan(0.001);
});

test("a file that points elsewhere is refused, and the engine fetches nothing", async () => {
  const bait = {
    "list.mp3": "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\nhttp://tones/bait.mp3\n#EXT-X-ENDLIST\n",
    "concat.wav": "ffconcat version 1.0\nfile /library/../data/bingbong.db\n",
    "stream.sdp": "v=0\no=- 0 0 IN IP4 127.0.0.1\ns=x\nc=IN IP4 127.0.0.1\nt=0 0\nm=audio 9999 RTP/AVP 0\n",
    "empty.mp3": "",
  };
  for (const [name, text] of Object.entries(bait)) expect((await upload(name, Buffer.from(text), false)).status(), name).toBe(400);
  const asked = execFileSync("docker", ["compose", "-f", "../compose.yaml", "-f", "../compose.verify.yaml", "logs", "tones"], { stdio: "pipe" }).toString();
  expect(asked).toContain("440.mp3"); // So the log does show what was fetched.
  expect(asked).not.toContain("bait.mp3");
  expect((await upload("too long.wav", wav(440, 31), true)).status()).toBe(400);
  expect((await upload("nothing.wav", wav(0, 2), true)).status()).toBe(400);
});

test("a sound effect is heard within 500 ms, also while paused, and can be stopped", async ({ page, browser }) => {
  expect((await upload("Beep.wav", wav(1500, 1), true)).status()).toBe(200);
  const beep = (await (await admin.get("/api/library")).json()).sounds.find((x: { title: string }) => x.title === "Beep").id;
  await listenOnConsole(page);
  const ear = await listener(browser);
  expect(await put(admin, "radio/paused", { paused: true })).toBe(200);
  await expect.poll(() => level(page)).toBeLessThan(0.001);
  // Everyone waits after an effect, so five people each play one.
  const times: number[] = [];
  for (let i = 0; i < 5; i++) {
    const name = `Bell ${i}`;
    expect((await admin.post("/api/users", { data: { name, password: SECRET, permissions: ["effects"] } })).status()).toBe(200);
    const who = await api();
    expect((await who.post("/api/login", { data: { name, password: SECRET } })).status()).toBe(200);
    times.push(await timeUntil(ear, 0.02, "above", async () => expect((await who.post(`/api/effects/${beep}`)).status()).toBe(200)));
    await sounds(page, 1500);
    expect((await who.post(`/api/effects/${beep}`)).status()).toBe(429);
    await expect.poll(() => level(page), { timeout: 5000 }).toBeLessThan(0.001);
    await expect.poll(() => level(ear)).toBeLessThan(0.001);
    await page.waitForTimeout(400);
  }
  times.sort((a, b) => a - b);
  console.log(`MEASURED sound effect to audible: median ${times[2]} ms, worst ${times[4]} ms`);
  expect(times[4]).toBeLessThan(500);

  // On screen: one at a time, and the same key stops it.
  await page.getByRole("button", { name: "Play Gong" }).click();
  await expect.poll(() => level(page)).toBeGreaterThan(0.02);
  await expect(page.getByRole("button", { name: "Play Beep" })).toBeDisabled();
  await page.getByRole("button", { name: "Stop Gong" }).click();
  await expect.poll(() => level(page), { timeout: 1500 }).toBeLessThan(0.001);
  await page.getByRole("button", { name: "Play Gong" }).click();
  await expect(page.locator(".notice")).toContainText(/You can play the next sound in \d+ seconds/);
});

test("only people who may play effects see the keys", async ({ browser }) => {
  for (const [name, permissions, keys, edit] of [["Presser", ["effects"], true, 0], ["Uploader", ["library"], false, 1], ["Looker", ["music"], false, 0]] as const) {
    expect((await admin.post("/api/users", { data: { name, password: SECRET, permissions } })).status()).toBe(200);
    const context = await browser.newContext({ ignoreHTTPSErrors: true, storageState: undefined });
    expect((await context.request.post(`${process.env.BASE_URL}/api/login`, { data: { name, password: SECRET } })).status()).toBe(200);
    const page = await context.newPage();
    await page.goto(process.env.BASE_URL!);
    await expect(page.getByRole("button", { name, exact: true })).toBeVisible();
    if (keys) await expect(page.getByRole("button", { name: "Play Gong" })).toBeVisible();
    else await expect(page.getByRole("button", { name: "Play Gong" })).toHaveCount(0);
    await expect(page.getByRole("button", { name: "Edit music and sounds" })).toHaveCount(edit);
    await context.close();
  }
});

test("an alarm rings on its minute, also while paused and with the plan off", async ({ page }) => {
  test.setTimeout(150_000);
  await listenOnConsole(page);
  if (amsterdam().second > 45) await page.waitForTimeout(16_000);
  const { day, minute } = amsterdam();
  test.skip(minute > 1437, "midnight is too close for this test");
  const time = `${String(Math.floor((minute + 1) / 60)).padStart(2, "0")}:${String((minute + 1) % 60).padStart(2, "0")}`;
  const today = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"][day];
  await page.getByRole("button", { name: "Pause" }).click();
  await page.getByRole("button", { name: "Alarms" }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel("Time").fill(time);
  await dialog.getByRole("combobox").click();
  await page.getByRole("option", { name: "Gong" }).click();
  const pick = dialog.getByRole("button", { name: today, exact: true });
  if ((await pick.getAttribute("aria-pressed")) === "false") await pick.click();
  await dialog.getByRole("button", { name: "Add alarm" }).click();
  await expect(dialog.getByRole("switch", { name: `${time} Gong` })).toBeChecked();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("button", { name: `${today} ${time}, Gong` })).toBeVisible();
  expect(await level(page)).toBeLessThan(0.001);

  await expect.poll(() => level(page), { timeout: 70_000, intervals: [50] }).toBeGreaterThan(0.02);
  const rang = amsterdam();
  console.log(`MEASURED alarm heard at ${time}:${String(rang.second).padStart(2, "0")}`);
  expect(rang.minute).toBe(minute + 1);
  expect(rang.second).toBeLessThan(3);
  await page.getByRole("button", { name: "Stop Gong" }).click();
  await expect.poll(() => level(page), { timeout: 1500 }).toBeLessThan(0.001);

  // It rings once, and it can be switched off from the bell in the plan.
  await page.waitForTimeout(3000);
  expect(await level(page)).toBeLessThan(0.001);
  await page.getByRole("button", { name: `${today} ${time}, Gong` }).click();
  await dialog.getByRole("switch", { name: `${time} Gong` }).click();
  await expect(page.locator(".bell")).toHaveCount(0);
});
