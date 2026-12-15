// A radio station for the tests. Two tones take turns, and the track text changes at exactly the same place in the stream.
// Its clock runs 0.03 % fast. It also stands in for the shop that knows the album covers.
import { readFileSync } from "node:fs";
import { createServer } from "node:http";

const FRAME = 192; // Bytes of one 24 ms frame, 64 kbit/s at 48 kHz.
const EVERY = 4800; // Track text after every 25 frames, 0.6 s.
const SONG = 500; // Frames, 12 s.
const tone = (hz) => {
  const file = readFileSync(`/tones/${hz}.mp3`);
  const start = file.indexOf(Buffer.from([0xff, 0xfb])) + FRAME * 100;
  return file.subarray(start, start + FRAME * SONG);
};
const songs = [
  { sound: tone(440), text: "Fugees - Fu gee la" },
  { sound: tone(880), text: "Homewrecker - SOMBR" },
];
const pixel = Buffer.from("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==", "base64");
const known = [["Fugees", "Fu-Gee-La"], ["sombr", "homewrecker"]].map(([artistName, trackName]) => ({ artistName, trackName, artworkUrl100: "http://station:8000/100x100bb.png" }));

createServer((req, res) => {
  if (req.url.startsWith("/search")) return res.end(JSON.stringify({ results: known }));
  if (req.url.startsWith("/600x600bb")) return res.setHeader("Content-Length", pixel.length).end(pixel);
  res.writeHead(200, { "Content-Type": "audio/mpeg", "icy-metaint": EVERY });
  const began = performance.now();
  let sent = 0;
  const timer = setInterval(() => {
    // Three seconds at once, like real stations do.
    while (sent * 24 < (performance.now() - began) * 1.0003 + 3000) {
      const song = songs[Math.floor(sent / SONG) % songs.length];
      const at = (sent % SONG) * FRAME;
      const text = Buffer.from(sent % SONG ? "" : `StreamTitle='${song.text}';StreamUrl='';`);
      const blocks = Math.ceil(text.length / 16);
      // Text can only follow after the first 25 frames of a song.
      res.write(Buffer.concat([song.sound.subarray(at, at + EVERY), Buffer.from([blocks]), text, Buffer.alloc(blocks * 16 - text.length)]));
      sent += EVERY / FRAME;
    }
  }, 100);
  res.on("close", () => clearInterval(timer));
}).listen(8000);
