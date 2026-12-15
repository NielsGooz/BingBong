import assert from "node:assert/strict";
import { test } from "node:test";
import { length, search, type Sound } from "./library.ts";
import { daysText } from "./schedule.ts";

const song = (title: string, artist: string | null): Sound => ({ id: title, effect: false, title, artist, seconds: 1, builtIn: false });

test("lengths read like on a record sleeve", () => {
  assert.deepEqual([0.2, 59.6, 187, 3599, 3729].map(length), ["0:01", "1:00", "3:07", "59:59", "1:02:09"]);
});

test("search finds words in any order, without accents", () => {
  const all = [song("Déjà Vu", "Beyoncé"), song("Last Christmas", "Wham!"), song("Gong", null)];
  assert.deepEqual(search(all, "beyonce deja").map((x) => x.id), ["Déjà Vu"]);
  assert.equal(search(all, "").length, 3);
  assert.equal(search(all, "last beyonce").length, 0);
});

test("days of an alarm read as one phrase", () => {
  assert.equal(daysText([0, 1, 2, 3, 4]), "Weekdays");
  assert.equal(daysText([6, 5]), "Weekends");
  assert.equal(daysText([0, 1, 2, 3, 4, 5, 6]), "Every day");
  assert.equal(daysText([4, 0]), "Mon, Fri");
});
