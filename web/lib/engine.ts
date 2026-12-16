"use client";
/** The console's side of the shared radio: state comes in over SignalR, commands go out over HTTP. */
import { useSyncExternalStore } from "react";
import { follow, type Announcement, type EngineState, type Radio, type RadioView, type Track } from "./hub";
import type { Library } from "./library";
import { playStream, type Player } from "./player";
import { amsterdam, nextSlot, slotAt, type Alarm, type Slot } from "./schedule";
import type { Station } from "./stations";
import type { Link } from "./whep";

export type { Library, Sound } from "./library";
export const PERMISSIONS = { music: "Music", volume: "Volume", sound: "Sound", plan: "Week plan", library: "Library", effects: "Effects", intercom: "Intercom", announce: "Announce", users: "Users" } as const;
export type Permission = keyof typeof PERMISSIONS;
export type User = { id: number; name: string; permissions: Permission[]; blocked: boolean };
export type Talk = "idle" | "asking" | "recording" | "sending";

export type State = Radio & {
  /** Whether this page knows the shared state and is connected. */
  online: boolean;
  stationId: string | null;
  engine: EngineState | null;
  track: Track | null;
  /** First-time setup is still open. Null until the server has answered. */
  setup: boolean | null;
  me: User | null;
  /** Own music and sound effects. Only for people with an account. */
  library: Library | null;
  /** Whether this device plays the stream. The speaker does not depend on it. */
  listening: boolean;
  link: Link;
  playing: boolean;
  notice: string | null;
  /** How the intercom sounds for your next message or announcement. */
  shittiness: number;
  /** What you do with the intercom. `engine.talker` tells who is on the air. */
  talk: Talk;
  /** The one that plays comes first. */
  announcements: Announcement[];
};

const initial: State = {
  paused: false, volume: 0.7, eq: Array(10).fill(0), presets: [], stations: [], slots: [], planOn: false, picked: null, planVersion: 0, alarms: [],
  online: false, stationId: null, engine: null, track: null, setup: null, me: null, library: null,
  listening: false, link: "connecting", playing: false, notice: null,
  shittiness: 50, talk: "idle", announcements: [],
};

let state = initial;
const listeners = new Set<() => void>();
export const get = () => state;
export function set(patch: Partial<State>) {
  state = { ...state, ...patch };
  listeners.forEach((l) => l());
}
const subscribe = (l: () => void) => {
  listeners.add(l);
  return () => void listeners.delete(l);
};
export const useEngine = <T>(pick: (s: State) => T): T => useSyncExternalStore(subscribe, () => pick(state), () => pick(initial));
export const may = (s: State, p: Permission) => s.online && !!s.me?.permissions.includes(p);
/** For showing a control as usable. The server decides again on every command. */
export const useMay = (p: Permission) => useEngine((s) => may(s, p));

// ---------------------------------------------------------------- state from the server

let view: RadioView | null = null;
/** Changes made here that the server has not confirmed yet, so a fader never jumps back under your finger. */
let own: Partial<Radio> = {};

function receive(v: RadioView) {
  if (view && v.revision < view.revision) return;
  view = v;
  show();
}
function show(patch: Partial<State> = {}) {
  if (view) set({ ...view.radio, stationId: view.stationId, ...own, ...patch });
}

export async function readSession() {
  try {
    const r = await fetch("/api/session", { cache: "no-store" });
    if (r.ok) {
      const s = (await r.json()) as { setup: boolean; user: User | null };
      set({ setup: s.setup, me: s.user });
      if (s.user) await readLibrary();
      else set({ library: null });
    }
  } catch {
    // Offline. The next connection asks again.
  }
}

async function readLibrary() {
  if (!state.me) return;
  try {
    const r = await fetch("/api/library", { cache: "no-store" });
    if (r.ok) set({ library: (await r.json()) as Library });
  } catch {
    // Offline. The next connection asks again.
  }
}

/** Connects the console. Returns the way to stop. */
export const connect = () =>
  follow({
    state: (engine) => set({ engine }),
    radio: receive,
    track: (track) => set({ track }),
    announcements: (announcements) => set({ announcements }),
    session: () => void readSession(),
    library: () => void readLibrary(),
    online: (online) => {
      if (online) void readSession();
      set({ online });
    },
  });

// ---------------------------------------------------------------- commands to the server

export class Refused extends Error {}
/** Sends one request. Throws `Refused` with a text for the user. */
export async function call<T = void>(method: string, path: string, body?: unknown): Promise<T> {
  let r: Response;
  try {
    const raw = body === undefined || body instanceof Blob;
    r = await fetch(`/api/${path}`, { method, headers: raw ? undefined : { "Content-Type": "application/json" }, body: raw ? body : JSON.stringify(body) });
  } catch {
    throw new Refused("No connection with the server. Try again.");
  }
  if (r.status === 401) void readSession();
  const text = await r.text();
  let answer: unknown;
  try {
    answer = text ? JSON.parse(text) : undefined;
  } catch {
    answer = undefined;
  }
  if (!r.ok) throw new Refused((answer as { error?: string } | undefined)?.error ?? `The server answered with error ${r.status}.`);
  return answer as T;
}

