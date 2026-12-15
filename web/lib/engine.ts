"use client";
/**
 * PREVIEW ENGINE. Runs the whole signal chain in this browser with Web Audio, so the console
 * can be judged with real radio before the .NET engine exists. It is heard on this device only.
 * Phase 1 replaces the audio in here with the WHEP stream, and the state with SignalR.
 * Components only use `useEngine`, `engine` and `onFrame`, so they do not change.
 */
import { useSyncExternalStore } from "react";
import { BANDS, EQ_Q } from "./dsp";
import { live, meter } from "./live";
import { amsterdam, nextSlot, slotAt, type Slot } from "./schedule";
import { DEFAULT_STATIONS, type Station } from "./stations";

export type Preset = { name: string; gains: number[] };
export type Talk = "idle" | "asking" | "recording" | "sending";
export type State = {
  power: boolean;
  stations: Station[];
  /** What should sound now: the plan's station, or the one picked by hand when the plan is off. */
  stationId: string | null;
  picked: string | null;
  paused: boolean;
  signal: "off" | "connecting" | "on" | "lost";
  slots: Slot[];
  scheduleOn: boolean;
  eq: number[];
  presets: Preset[];
  volume: number;
  shittiness: number;
  talk: Talk;
  notice: string | null;
  queue: { id: string; text: string; lang: string }[];
};

const workweek: Slot[] = [0, 1, 2, 3, 4].flatMap((day) => [
  { id: `a${day}`, day, start: 480, end: 720, stationId: "npo2" },
  { id: `b${day}`, day, start: 720, end: 780, stationId: "npo1" },
  { id: `c${day}`, day, start: 780, end: day === 4 ? 900 : 1080, stationId: "sky" },
  ...(day === 4 ? [{ id: "d4", day, start: 900, end: 1080, stationId: "538" }] : []),
]);

const initial: State = {
  power: false,
  stations: DEFAULT_STATIONS,
  stationId: null,
  picked: null,
  paused: false,
  signal: "off",
  slots: workweek,
  scheduleOn: true,
  eq: BANDS.map(() => 0),
  presets: [],
  volume: 0.7,
  shittiness: 50,
  talk: "idle",
  notice: null,
  queue: [],
};

const KEY = "bingbong.preview.v1";
const SAVED = ["picked", "paused", "stations", "slots", "scheduleOn", "eq", "presets", "volume", "shittiness"] as const;

let state = initial;
if (typeof window !== "undefined") {
  try {
    state = { ...initial, ...JSON.parse(localStorage.getItem(KEY) ?? "{}") };
  } catch {
    // Damaged storage: start from the defaults.
  }
}

const listeners = new Set<() => void>();
function set(patch: Partial<State>) {
  state = { ...state, ...patch };
  if (SAVED.some((k) => k in patch)) {
    localStorage.setItem(KEY, JSON.stringify(Object.fromEntries(SAVED.map((k) => [k, state[k]]))));
  }
  listeners.forEach((l) => l());
}
const subscribe = (l: () => void) => {
  listeners.add(l);
  return () => void listeners.delete(l);
};
export const useEngine = <T>(pick: (s: State) => T): T =>
  useSyncExternalStore(subscribe, () => pick(state), () => pick(initial));

// ---------------------------------------------------------------- audio graph

type Deck = { el: HTMLAudioElement; gain: GainNode };
type Graph = ReturnType<typeof build>;
let graph: Graph | null = null;
const buf = new Float32Array(2048);

