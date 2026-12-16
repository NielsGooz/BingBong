"use client";
import { useEffect, useRef, useState, type CSSProperties, type PointerEvent } from "react";
import { Artwork, logoOf } from "./artwork";
import { createGlass } from "@/lib/glass";
import { engine, planText, playingNow, useEngine, useMay } from "@/lib/engine";
import { onFrame } from "@/lib/live";
import { tellDevice } from "@/lib/player";
import { amsterdam, DAYS, hhmm } from "@/lib/schedule";
import { PLAYLIST } from "@/lib/stations";

const rgb = (hex: string) => [1, 3, 5].map((i) => (parseInt(hex.slice(i, i + 2), 16) / 255) ** 1.6) as [number, number, number];

export function Tuner({ onStations }: { onStations: () => void }) {
  const s = useEngine((x) => x);
  const { stations, stationId, paused, planOn } = s;
  const talker = s.engine?.talker;
  const talk = s.talk === "idle" && talker ? "sending" : s.talk;
  const signal = s.engine?.signal ?? "off";
  const power = signal === "on" && !paused;
  const music = useMay("music");
  const mayPlan = useMay("plan");
  const index = stations.findIndex((x) => x.id === stationId);
  const station = stations[index];
  const canvas = useRef<HTMLCanvasElement>(null);
  const glass = useRef<HTMLDivElement>(null);
  const needle = useRef<HTMLDivElement>(null);
  const strip = useRef<HTMLDivElement>(null);
  const drag = useRef<number | null>(null);
  const target = useRef({ x: 0.5, lamp: rgb("#ffb85c"), power: 0, onair: 0 });
  const [now, setNow] = useState<Date | null>(null);

  useEffect(() => {
    const t = setInterval(() => setNow(new Date()), 1000);
    return () => clearInterval(t);
  }, []);

  const n = stations.length;
  useEffect(() => {
    target.current = {
      x: index < 0 ? 0.5 : (index + 0.5) / n,
      lamp: rgb(station?.color ?? "#ffb85c"),
      power: power ? 1 : signal === "connecting" ? 0.35 : 0.62,
      onair: talk === "recording" || talk === "sending" ? 1 : 0,
    };
  }, [index, n, station, power, signal, talk]);

  useEffect(() => {
    const gl = createGlass(canvas.current!);
    const calm = matchMedia("(prefers-reduced-motion: reduce)").matches;
    let x = 0.5;
    let v = 0;
    let lit = 0;
    let onair = 0;
    const lamp = [...target.current.lamp] as [number, number, number];
    const stop = onFrame((dt, now) => {
      const t = target.current;
      const goal = drag.current ?? t.x;
      const h = Math.min(dt, 0.033);
      // A weighted needle: it glides and settles a little past the mark.
      v += ((goal - x) * (drag.current === null ? 120 : 900) - v * (drag.current === null ? 15 : 60)) * h;
      x = calm ? goal : x + v * h;
      const ease = 1 - Math.exp(-h * 4);
      lit += (t.power - lit) * ease;
      onair += (t.onair - onair) * ease * 1.6;
      for (let i = 0; i < 3; i++) lamp[i] += (t.lamp[i] - lamp[i]) * ease;
      const el = glass.current!;
      needle.current!.style.transform = `translateX(${x * el.clientWidth}px)`;
      // On a phone the strip scrolls under a fixed needle, so the light stays in the middle.
      const row = strip.current!;
      const mobile = row.scrollWidth > row.clientWidth + 4;
      const mark = mobile ? 0.5 : x;
      for (const b of row.children as HTMLCollectionOf<HTMLElement>) {
        const c = (b.offsetLeft + b.offsetWidth / 2 - row.scrollLeft) / el.clientWidth;
        b.style.setProperty("--near", Math.max(0, 1 - (Math.abs(c - mark) * el.clientWidth) / (b.offsetWidth * 1.25)).toFixed(3));
      }
      gl?.draw({ time: calm ? 0 : now / 1000, power: lit, needle: mark, onair, lamp });
    });
    return () => {
      stop();
      gl?.destroy();
    };
  }, []);

  // Phone: bring the playing station under the needle.
  useEffect(() => {
    const el = strip.current!;
    const b = el.children[index] as HTMLElement | undefined;
    if (b && el.scrollWidth > el.clientWidth + 4) el.scrollTo({ left: b.offsetLeft + b.offsetWidth / 2 - el.clientWidth / 2, behavior: "smooth" });
  }, [index, n]);

  const at = (e: PointerEvent) => {
    const r = glass.current!.getBoundingClientRect();
    return Math.min(1, Math.max(0, (e.clientX - r.left) / r.width));
  };
  const end = (e: PointerEvent) => {
    if (drag.current === null) return;
    const i = Math.min(n - 1, Math.floor(at(e) * n));
    drag.current = null;
    if (stations[i] && (stations[i].id !== stationId || paused)) void engine.tune(stations[i].id);
  };

  const clock = now && amsterdam(now);
  const plan = now && planText(s, now);
  const inPlan = plan && typeof plan !== "string";
  const status =
    talk === "recording" ? "Everyone hears you, right after the chime."
    : talk === "sending" ? (talker && talker !== `${s.me?.name} is talking` ? `${talker}.` : "The music comes back by itself.")
    : !s.online ? "Connecting to the radio…"
    : !s.engine ? "The sound engine does not answer. Trying again."
    : s.listening && s.link === "lost" ? "This device lost the sound. Trying again."
    : paused ? "Paused for everyone."
    : !station ? (planOn ? "The week plan is on and has nothing for this moment." : music ? "Nothing plays. Choose a station on the dial." : "Nothing plays. No station is chosen.")
    : signal === "connecting" ? "Tuning in…"
    : signal === "lost" ? "No signal. Trying again every few seconds."
    : null;

  const track = talk === "idle" ? playingNow(s) : null;
  const logo = logoOf(station);
  const picture = talk === "idle" ? (track?.cover ?? logo) : null;
  const headline = talk === "recording" ? "You're on" : talk === "sending" ? "Attention please" : (track?.title ?? station?.name ?? (s.online ? "Silence" : "BingBong"));
  const name = station?.name ?? "BingBong";
  useEffect(() => {
    if (s.listening) tellDevice(track?.title ?? name, track ? [track.artist, name].filter(Boolean).join(", ") : "BingBong", picture);
  }, [s.listening, track, name, picture]);

  const silent = mayPlan && planOn && !station && !paused && talk === "idle";

  return (
    <section className="tuner" aria-label="Tuner" data-power={power} data-talk={talk}>
      <div className="glass" ref={glass}>
        <canvas ref={canvas} aria-hidden />
        <div className="readout" aria-live="polite" data-track={!!track} data-picture={!!picture}>
          <Artwork src={picture} logo={!track?.cover} />
          <div className="words" style={{ "--length": Math.max(headline.length, 5) } as CSSProperties}>
            {track && (
              <span className="station">
                {track.cover && <Artwork src={logo} logo />}
                {name}
              </span>
            )}
            <h1 key={headline}>{headline}</h1>
            {track?.artist && <span className="artist">{track.artist}</span>}
          </div>
          <p>
            {status ?? ""}
            {!status && inPlan && plan.cur && `On plan until ${hhmm(plan.cur.end)}.`}
            {!status && typeof plan === "string" && plan}
            {inPlan && plan.next && talk === "idle" && (
              <span>
                {" "}
                Next: {plan.nextName}, {plan.next.day === plan.day ? "" : `${DAYS[plan.next.day]} `}at {hhmm(plan.next.start)}.
              </span>
            )}
            {track && music && station?.url === PLAYLIST && (
              <button className="link next-song" onClick={() => engine.skip()}>
                Next song
              </button>
            )}
            {silent && (
              <button className="link" onClick={() => engine.setPlanOn(false)}>
                Switch the plan off
              </button>
            )}
          </p>
        </div>
        <div className="clock">
          <time>{clock ? clock.time : "--:--"}</time>
          <span data-lit={talk === "recording" || talk === "sending"} className="onair">
            On air
          </span>
        </div>

        <div
          className="dial"
          onPointerDown={(e) => {
            if (e.pointerType === "touch" || e.button) return;
            // A locked needle: a click only explains why.
            if (planOn || !music) return void engine.tune("");
            e.currentTarget.setPointerCapture(e.pointerId);
            drag.current = at(e);
          }}
          onPointerMove={(e) => drag.current !== null && (drag.current = at(e))}
          onPointerUp={end}
          onPointerCancel={() => (drag.current = null)}
        >
          <div className="strip" ref={strip}>
            {stations.map((x) => (
              <button
                key={x.id}
                style={{ "--c": x.color } as CSSProperties}
                aria-pressed={x.id === stationId}
                // Pointer taps on the dial are handled by the needle. This is for touch and keyboard.
                onClick={(e) => (e.detail === 0 || matchMedia("(pointer: coarse)").matches) && engine.tune(x.id)}
              >
                {x.name}
              </button>
            ))}
          </div>
        </div>
        <div className="needle" ref={needle} aria-hidden />
      </div>
      {mayPlan && (
        <button className="link stations-link" onClick={onStations}>
          Edit stations
        </button>
      )}
    </section>
  );
}
