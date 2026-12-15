import assert from "node:assert/strict";
import { test } from "node:test";
import { amsterdam, clash, copyDay, nextSlot, parseTime, slotAt, type Slot } from "./schedule.ts";

const s = (id: string, day: number, start: number, end: number): Slot => ({ id, day, start, end, stationId: "x" });

test("block start is inclusive, end is exclusive", () => {
  const slots = [s("a", 0, 480, 720), s("b", 0, 720, 780)];
  assert.equal(slotAt(slots, 0, 480)?.id, "a");
  assert.equal(slotAt(slots, 0, 719)?.id, "a");
  assert.equal(slotAt(slots, 0, 720)?.id, "b");
  assert.equal(slotAt(slots, 0, 780), undefined);
  assert.equal(slotAt(slots, 1, 500), undefined);
});

test("touching blocks do not clash, overlapping blocks do", () => {
  const slots = [s("a", 0, 480, 720)];
  assert.equal(clash(slots, s("b", 0, 720, 780)), undefined);
  assert.equal(clash(slots, s("b", 0, 719, 780))?.id, "a");
  assert.equal(clash(slots, s("b", 1, 480, 720)), undefined);
  assert.equal(clash(slots, s("a", 0, 500, 700)), undefined);
});

test("next block wraps over the weekend", () => {
  const slots = [s("mon", 0, 480, 720), s("fri", 4, 900, 1080)];
  assert.equal(nextSlot(slots, 4, 1000)?.id, "mon");
  assert.equal(nextSlot(slots, 0, 480)?.id, "fri");
  assert.equal(nextSlot([], 0, 0), undefined);
});

test("copy replaces the target days only", () => {
  const out = copyDay([s("a", 0, 480, 720), s("old", 1, 0, 60), s("keep", 2, 0, 60)], 0, [0, 1]);
  assert.deepEqual(out.map((x) => [x.day, x.start]).sort(), [[0, 480], [1, 480], [2, 0]]);
});

test("Amsterdam wall clock follows both summer time changes", () => {
  assert.deepEqual([amsterdam(new Date("2026-03-29T00:59:00Z")).time, amsterdam(new Date("2026-03-29T01:00:00Z")).time], ["01:59", "03:00"]);
  assert.deepEqual([amsterdam(new Date("2026-10-25T00:30:00Z")).time, amsterdam(new Date("2026-10-25T01:30:00Z")).time], ["02:30", "02:30"]);
  assert.equal(amsterdam(new Date("2026-12-13T23:30:00Z")).day, 0);
});

test("midnight as end time", () => {
  assert.equal(parseTime("00:00", true), 1440);
  assert.equal(parseTime("00:00"), 0);
});