function build(ctx: AudioContext) {
  const gain = (v = 1) => new GainNode(ctx, { gain: v });
  const music = gain();
  const eq = BANDS.map((frequency, i) => new BiquadFilterNode(ctx, { type: "peaking", frequency, Q: EQ_Q, gain: state.eq[i] }));
  const duck = gain();
  const bus = gain();
  // ponytail: the browser's compressor stands in for the engine's true limiter in preview only.
  const limiter = new DynamicsCompressorNode(ctx, { threshold: -3, knee: 0, ratio: 20, attack: 0.002, release: 0.12 });
  const volume = gain(state.volume ** 2);
  ([music, ...eq, duck, bus, limiter, volume] as AudioNode[]).reduce((a, b) => a.connect(b));
  volume.connect(ctx.destination);

  const split = new ChannelSplitterNode(ctx, { numberOfOutputs: 2 });
  const meters = [0, 1].map((ch) => {
    const a = new AnalyserNode(ctx, { fftSize: 2048 });
    split.connect(a, ch);
    return a;
  });
  limiter.connect(split);
  const spectrum = new AnalyserNode(ctx, { fftSize: 4096, smoothingTimeConstant: 0.8, minDecibels: -88, maxDecibels: -18 });
  limiter.connect(spectrum);

  const decks: Deck[] = [0, 1].map(() => {
    const el = new Audio();
    el.crossOrigin = "anonymous";
    const g = gain(0);
    ctx.createMediaElementSource(el).connect(g).connect(music);
    return { el, gain: g };
  });

  // Intercom chain, in the order of the spec.
  const speech = gain();
  const low = new BiquadFilterNode(ctx, { type: "highpass" });
  const high = new BiquadFilterNode(ctx, { type: "lowpass" });
  const horn = new BiquadFilterNode(ctx, { type: "peaking", frequency: 1200 });
  const squash = new DynamicsCompressorNode(ctx, { attack: 0.003, release: 0.09, knee: 4 });
  const clip = new WaveShaperNode(ctx);
  const crush = new AudioWorkletNode(ctx, "crusher", { channelCount: 1, channelCountMode: "explicit", outputChannelCount: [1] });
  const trim = gain(0.8);
  ([speech, low, high, horn, squash, clip, crush, trim, bus] as AudioNode[]).reduce((a, b) => a.connect(b));

  const noise = new AudioBuffer({ length: ctx.sampleRate * 2, sampleRate: ctx.sampleRate });
  const n = noise.getChannelData(0);
  for (let i = 0; i < n.length; i++) n[i] = Math.random() * 2 - 1;
  const hiss = gain(0);
  const hissSrc = new AudioBufferSourceNode(ctx, { buffer: noise, loop: true });
  hissSrc.connect(new BiquadFilterNode(ctx, { type: "bandpass", frequency: 2600, Q: 0.4 })).connect(hiss).connect(bus);
  hissSrc.start();
  const hum = gain(0);
  [[50, 1], [100, 0.5], [150, 0.35], [250, 0.15]].forEach(([frequency, v]) => {
    const o = new OscillatorNode(ctx, { frequency });
    o.connect(gain(v)).connect(hum);
    o.start();
  });
  hum.connect(bus);

  return { ctx, eq, duck, bus, volume, meters, spectrum, decks, speech, low, high, horn, squash, clip, crush, hiss, hum, noise, active: 0 };
}

function measure() {
  const g = graph;
  if (!g || !state.power) {
    live.left = live.right = live.peak = 0;
    live.spectrum.fill(0);
    return;
  }
  live.peak = 0;
  const avg = g.meters.map((m) => {
    m.getFloatTimeDomainData(buf);
    let sum = 0;
    for (const x of buf) {
      const a = Math.abs(x);
      sum += a;
      if (a > live.peak) live.peak = a;
    }
    // Mean of the rectified signal, scaled so a sine reads its RMS. 0 VU = -9 dBFS, because radio is mastered loud.
    return ((sum / buf.length) * 1.1107) / 0.355;
  });
  [live.left, live.right] = avg;
  g.spectrum.getByteFrequencyData(live.spectrum);
  live.rate = g.ctx.sampleRate;
  live.mic = 0;
  if (mic && state.talk === "recording") {
    mic.meter.getFloatTimeDomainData(buf);
    for (const x of buf) live.mic = Math.max(live.mic, Math.abs(x));
  }
}

meter.read = measure;

const ramp = (p: AudioParam, v: number, t = 0.03) => p.setTargetAtTime(v, graph!.ctx.currentTime, t / 3);

// ---------------------------------------------------------------- radio

