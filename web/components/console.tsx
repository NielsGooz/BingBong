"use client";
import { PauseIcon, PlayIcon } from "lucide-react";
import { useEffect, useState } from "react";
import { flushSync } from "react-dom";
import { Announce, Talk, Volume } from "./desk";
import { Equaliser, Meters } from "./levels";
import { Stations } from "./stations";
import { Tuner } from "./tuner";
import { Week } from "./week";
import { engine, useEngine } from "@/lib/engine";

const TABS = [
  ["sound", "Sound"],
  ["say", "Announce"],
  ["week", "Week"],
] as const;

export function Console() {
  const power = useEngine((s) => s.power);
  const paused = useEngine((s) => s.paused);
  const talk = useEngine((s) => s.talk);
  const lamp = useEngine((s) => s.stations.find((x) => x.id === s.stationId)?.color ?? "#ffb85c");
  const [tab, setTab] = useState<(typeof TABS)[number][0]>("sound");
  const [stations, setStations] = useState(false);
  // On the root, so dialogs outside the rack get the colour too.
  const onAir = talk === "recording" || talk === "sending";
  const light = onAir ? "#ff4a36" : power ? lamp : "#ffb85c";
  useEffect(() => document.documentElement.style.setProperty("--lamp", light), [light]);
  const go = (t: typeof tab) => {
    if (!document.startViewTransition) return setTab(t);
    document.startViewTransition(() => flushSync(() => setTab(t)));
  };
  return (
    <main className="rack" data-power={power} data-talk={talk} data-tab={tab}>
      <header className="top">
        <span className="badge">BingBong</span>
        <span className="zone">Everywhere</span>
        <span className="preview">
          Preview<span>, this device only</span>
        </span>
        <button className="key pause" aria-pressed={paused} onClick={() => engine.setPaused(!paused)}>
          {paused ? <PlayIcon aria-hidden /> : <PauseIcon aria-hidden />}
          <span>{paused ? "Resume" : "Pause"}</span>
        </button>
        <button className="power" aria-pressed={power} onClick={() => engine.power()}>
          <i aria-hidden />
          {power ? "Listening" : "Switch on"}
        </button>
      </header>
      <Tuner onStations={() => setStations(true)} />
      <nav className="tabs" aria-label="Panels">
        {TABS.map(([id, name]) => (
          <button key={id} aria-pressed={tab === id} onClick={() => go(id)}>
            {name}
          </button>
        ))}
      </nav>
      <div className="levels" data-panel="sound">
        <Meters power={power} />
        <Equaliser />
      </div>
      <Talk />
      <div className="out" data-panel="sound">
        <Volume />
      </div>
      <div className="say" data-panel="say">
        <Announce />
      </div>
      <div className="plan" data-panel="week">
        <Week />
      </div>
      {stations && <Stations close={() => setStations(false)} />}
    </main>
  );
}
