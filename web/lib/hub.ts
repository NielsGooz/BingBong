import { HubConnectionBuilder, LogLevel } from "@microsoft/signalr";
import { live } from "./live";
import type { Alarm, Slot } from "./schedule";
import type { Station } from "./stations";

export type Signal = "off" | "connecting" | "on" | "lost";
/** What the engine reports about itself, once a second and on every change. Null means unreachable. */
export type EngineState = { paused: boolean; signal: Signal; sourceId: string | null; encoder: boolean; effect: string | null; /** Who is on the air, as a short sentence. */ talker: string | null };
/** What plays now, as far as the station tells. A programme has the broadcaster as artist. */
export type Track = { stationId: string; title: string; artist: string | null; cover: string | null };
/** Typed text that waits or is being spoken. */
export type Announcement = { id: string; who: string; text: string };
export type Preset = { name: string; gains: number[] };
export type Radio = {
  paused: boolean;
  volume: number;
  eq: number[];
  presets: Preset[];
  stations: Station[];
  slots: Slot[];
  planOn: boolean;
  picked: string | null;
  planVersion: number;
  alarms: Alarm[];
};
/** The shared state and the station that should sound now. A higher revision is newer. */
export type RadioView = { radio: Radio; stationId: string | null; revision: number };

type On = {
  state: (s: EngineState | null) => void;
  radio?: (v: RadioView) => void;
  track?: (t: Track | null) => void;
  announcements?: (a: Announcement[]) => void;
  /** Accounts or permissions changed. */
  session?: () => void;
  /** Files or playlists changed. */
  library?: () => void;
  online?: (yes: boolean) => void;
};

/** Follows the radio through the API, and moves the VU meters. Keeps trying for as long as it is open. */
export function follow(on: On) {
  const hub = new HubConnectionBuilder()
    .withUrl("/hub")
    .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (c) => Math.min(500 * 2 ** c.previousRetryCount, 5000) })
    .configureLogging(LogLevel.None)
    .build();
  const state = (s: EngineState | null) => {
    if (!s) live.left = live.right = live.peak = 0;
    on.state(s);
  };
  hub.on("state", state);
  hub.on("meters", ([left, right, peak]: number[]) => {
    // Mean of the rectified signal, scaled so a sine reads its RMS. 0 VU = -9 dBFS, because radio is mastered loud.
    live.left = (left * 1.1107) / 0.355;
    live.right = (right * 1.1107) / 0.355;
    live.peak = peak;
  });
  hub.on("radio", (v: RadioView) => on.radio?.(v));
  hub.on("track", (t: Track | null) => on.track?.(t));
  hub.on("announcements", (a: Announcement[]) => on.announcements?.(a));
  hub.on("session", () => on.session?.());
  hub.on("library", () => on.library?.());
  hub.onreconnecting(() => {
    on.online?.(false);
    state(null);
  });
  hub.onreconnected(() => on.online?.(true));
  let closed = false;
  // Automatic reconnect only covers a connection that has worked once.
  const start = () =>
    void hub.start().then(
      () => on.online?.(true),
      () => !closed && setTimeout(start, 2000),
    );
  start();
  return () => {
    closed = true;
    void hub.stop();
  };
}
