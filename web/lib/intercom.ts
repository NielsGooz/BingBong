"use client";
/** Hold to talk. The microphone goes live to the engine, which plays it after the chime on every speaker. */
import { get, may, mute, set } from "./engine";
import { live } from "./live";

/** A shorter press is a mistake, and nobody hears it. */
const SHORT = 120;
/** What was said just before the button came up is still on its way through the browser. */
const TAIL = 150;
/** The stream runs a little behind, so the end of your own message still has to pass. */
const ECHO = 500;

const BLOCKED = "The microphone is blocked. Allow it in the address bar of your browser, then hold the button again.";
/** An open microphone lowers the music quality on iPhones, so let it go after two idle minutes. */
const IDLE = 120_000;

let mic: { stream: MediaStream; ctx: AudioContext; idle?: ReturnType<typeof setTimeout> } | null = null;
let opening: Promise<void> | null = null;
let rate = 48000;
let hear: ((piece: ArrayBuffer) => void) | null = null;
let held = false;
let letGo = () => {};
let unmute: ReturnType<typeof setTimeout> | undefined;

async function openMic() {
  const ctx = new AudioContext({ latencyHint: "interactive" });
  rate = ctx.sampleRate;
  const stream = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true } }).catch((e) => {
    void ctx.close();
    throw e;
  });
  mic = { stream, ctx, idle: setTimeout(closeMic, IDLE) };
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

/**
 * One message. Sound from before the connection is open waits here, so the first word is never lost.
 * The microphone may still be opening. The button says when it is ready, and the chime takes longer than that.
 */
function talk(ready: Promise<void> | null) {
  let over = false;
  let waiting: ArrayBuffer[] = [];
  let socket: WebSocket | null = null;
  let released = false;
  const end = (notice: string | null) => {
    over = true;
    clearTimeout(start);
    if (socket) {
      socket.onopen = socket.onclose = null;
      socket.close();
    }
    hear = null;
    letGo = () => {};
    live.mic = 0;
    clearTimeout(mic?.idle);
    if (mic) mic.idle = setTimeout(closeMic, IDLE);
    unmute = setTimeout(() => mute(false), ECHO);
    set({ talk: "idle", notice });
  };
  const start = setTimeout(() => {
    socket = new WebSocket(`wss://${location.host}/api/talk?rate=${rate}&shittiness=${get().shittiness}`);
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
  mute(true);
  const on = () => {
    clearTimeout(mic?.idle);
    set({ talk: "recording", notice: null });
  };
  if (!ready) return on();
  ready.then(
    () => !over && get().talk === "asking" && on(),
    () => !over && ((held = false), end(BLOCKED)),
  );
}

export const intercom = {
  async press() {
    const s = get();
    if (s.talk !== "idle" || held) return;
    if (!may(s, "intercom")) return set({ notice: s.me ? "Your account may not use the intercom." : "Sign in to use the intercom." });
    held = true;
    if (mic && !opening && mic.ctx.state !== "closed") {
      void mic.ctx.resume();
      return talk(null);
    }
    set({ talk: "asking", notice: null });
    const ready = (opening ??= openMic()
      .catch((e) => {
        closeMic();
        throw e;
      })
      .finally(() => (opening = null)));
    ready.catch(() => {}); // Both ways below handle it.
    // Allowed before, so no question comes up: start the chime now. Not every browser can tell.
    const known = await navigator.permissions?.query({ name: "microphone" as PermissionName }).catch(() => null);
    if (known?.state === "granted" && held) return talk(ready);
    try {
      await ready;
    } catch {
      held = false;
      return set({ talk: "idle", notice: BLOCKED });
    }
    // The permission question ended the press.
    if (!held) return set({ talk: "idle", notice: "Microphone ready. Hold the button and speak." });
    talk(null);
  },
  release() {
    held = false;
    letGo();
  },
};
