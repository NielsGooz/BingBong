/** Live signal values. Read inside onFrame, never through React. */
export const live = { left: 0, right: 0, peak: 0, mic: 0, spectrum: new Uint8Array(2048), rate: 48000 };

/** Loudest level between two frequencies, 0..1. Interpolates where a band is narrower than an FFT bin. */
export function bandLevel(from: number, to: number) {
  const s = live.spectrum;
  const scale = s.length / (live.rate / 2);
  const a = from * scale;
  const b = to * scale;
  if (b - a < 1) {
    const i = Math.min(s.length - 2, Math.floor(a));
    return (s[i] + (s[i + 1] - s[i]) * (a - i)) / 255;
  }
  let max = 0;
  for (let i = Math.floor(a); i < b && i < s.length; i++) if (s[i] > max) max = s[i];
  return max / 255;
}

/** Fills `live` once per frame. The page that owns the sound sets it. */
export const meter = { read: () => {} };

const frames = new Set<(dt: number, now: number) => void>();
let raf = 0;
let last = 0;
/** One shared animation loop for every meter, so twenty meters cost one callback. */
export function onFrame(cb: (dt: number, now: number) => void) {
  frames.add(cb);
  if (!raf) {
    last = performance.now();
    raf = requestAnimationFrame(tick);
  }
  return () => {
    frames.delete(cb);
    if (!frames.size) {
      cancelAnimationFrame(raf);
      raf = 0;
    }
  };
}
function tick(now: number) {
  raf = requestAnimationFrame(tick);
  const dt = Math.max(0, (now - last) / 1000);
  last = now;
  meter.read();
  frames.forEach((f) => f(dt, now));
}