const lanes: Record<string, { next?: unknown; busy: boolean }> = {};
/** Shows a change at once and sends it. While one request runs only the newest value waits, so dragging cannot pile up. */
async function change(need: Permission, patch: Partial<Radio>, path: string, body: unknown, method = "PUT") {
  if (!may(state, need)) return set({ notice: state.me ? "Your account may not change this." : "Sign in to change this." });
  own = { ...own, ...patch };
  show({ notice: null });
  const lane = (lanes[path] ??= { busy: false });
  lane.next = body;
  if (lane.busy) return;
  lane.busy = true;
  try {
    while (lane.next !== undefined) {
      const now = lane.next;
      lane.next = undefined;
      const [v] = await Promise.all([call<RadioView>(method, path, now), new Promise((r) => setTimeout(r, 40))]);
      if (lane.next === undefined) forget(patch);
      receive(v);
    }
  } catch (e) {
    lane.next = undefined;
    forget(patch);
    show({ notice: (e as Error).message });
  } finally {
    lane.busy = false;
  }
}
const forget = (patch: Partial<Radio>) => (own = Object.fromEntries(Object.entries(own).filter(([k]) => !(k in patch))));

// ---------------------------------------------------------------- sound on this device

let player: Player | null = null;
export const mute = (yes: boolean) => player?.mute(yes);

export const engine = {
  listen() {
    if (player && state.link === "on" && !state.playing) return player.start(); // The browser waited for this click.
    if (player) {
      player.stop();
      player = null;
      return set({ listening: false, playing: false, link: "connecting" });
    }
    set({ listening: true });
    player = playStream((link, playing) => set({ link, playing }));
  },
  setPaused: (paused: boolean) => change("music", { paused }, "radio/paused", { paused }),
  setVolume: (volume: number) => change("volume", { volume }, "radio/volume", { volume }),
  tune(id: string) {
    if (state.planOn) return set({ notice: "The week plan decides what plays. Switch it off to choose a station yourself." });
    return change("music", { picked: id, paused: false }, "radio/station", { id });
  },
  setEq: (eq: number[]) => change("sound", { eq }, "radio/eq", { gains: eq }),
  savePreset: (name: string) => change("sound", {}, `radio/presets/${encodeURIComponent(name)}`, { gains: state.eq }),
  deletePreset: (name: string) => change("sound", {}, `radio/presets/${encodeURIComponent(name)}`, null, "DELETE"),
  setPlanOn: (planOn: boolean) => change("plan", { planOn }, "radio/plan", { on: planOn }),
  setSlots: (slots: Slot[]) => change("plan", { slots }, "radio/slots", { slots, version: state.planVersion }),
  setStations: (stations: Station[]) => change("plan", {}, "radio/stations", { stations, version: state.planVersion }),
  setLogo: (id: string, picture: Blob | null) => change("plan", {}, `radio/stations/${id}/logo`, picture, picture ? "PUT" : "DELETE"),
  setAlarms: (alarms: Alarm[]) => change("plan", { alarms }, "radio/alarms", { alarms, version: state.planVersion }),
  skip: () => change("music", {}, "radio/skip", null, "POST"),
  playEffect: (id: string) => call("POST", `effects/${id}`).then(() => set({ notice: null }), (e: Error) => set({ notice: e.message })),
  stopEffect: () => call("DELETE", "effects").catch((e: Error) => set({ notice: e.message })),
  setShittiness: (shittiness: number) => set({ shittiness }),
  /** Takes a few seconds, because the voice is made first. Returns whether it worked. */
  announce: (text: string, voice: string) =>
    call("POST", "announcements", { text, voice, shittiness: state.shittiness }).then(
      () => (set({ notice: null }), true),
      (e: Error) => (set({ notice: e.message }), false),
    ),
  stopAnnouncement: (id: string) => call("DELETE", `announcements/${id}`).catch((e: Error) => set({ notice: e.message })),
  sounds: () => state.library?.sounds ?? [],
  setLibrary: (library: Library) => set({ library }),
  /** The engine connects for real and listens for real sound. */
  test: (url: string) =>
    call<{ result: "sound" | "silent" | "failed" }>("POST", "stations/test", { url }).then(
      (r) => r.result,
      () => "failed" as const,
    ),
  dismiss: () => set({ notice: null }),
};

/** The track that belongs to the sound of this moment. */
export const playingNow = (s: Pick<State, "engine" | "track" | "stationId">) =>
  s.engine?.signal === "on" && !s.engine.paused && s.engine.sourceId === s.stationId && s.track?.stationId === s.stationId ? s.track : null;

/** What the plan does now and next, for the tuner text. */
export function planText(s: State, date: Date) {
  const now = amsterdam(date);
  const name = (id?: string) => s.stations.find((x) => x.id === id)?.name ?? "";
  if (!s.planOn) return "Picked by hand. The week plan is off.";
  const cur = slotAt(s.slots, now.day, now.minute);
  const next = nextSlot(s.slots, now.day, now.minute);
  return { cur, next, nextName: name(next?.stationId), day: now.day };
}
