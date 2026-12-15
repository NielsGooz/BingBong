import { live, meter } from "./live";
import { listen, type Link } from "./whep";

/** Plays the shared stream in this page, and measures its spectrum for the picture. */
export function playStream(on: (link: Link, playing: boolean) => void) {
  const el = document.body.appendChild(document.createElement("audio"));
  const ctx = new AudioContext();
  let node: MediaStreamAudioSourceNode | null = null;
  let link: Link = "connecting";
  let playing = false;
  const tell = () => on(link, playing);

  const start = () =>
    void el.play().then(
      () => {
        // Only for the picture. The sound itself goes through the plain audio element.
        void ctx.resume();
        playing = true;
        tell();
      },
      () => {
        playing = false;
        tell();
      },
    );
  const stopListening = listen(
    "live/everywhere",
    (stream) => {
      el.srcObject = stream;
      node?.disconnect();
      const tap = new AnalyserNode(ctx, { fftSize: 4096, smoothingTimeConstant: 0.76 });
      node = ctx.createMediaStreamSource(stream);
      node.connect(tap);
      live.rate = ctx.sampleRate;
      meter.read = () => tap.getByteFrequencyData(live.spectrum);
      start();
    },
    (l) => {
      link = l;
      tell();
    },
  );
  return {
    start,
    /** Softer on this device only. */
    duck: (down: boolean) => void (el.volume = down ? 0.12 : 1),
    stop() {
      stopListening();
      meter.read = () => {};
      live.spectrum.fill(0);
      el.remove();
      void ctx.close();
    },
  };
}
/** Title and cover on the lock screen and on the media keys of this device. */
export function tellDevice(title: string, artist: string, picture: string | null) {
  if (!("mediaSession" in navigator)) return;
  navigator.mediaSession.metadata = new MediaMetadata({ title, artist, album: "BingBong", artwork: picture ? [{ src: new URL(picture, location.href).href }] : [] });
}
export type Player = ReturnType<typeof playStream>;
