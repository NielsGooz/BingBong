import { chromium } from "@playwright/test";
import { execSync } from "node:child_process";
const b = await chromium.launch({ channel: "msedge", args: ["--mute-audio", "--autoplay-policy=no-user-gesture-required"] });
const p = await (await b.newContext({ ignoreHTTPSErrors: true })).newPage();
await p.goto("https://192.168.178.139/speaker");
const h = p.getByRole("heading"); await h.filter({ hasText: "On air" }).waitFor(); console.log("autoplay flag: no click needed");
for (let i = 0; i < 3; i++) { const t = Date.now(); execSync("docker compose restart api", { cwd: "..", stdio: "pipe" }); const t1 = Date.now();
await h.filter({ hasText: "On air" }).waitFor({ timeout: 40000 }); console.log("restart took", t1 - t, "ms, page had state back after", Date.now() - t, "ms"); await p.waitForTimeout(1500); }
await b.close();
