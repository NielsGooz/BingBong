export type Station = { id: string; name: string; url: string; color: string };

const tritonUrl = (mount: string) =>
  `https://playerservices.streamtheworld.com/api/livestream-redirect/${mount}.mp3`;

/** All eight answered with audio/mpeg and CORS headers on 2026-12-15. */
export const DEFAULT_STATIONS: Station[] = [
  { id: "npo1", name: "NPO Radio 1", url: "https://icecast.omroep.nl/radio1-bb-mp3", color: "#6aa5ff" },
  { id: "npo2", name: "NPO Radio 2", url: "https://icecast.omroep.nl/radio2-bb-mp3", color: "#ff9a4a" },
  { id: "3fm", name: "NPO 3FM", url: "https://icecast.omroep.nl/3fm-bb-mp3", color: "#ffd84f" },
  { id: "qmusic", name: "Qmusic", url: "https://stream.qmusic.nl/qmusic/mp3", color: "#ff7fb4" },
  { id: "538", name: "Radio 538", url: tritonUrl("RADIO538"), color: "#b197ff" },
  { id: "sky", name: "Sky Radio", url: tritonUrl("SKYRADIO"), color: "#5edcff" },
  { id: "radio10", name: "Radio 10", url: tritonUrl("RADIO10"), color: "#9be67c" },
  { id: "slam", name: "SLAM!", url: "https://stream.slam.nl/slam_mp3", color: "#f6efd9" },
];

const EXTRA = ["#4fe3c1", "#ffb3a0", "#c8e64f", "#8fb8ff", "#f29bff", "#ffc46b"];
export const colorFor = (n: number) => EXTRA[n % EXTRA.length];
