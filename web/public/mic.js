// Passes the microphone on as 16-bit mono, in pieces of 20 ms. Its own output stays silent.
class Mic extends AudioWorkletProcessor {
  piece = new Int16Array(Math.round(sampleRate / 50));
  at = 0;
  process([input]) {
    for (const x of input[0] ?? []) {
      this.piece[this.at++] = Math.max(-1, Math.min(1, x)) * 32767;
      if (this.at < this.piece.length) continue;
      this.port.postMessage(this.piece.buffer, [this.piece.buffer]);
      this.piece = new Int16Array(Math.round(sampleRate / 50));
      this.at = 0;
    }
    return true;
  }
}
registerProcessor("mic", Mic);
