export const BANDS = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
export const EQ_Q = 1.41;
export const EQ_MAX = 12;

export const PRESETS: { name: string; gains: number[] }[] = [
  { name: "Flat", gains: [0, 0, 0, 0, 0, 0, 0, 0, 0, 0] },
  { name: "Warm", gains: [3, 4, 4, 2, 0, -1, -1, -2, -2, -3] },
  { name: "Punch", gains: [5, 6, 3, -1, -2, 0, 2, 3, 4, 4] },
  { name: "Voices", gains: [-8, -6, -3, 0, 2, 4, 5, 4, 1, -2] },
  { name: "Late", gains: [-6, -4, -2, 0, 0, 0, -1, -2, -4, -6] },
];

/** Gain in dB of ten RBJ peaking filters in series, the same maths a BiquadFilterNode uses. */
export function eqResponse(gains: number[], freq: number, rate = 48000) {
  let db = 0;
  const w = (2 * Math.PI * freq) / rate;
  for (let i = 0; i < BANDS.length; i++) {
    if (!gains[i]) continue;
    const a = 10 ** (gains[i] / 40);
    const w0 = (2 * Math.PI * BANDS[i]) / rate;
    const al = Math.sin(w0) / (2 * EQ_Q);
    const c = -2 * Math.cos(w0);
    const mag = (b0: number, b2: number) =>
      (b0 + c * Math.cos(w) + b2 * Math.cos(2 * w)) ** 2 + (c * Math.sin(w) + b2 * Math.sin(2 * w)) ** 2;
    db += 10 * Math.log10(mag(1 + al * a, 1 - al * a) / mag(1 + al / a, 1 - al / a));
  }
  return db;
}

/**
 * VU needle: a damped spring that reaches 99% in about 300 ms with roughly 1% overshoot,
 * as on a real movement. Input and output are linear, 1 = 0 VU.
 */
export class Needle {
  pos = 0;
  private v = 0;
  step(target: number, dt: number) {
    const w = 14.5;
    const z = 0.82;
    for (let left = Math.min(dt, 0.1); left > 0; left -= 0.004) {
      const h = Math.min(left, 0.004);
      this.v += (w * w * (target - this.pos) - 2 * z * w * this.v) * h;
      this.pos += this.v * h;
    }
    if (this.pos < 0) this.pos = this.v = 0;
    if (this.pos > 1.5) {
      this.pos = 1.5;
      this.v = 0;
    }
    return this.pos;
  }
}
