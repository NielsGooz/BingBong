import { HubConnectionBuilder, LogLevel } from "@microsoft/signalr";

/** What the engine reports about itself, once a second and on every change. Null means unreachable. */
export type EngineState = { paused: boolean; sounding: boolean; decoder: boolean; encoder: boolean; frames: number; underruns: number; dropped: number };

/** Follows the engine through the API. Keeps trying for as long as it is open. */
export function follow(on: { state: (s: EngineState | null) => void; meters: (left: number, right: number, peak: number) => void }) {
  const hub = new HubConnectionBuilder()
    .withUrl("/hub")
    .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (c) => Math.min(500 * 2 ** c.previousRetryCount, 5000) })
    .configureLogging(LogLevel.None)
    .build();
  hub.on("state", on.state);
  hub.on("meters", ([left, right, peak]: number[]) => on.meters(left, right, peak));
  hub.onreconnecting(() => on.state(null));
  let closed = false;
  // Automatic reconnect only covers a connection that has worked once.
  const start = () =>
    void hub.start().catch(() => {
      if (!closed) setTimeout(start, 2000);
    });
  start();
  return () => {
    closed = true;
    void hub.stop();
  };
}
