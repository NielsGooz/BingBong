import assert from "node:assert/strict";
import { test } from "node:test";
import { BANDS, eqResponse, Needle } from "./dsp.ts";

test("each band reaches its gain at its own frequency", () => {
  BANDS.forEach((f, i) => {
    const g = BANDS.map((_, j) => (i === j ? 12 : 0));
    assert.ok(Math.abs(eqResponse(g, f) - 12) < 0.05, `${f} Hz: ${eqResponse(g, f)}`);
  });
  assert.equal(eqResponse(BANDS.map(() => 0), 1000), 0);
});

test("needle has VU ballistics: 99% near 300 ms, small overshoot", () => {
  const n = new Needle();
  let reached = 0;
  let peak = 0;
  for (let t = 1; t <= 1000; t++) {
    const p = n.step(1, 0.001);
    if (!reached && p >= 0.99) reached = t;
    peak = Math.max(peak, p);
  }
  assert.ok(reached > 240 && reached < 360, `99% after ${reached} ms`);
  assert.ok(peak > 1 && peak < 1.02, `overshoot ${peak}`);
});