let tuning = 0;
let retry: ReturnType<typeof setTimeout> | undefined;

async function play(id: string | null) {
  const turn = ++tuning;
  clearTimeout(retry);
  const g = graph;
  set({ signal: id ? "connecting" : "off" });
  if (!g || !state.power) return;
  const old = g.decks[g.active];
  const station = state.stations.find((s) => s.id === id);
  if (!station) {
    fade(old, 0);
    return;
  }
  const next = g.decks[1 - g.active];
  next.el.src = station.url;
  try {
    await next.el.play();
    if (turn !== tuning) return;
    g.active = 1 - g.active;
    fade(next, 1);
    fade(old, 0);
    set({ signal: "on" });
    next.el.onerror = next.el.onended = () => turn === tuning && lost(id!);
  } catch {
    if (turn === tuning) lost(id!);
  }
}
function lost(id: string) {
  set({ signal: "lost" });
  retry = setTimeout(() => playing === id && play(id), 4000);
}
function fade(d: Deck, to: number) {
  const t = graph!.ctx.currentTime;
  d.gain.gain.cancelScheduledValues(t);
  d.gain.gain.setTargetAtTime(to, t, 0.25);
  if (to) return;
  const src = d.el.src;
  setTimeout(() => {
    // Skip when the deck was reused for another station during the fade.
    if (d.el.src !== src || graph!.decks[graph!.active] === d && state.signal === "on") return;
    d.el.onerror = d.el.onended = null;
    d.el.removeAttribute("src");
    d.el.load();
  }, 1500);
}

/** The plan is strict: while it is on, an empty block is silence and nobody can pick another station. */
function wanted() {
  if (!state.scheduleOn) return state.picked ?? state.stations[0]?.id ?? null;
  const now = amsterdam(new Date());
  return slotAt(state.slots, now.day, now.minute)?.stationId ?? null;
}
let playing: string | null = null;
/** Level-triggered: compares what should sound with what does, so a missed second or a sleep is corrected. */
function sync() {
  const id = wanted();
  if (id !== state.stationId) set({ stationId: id });
  const sound = state.power && !state.paused ? id : null;
  if (sound === playing) return;
  playing = sound;
  void play(sound);
}
if (typeof window !== "undefined") setInterval(sync, 1000);

// ---------------------------------------------------------------- intercom

let mic: { stream: MediaStream; meter: AnalyserNode; idle?: ReturnType<typeof setTimeout> } | null = null;
let recorder: MediaRecorder | null = null;
let held = false;
const sleep = (s: number) => new Promise((r) => setTimeout(r, s * 1000));
const CHIME = 1.25;

function dressUp() {
  const g = graph!;
  const s = state.shittiness / 100;
  const mix = (a: number, b: number) => a + (b - a) * s;
  g.low.frequency.value = mix(110, 480);
  g.high.frequency.value = 9000 * (2700 / 9000) ** s;
  g.horn.gain.value = mix(0, 13);
  g.horn.Q.value = mix(0.8, 3.5);
  g.squash.threshold.value = mix(-14, -46);
  g.squash.ratio.value = mix(3, 20);
  const drive = mix(0.6, 12);
  g.clip.curve = Float32Array.from({ length: 1025 }, (_, i) => Math.tanh(((i - 512) / 512) * drive) / Math.tanh(drive)) as Float32Array<ArrayBuffer>;
  g.crush.parameters.get("rate")!.value = 32000 * (8000 / 32000) ** Math.min(1, s * 1.6);
  g.crush.parameters.get("bits")!.value = mix(14, 5);
}

function click(level: number) {
  const g = graph!;
  const t = g.ctx.currentTime;
  const env = new GainNode(g.ctx, { gain: level });
  env.gain.setTargetAtTime(0, t, 0.004);
  const src = new AudioBufferSourceNode(g.ctx, { buffer: g.noise });
  src.connect(env).connect(g.bus);
  src.start(t, Math.random(), 0.05);
}

