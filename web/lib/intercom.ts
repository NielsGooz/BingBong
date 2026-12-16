"use client";
/**
 * Hold to talk. The microphone goes live to the engine, which plays it after the chime on every speaker.
 * Announcing is still a PREVIEW: the voice of this browser, heard on this device only.
 */
import { get, may, mute, set } from "./engine";
import { live } from "./live";

/** A shorter press is a mistake, and nobody hears it. */
const SHORT = 120;
/** What was said just before the button came up is still on its way through the browser. */
const TAIL = 150;
/** The stream runs a little behind, so the end of your own message still has to pass. */
const ECHO = 500;

let mic: { stream: MediaStream; ctx: AudioContext; idle?: ReturnType<typeof setTimeout> } | null = null;
let hear: ((piece: ArrayBuffer) => void) | null = null;
let held = false;
let letGo = () => {};
let unmute: ReturnType<typeof setTimeout> | undefined;

async function openMic() {
  const stream = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
  const ctx = new AudioContext({ latencyHint: "interactive" });
  mic = { stream, ctx };
  stream.getTracks().forEach((t) => (t.onended = closeMic));
  await ctx.audioWorklet.addModule("/mic.js");
  const node = new AudioWorkletNode(ctx, "mic", { channelCount: 1, channelCountMode: "explicit" });
  node.port.onmessage = (e: MessageEvent<ArrayBuffer>) => hear?.(e.data);
  ctx.createMediaStreamSource(stream).connect(node).connect(ctx.destination);
  await ctx.resume();
}
function closeMic() {
  clearTimeout(mic?.idle);
  mic?.stream.getTracks().forEach((t) => t.stop());
  void mic?.ctx.close();
  mic = null;
}

/** One message. Sound from before the connection is open waits here, so the first word is never lost. */
function talk() {
  let waiting: ArrayBuffer[] = [];
  let socket: WebSocket | null = null;
  let released = false;
  const end = (notice: string | null) => {
    clearTimeout(start);
    if (socket) {
      socket.onopen = socket.onclose = null;
      socket.close();
    }
    hear = null;
    letGo = () => {};
    live.mic = 0;
    // An open microphone lowers the music quality on iPhones, so let it go after two idle minutes.
    if (mic) mic.idle = setTimeout(closeMic, 120_000);
    unmute = setTimeout(() => mute(false), ECHO);
    set({ talk: "idle", notice });
  };
  const start = setTimeout(() => {
    socket = new WebSocket(`wss://${location.host}/api/talk?rate=${mic?.ctx.sampleRate}&shittiness=${get().shittiness}`);
    socket.onopen = () => {
      waiting.forEach((p) => socket!.send(p));
      waiting = [];
      if (released) socket!.send("end");
    };
    // The server closes when the last word was played, or tells why not.
    socket.onclose = (e) => end(e.code === 1000 ? null : e.reason || "No connection with the server. Nobody heard the end of your message.");
  }, SHORT);
  hear = (piece) => {
    live.mic = new Int16Array(piece).reduce((max, x) => Math.max(max, Math.abs(x)), 0) / 32768;
    if (socket?.readyState === WebSocket.OPEN) socket.send(piece);
    else waiting.push(piece);
  };
  letGo = () => {
    letGo = () => {};
    if (!socket) return end("Too short. Hold the button while you speak.");
    set({ talk: "sending" });
    setTimeout(() => {
      hear = null;
      live.mic = 0;
      released = true;
      if (socket?.readyState === WebSocket.OPEN) socket.send("end");
    }, TAIL);
    setTimeout(() => socket?.onclose && end("The server does not answer. Maybe nobody heard your message."), 15_000);
  };
  clearTimeout(unmute);
  clearTimeout(mic?.idle);
  mute(true);
  set({ talk: "recording", notice: null });
}

let speaking = false;
async function drain() {
  if (speaking) return;
  speaking = true;
  mute(true);
  for (let item; (item = get().queue[0]); ) {
    const { text, lang } = item;
    set({ queue: get().queue.slice(1) });
    await new Promise<void>((done) => {
      const u = new SpeechSynthesisUtterance(text);
      u.lang = lang;
      u.voice = speechSynthesis.getVoices().find((v) => v.lang.replace("_", "-").startsWith(lang)) ?? null;
      u.onend = u.onerror = () => done();
      setTimeout(done, 20_000);
      speechSynthesis.speak(u);
    });
  }
  mute(false);
  speaking = false;
}

export const intercom = {
  setShittiness: (shittiness: number) => set({ shittiness }),

  async press() {
    const s = get();
    if (s.talk !== "idle" || held) return;
    if (!may(s, "intercom")) return set({ notice: s.me ? "Your account may not use the intercom." : "Sign in to use the intercom." });
    held = true;
    if (!mic || mic.ctx.state === "closed") {
      set({ talk: "asking", notice: null });
      try {
        await openMic();
      } catch {
        closeMic();
        held = false;
        return set({ talk: "idle", notice: "The microphone is blocked. Allow it in the address bar of your browser, then hold the button again." });
      }
      // The permission question ended the press.
      if (!held) return set({ talk: "idle", notice: "Microphone ready. Hold the button and speak." });
    } else void mic.ctx.resume();
    talk();
  },
  release() {
    held = false;
    letGo();
  },
  announce(text: string, lang: string) {
    set({ queue: [...get().queue, { id: crypto.randomUUID(), text, lang }] });
    void drain();
  },
  unqueue(id: string) {
    set({ queue: get().queue.filter((q) => q.id !== id) });
  },
};
