"use client";
import { useEffect, useRef, useState } from "react";
import { Meters } from "./levels";
import { createGlass } from "@/lib/glass";
import { follow, type EngineState } from "@/lib/hub";
import { live, meter, onFrame } from "@/lib/live";
import { listen, type Link } from "@/lib/whep";

const AMBER: [number, number, number] = [1, 0.59, 0.19];

/** The page that drives the real speaker. Plays the shared stream and shows the engine's own meters. */
export function Speaker() {
  const audio = useRef<HTMLAudioElement>(null);
  const canvas = useRef<HTMLCanvasElement>(null);
  const tap = useRef<AnalyserNode | null>(null);
  const [link, setLink] = useState<Link>("connecting");
  const [engine, setEngine] = useState<EngineState | null>(null);
  const [playing, setPlaying] = useState(false);
  const lit = useRef(0);

  const start = () => {
    const el = audio.current!;
    void el.play().then(
      () => {
        // Only for the picture. The sound itself goes through the plain audio element.
        void (tap.current?.context as AudioContext | undefined)?.resume();
        setPlaying(true);
      },
      () => setPlaying(false),
    );
  };

  useEffect(() => {
    const ctx = new AudioContext();
    let node: MediaStreamAudioSourceNode | null = null;
    const stopListening = listen(
      "live/everywhere",
      (stream) => {
        audio.current!.srcObject = stream;
        node?.disconnect();
        const analyser = ctx.createAnalyser();
        analyser.fftSize = 4096;
        analyser.smoothingTimeConstant = 0.72;
        node = ctx.createMediaStreamSource(stream);
        node.connect(analyser);
        tap.current = analyser;
        start();
      },
      setLink,
    );
    const stopFollowing = follow({
      state: (s) => {
        setEngine(s);
        if (!s) live.left = live.right = live.peak = 0;
      },
      meters: (left, right, peak) => {
        // Mean of the rectified signal, scaled so a sine reads its RMS. 0 VU = -9 dBFS.
        live.left = (left * 1.1107) / 0.355;
        live.right = (right * 1.1107) / 0.355;
        live.peak = peak;
      },
    });
    meter.read = () => {
      if (tap.current) tap.current.getByteFrequencyData(live.spectrum);
      live.rate = ctx.sampleRate;
    };
    return () => {
      stopListening();
      stopFollowing();
      meter.read = () => {};
      void ctx.close();
    };
  }, []);

  const on = playing && link === "on" && !!engine && !engine.paused;
  useEffect(() => void (lit.current = on ? 1 : 0.4), [on]);
  useEffect(() => {
    const gl = createGlass(canvas.current!);
    const calm = matchMedia("(prefers-reduced-motion: reduce)").matches;
    let power = 0;
    const stop = onFrame((dt, now) => {
      power += (lit.current - power) * (1 - Math.exp(-dt * 4));
      gl?.draw({ time: calm ? 0 : now / 1000, power, needle: 0.5, onair: 0, lamp: AMBER });
    });
    return () => {
      stop();
      gl?.destroy();
    };
  }, []);

  const blocked = link === "on" && !playing;
  const [title, detail] =
    link !== "on" ? ["No connection", "Trying again by itself."]
    : blocked ? ["Ready", "This browser waits for a click before it plays sound."]
    : !engine ? ["Playing", "The control server does not answer. The sound goes on."]
    : engine.paused ? ["Paused", "Someone paused the music for everyone."]
    : !engine.sounding ? ["Silence", "The engine runs, but its source gives no sound."]
    : ["On air", "This page is the speaker. Leave it open."];

  return (
    <main className="speaker" data-link={link} data-playing={playing}>
      <audio ref={audio} />
      <canvas ref={canvas} aria-hidden />
      <header>
        <span className="badge">BingBong</span>
        <span className="zone">Speaker, Everywhere</span>
      </header>
      <div className="speaker-text" aria-live="polite">
        <h1>{title}</h1>
        <p>{detail}</p>
        {blocked && (
          <button className="key" onClick={start}>
            Start speaker
          </button>
        )}
      </div>
      <Meters power={on} />
    </main>
  );
}
