/** Week plan. Day 0 is Monday. Times are minutes since local midnight, end is exclusive, 1440 is midnight. */
export type Slot = { id: string; day: number; start: number; end: number; stationId: string };

/** A sound at a fixed minute of the day. */
export type Alarm = { id: string; days: number[]; minute: number; effectId: string; on: boolean };

export const DAYS = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
export const STEP = 15;
export const DAY_END = 1440;

const clock = new Intl.DateTimeFormat("en-GB", {
  timeZone: "Europe/Amsterdam",
  weekday: "long",
  hour: "2-digit",
  minute: "2-digit",
  second: "2-digit",
  hourCycle: "h23",
});

/** Wall clock in Amsterdam, whatever the time zone of the device. Intl handles summer time. */
export function amsterdam(date: Date) {
  const p = Object.fromEntries(clock.formatToParts(date).map((x) => [x.type, x.value]));
  return {
    day: DAYS.indexOf(p.weekday),
    minute: Number(p.hour) * 60 + Number(p.minute),
    time: `${p.hour}:${p.minute}`,
    second: p.second,
  };
}

export const slotAt = (slots: Slot[], day: number, minute: number) =>
  slots.find((s) => s.day === day && s.start <= minute && minute < s.end);

/** The first block that starts after this moment, looking one week ahead. */
export function nextSlot(slots: Slot[], day: number, minute: number) {
  const now = day * DAY_END + minute;
  const week = 7 * DAY_END;
  const wait = (s: Slot) => (s.day * DAY_END + s.start - now + week) % week || week;
  return slots.reduce<Slot | undefined>((a, b) => (!a || wait(b) < wait(a) ? b : a), undefined);
}

export const clash = (slots: Slot[], s: Slot) =>
  slots.find((o) => o.id !== s.id && o.day === s.day && o.start < s.end && s.start < o.end);

export const copyDay = (slots: Slot[], from: number, to: number[]): Slot[] => [
  ...slots.filter((s) => s.day === from || !to.includes(s.day)),
  ...to
    .filter((d) => d !== from)
    .flatMap((day) => slots.filter((s) => s.day === from).map((s) => ({ ...s, day, id: crypto.randomUUID() }))),
];

export const daysText = (days: number[]) => {
  const d = [...days].sort().join("");
  return { "0123456": "Every day", "01234": "Weekdays", "56": "Weekends" }[d] ?? [...d].map((x) => DAYS[+x].slice(0, 3)).join(", ");
};

export const hhmm = (m: number) =>
  `${String(Math.floor(m / 60) % 24).padStart(2, "0")}:${String(m % 60).padStart(2, "0")}`;

/** "00:00" as an end time means midnight at the end of the day. */
export const parseTime = (v: string, isEnd = false) => {
  const [h, m] = v.split(":").map(Number);
  const t = h * 60 + m;
  return isEnd && t === 0 ? DAY_END : t;
};