function chime() {
  const g = graph!;
  [[659.26, 0.06], [523.25, 0.56]].forEach(([f, at]) => {
    const t = g.ctx.currentTime + at;
    [[1, 0.3], [2, 0.09], [3.01, 0.05], [4.2, 0.02]].forEach(([k, v]) => {
      const env = new GainNode(g.ctx, { gain: 0 });
      env.gain.setValueAtTime(0, t);
      env.gain.linearRampToValueAtTime(v, t + 0.006);
      env.gain.setTargetAtTime(0, t + 0.006, 0.34 / k);
      const o = new OscillatorNode(g.ctx, { frequency: f * k });
      o.connect(env).connect(g.bus);
      o.start(t);
      o.stop(t + 2.2);
    });
  });
}

/** Opens the channel, plays the chime, runs the message, closes with squelch. Always restores the music. */
async function onAir(message: () => Promise<void>) {
  const g = graph!;
  const s = state.shittiness / 100;
  set({ talk: "sending" });
  try {
    dressUp();
    ramp(g.duck.gain, 0.12, 0.25);
    click(0.25);
    chime();
    ramp(g.hiss.gain, 0.004 + s * 0.05, 0.1);
    ramp(g.hum.gain, s * s * 0.05, 0.1);
    await sleep(CHIME);
    await message();
    ramp(g.hiss.gain, 0.05 + s * 0.3, 0.01);
    await sleep(0.05 + s * 0.12);
  } finally {
    ramp(g.hiss.gain, 0, 0.01);
    ramp(g.hum.gain, 0, 0.01);
    click(0.15 + s * 0.2);
    ramp(g.duck.gain, 1, 0.9);
    set({ talk: "idle" });
    void drain();
  }
}

function releaseMic() {
  mic?.stream.getTracks().forEach((t) => t.stop());
  mic = null;
}

async function drain() {
  if (state.talk !== "idle" || !state.queue.length || !state.power) return;
  const [item, ...rest] = state.queue;
  set({ queue: rest });
  await onAir(
    () =>
      new Promise<void>((done) => {
        // Preview only: the browser's own voice cannot be routed through the intercom chain. Piper can.
        const u = new SpeechSynthesisUtterance(item.text);
        u.lang = item.lang;
        u.voice = speechSynthesis.getVoices().find((v) => v.lang.replace("_", "-").startsWith(item.lang)) ?? null;
        u.onend = u.onerror = () => done();
        setTimeout(done, 20000);
        speechSynthesis.speak(u);
      }),
  );
}

// ---------------------------------------------------------------- commands

