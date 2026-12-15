"use client";
/**
 * PREVIEW. Talking and announcing run in this browser only: nobody else hears them.
 * The engine takes both over in later phases (see PLAN.md), and then this file goes.
 */
import { duck, get, set } from "./engine";
import { live, onFrame } from "./live";

type Graph = ReturnType<typeof build>;
let graph: Graph | null = null;
const buf = new Float32Array(2048);

function build(ctx: AudioContext) {
  const gain = (v = 1) => new GainNode(ctx, { gain: v });
  const bus = new DynamicsCompressorNode(ctx, { threshold: -3, knee: 0, ratio: 20, attack: 0.002, release: 0.12 });
  bus.connect(ctx.destination);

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

  return { ctx, bus, speech, low, high, horn, squash, clip, crush, hiss, hum, noise };
}

async function open() {
  if (!graph) {
    const ctx = new AudioContext({ latencyHint: "interactive" });
    await ctx.audioWorklet.addModule("/crusher.js");
    graph = build(ctx);
  }
  await graph.ctx.resume();
}

const ramp = (p: AudioParam, v: number, t = 0.03) => p.setTargetAtTime(v, graph!.ctx.currentTime, t / 3);

let mic: { stream: MediaStream; meter: AnalyserNode; idle?: ReturnType<typeof setTimeout> } | null = null;
let recorder: MediaRecorder | null = null;
let held = false;
let stopMeter = () => {};
const sleep = (s: number) => new Promise((r) => setTimeout(r, s * 1000));
const CHIME = 1.25;

function dressUp() {
  const g = graph!;
  const s = get().shittiness / 100;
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
  const s = get().shittiness / 100;
  set({ talk: "sending" });
  try {
    dressUp();
    duck(true);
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
    duck(false);
    set({ talk: "idle" });
    void drain();
  }
}

function releaseMic() {
  mic?.stream.getTracks().forEach((t) => t.stop());
  mic = null;
}

async function drain() {
  if (get().talk !== "idle" || !get().queue.length) return;
  const [item, ...rest] = get().queue;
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

export const intercom = {
  setShittiness: (shittiness: number) => set({ shittiness }),

  async press() {
    if (get().talk !== "idle" || held) return;
    held = true;
    await open();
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
      // The permission question ended the press.
      if (!held) set({ talk: "idle", notice: "Microphone ready. Hold the button and speak." });
    }
    if (!held) return;
    clearTimeout(mic.idle);
    const parts: Blob[] = [];
    const began = performance.now();
    recorder = new MediaRecorder(mic.stream);
    recorder.ondataavailable = (e) => parts.push(e.data);
    recorder.onstop = async () => {
      stopMeter();
      live.mic = 0;
      // An open mic lowers music quality on iPhones, so let it go after two idle minutes.
      if (mic) mic.idle = setTimeout(releaseMic, 120_000);
      if (performance.now() - began < 300) {
        duck(false);
        return set({ talk: "idle", notice: "Too short. Hold the button while you speak." });
      }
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
        duck(false);
        set({ talk: "idle", notice: "That recording could not be played. Try again." });
      }
    };
    recorder.start();
    stopMeter = onFrame(() => {
      live.mic = 0;
      mic?.meter.getFloatTimeDomainData(buf);
      for (const x of buf) live.mic = Math.max(live.mic, Math.abs(x));
    });
    duck(true);
    set({ talk: "recording", notice: null });
  },
  release() {
    held = false;
    if (recorder?.state === "recording") recorder.stop();
  },
  announce(text: string, lang: string) {
    set({ queue: [...get().queue, { id: crypto.randomUUID(), text, lang }] });
    void open().then(drain);
  },
  unqueue(id: string) {
    set({ queue: get().queue.filter((q) => q.id !== id) });
  },
};
