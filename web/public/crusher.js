// Sample-and-hold downsampler with no anti-alias filter, plus bit reduction. The aliasing is the point.
class Crusher extends AudioWorkletProcessor {
  static get parameterDescriptors() {
    return [
      { name: "rate", defaultValue: 8000, minValue: 2000, maxValue: 48000, automationRate: "k-rate" },
      { name: "bits", defaultValue: 8, minValue: 3, maxValue: 16, automationRate: "k-rate" },
    ];
  }
  phase = 1;
  held = 0;
  process([input], [output], { rate, bits }) {
    const x = input[0];
    const y = output[0];
    if (!x) return true;
    const inc = rate[0] / sampleRate;
    const q = 2 ** (bits[0] - 1);
    for (let i = 0; i < y.length; i++) {
      this.phase += inc;
      if (this.phase >= 1) {
        this.phase %= 1;
        this.held = Math.round(x[i] * q) / q;
      }
      y[i] = this.held;
    }
    return true;
  }
}
registerProcessor("crusher", Crusher);