export const engine = {
  async power() {
    if (state.power) {
      set({ power: false, queue: [] });
      sync();
      releaseMic();
      return;
    }
    if (!graph) {
      const ctx = new AudioContext({ latencyHint: "interactive" });
      await ctx.audioWorklet.addModule("/crusher.js");
      graph = build(ctx);
    }
    await graph.ctx.resume();
    set({ power: true, notice: null });
    sync();
  },
  async tune(id: string) {
    if (state.scheduleOn) return set({ notice: "The week plan decides what plays. Switch it off to choose a station yourself." });
    set({ picked: id, paused: false });
    if (!state.power) await engine.power();
    sync();
  },
  setPaused(paused: boolean) {
    set({ paused });
    sync();
  },
  setScheduleOn(scheduleOn: boolean) {
    // Switching the plan off keeps what is playing.
    set({ scheduleOn, picked: scheduleOn ? state.picked : (state.stationId ?? state.picked), notice: null });
    sync();
  },
  setSlots(slots: Slot[]) {
    set({ slots });
    sync();
  },
  setStations(stations: Station[]) {
    const ids = new Set(stations.map((s) => s.id));
    set({ stations, slots: state.slots.filter((s) => ids.has(s.stationId)) });
    if (state.picked && !ids.has(state.picked)) set({ picked: null });
    sync();
  },
  setEq(eq: number[]) {
    set({ eq });
    graph?.eq.forEach((f, i) => ramp(f.gain, eq[i]));
  },
  savePreset(name: string) {
    set({ presets: [...state.presets.filter((p) => p.name !== name), { name, gains: state.eq }] });
  },
  deletePreset(name: string) {
    set({ presets: state.presets.filter((p) => p.name !== name) });
  },
  setVolume(volume: number) {
    set({ volume });
    if (graph) ramp(graph.volume.gain, volume ** 2);
  },
  setShittiness(shittiness: number) {
    set({ shittiness });
  },
  dismiss() {
    set({ notice: null });
  },

  async press() {
    if (state.talk !== "idle" || held) return;
    held = true;
    if (!state.power) await engine.power();
    if (!mic) {
      set({ talk: "asking", notice: null });
      try {
        const stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true } });
        const meter = new AnalyserNode(graph!.ctx, { fftSize: 2048 });
        graph!.ctx.createMediaStreamSource(stream).connect(meter);
        mic = { stream, meter };
      } catch {
        held = false;
        set({ talk: "idle", notice: "The microphone is blocked. Allow it in the address bar of your browser, then hold the button again." });
        return;
      }
      if (!held) {
        // The permission question ended the press.
        set({ talk: "idle", notice: "Microphone ready. Hold the button and speak." });
        return;
      }
    }
    clearTimeout(mic.idle);
    const parts: Blob[] = [];
    const began = performance.now();
    recorder = new MediaRecorder(mic.stream);
    recorder.ondataavailable = (e) => parts.push(e.data);
    recorder.onstop = async () => {
      // An open mic lowers music quality on iPhones, so let it go after two idle minutes.
      if (mic) mic.idle = setTimeout(releaseMic, 120_000);
      if (performance.now() - began < 300) return set({ talk: "idle", notice: "Too short. Hold the button while you speak." });
      try {
        const g = graph!;
        const buffer = await g.ctx.decodeAudioData(await new Blob(parts).arrayBuffer());
        await onAir(
          () =>
            new Promise<void>((done) => {
              const src = new AudioBufferSourceNode(g.ctx, { buffer });
              src.connect(g.speech);
              src.onended = () => done();
              src.start();
            }),
        );
      } catch {
        set({ talk: "idle", notice: "That recording could not be played. Try again." });
      }
    };
    recorder.start();
    ramp(graph!.duck.gain, 0.12, 0.2);
    set({ talk: "recording", notice: null });
  },
  release() {
    held = false;
    if (recorder?.state === "recording") recorder.stop();
  },
  announce(text: string, lang: string) {
    set({ queue: [...state.queue, { id: crypto.randomUUID(), text, lang }] });
    if (state.power) void drain();
    else void engine.power().then(drain);
  },
  unqueue(id: string) {
    set({ queue: state.queue.filter((q) => q.id !== id) });
  },
  /** Connects for real and waits for real sound, not only for an HTTP answer. */
  async test(url: string): Promise<"sound" | "silent" | "failed"> {
    const el = new Audio();
    el.crossOrigin = "anonymous";
    const ctx = new AudioContext();
    try {
      await ctx.resume();
      const a = new AnalyserNode(ctx, { fftSize: 2048 });
      ctx.createMediaElementSource(el).connect(a);
      el.src = url;
      await Promise.race([el.play(), sleep(8).then(() => Promise.reject(new Error("timeout")))]);
      const data = new Float32Array(2048);
      for (let i = 0; i < 25; i++) {
        await sleep(0.2);
        a.getFloatTimeDomainData(data);
        if (data.some((x) => Math.abs(x) > 0.003)) return "sound";
      }
      return "silent";
    } catch {
      return "failed";
    } finally {
      el.pause();
      el.removeAttribute("src");
      void ctx.close();
    }
  },
};

/** What the plan does now and next, for the tuner text. */
export function planText(s: State, date: Date) {
  const now = amsterdam(date);
  const name = (id?: string) => s.stations.find((x) => x.id === id)?.name ?? "";
  if (!s.scheduleOn) return "Picked by hand. The week plan is off.";
  const cur = slotAt(s.slots, now.day, now.minute);
  const next = nextSlot(s.slots, now.day, now.minute);
  return { cur, next, curName: name(cur?.stationId), nextName: name(next?.stationId), day: now.day };
}
