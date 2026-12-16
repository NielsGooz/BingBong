"use client";
import { HeadphonesIcon, PauseIcon, PlayIcon, UserIcon } from "lucide-react";
import { useEffect, useState } from "react";
import { flushSync } from "react-dom";
import { Account, Activity, Setup, SignIn, Users } from "./account";
import { Announce, Talk, Volume } from "./desk";
import { Equaliser, Meters } from "./levels";
import { Library } from "./library";
import { Pads } from "./pads";
import { Stations } from "./stations";
import { Tuner } from "./tuner";
import { Week } from "./week";
import { connect, engine, readSession, useEngine, useMay } from "@/lib/engine";

const TABS = [
  ["sound", "Sound"],
  ["effects", "Effects"],
  ["say", "Announce"],
  ["week", "Week"],
] as const;
type Panel = "stations" | "library" | "signin" | "account" | "users" | "activity";

export function Console() {
  const setup = useEngine((s) => s.setup);
  useEffect(() => {
    void readSession();
    return connect();
  }, []);
  return setup ? <Setup /> : <Desk />;
}

function Desk() {
  const sounding = useEngine((s) => s.engine?.signal === "on" && !s.paused);
  const paused = useEngine((s) => s.paused);
  const listening = useEngine((s) => s.listening);
  const waiting = useEngine((s) => s.listening && s.link === "on" && !s.playing);
  const me = useEngine((s) => s.me);
  const music = useMay("music");
  const talk = useEngine((s) => s.talk);
  const lamp = useEngine((s) => s.stations.find((x) => x.id === s.stationId)?.color ?? "#ffb85c");
  const effects = useMay("effects");
  const library = useMay("library");
  const pads = effects || library;
  const [picked, setTab] = useState<(typeof TABS)[number][0]>("sound");
  const tab = picked === "effects" && !pads ? "sound" : picked;
  const [panel, setPanel] = useState<Panel | null>(null);
  const close = () => setPanel(null);
  // On the root, so dialogs outside the rack get the colour too.
  const onAir = useEngine((s) => talk === "recording" || talk === "sending" || !!s.engine?.talker);
  const light = onAir ? "#ff4a36" : sounding ? lamp : "#ffb85c";
  useEffect(() => document.documentElement.style.setProperty("--lamp", light), [light]);
  const go = (t: typeof tab) => {
    if (!document.startViewTransition) return setTab(t);
    document.startViewTransition(() => flushSync(() => setTab(t)));
  };
  return (
    <main className="rack" data-power={sounding} data-talk={talk} data-tab={tab}>
      <header className="top">
        <span className="badge">BingBong</span>
        <span className="zone">Everywhere</span>
        <button className="key pause" aria-pressed={paused} disabled={!music} onClick={() => engine.setPaused(!paused)}>
          {paused ? <PlayIcon aria-hidden /> : <PauseIcon aria-hidden />}
          <span>{paused ? "Resume" : "Pause"}</span>
        </button>
        <button className="power" aria-pressed={listening} onClick={engine.listen}>
          <HeadphonesIcon aria-hidden />
          <span>{waiting ? "Start sound" : listening ? "Listening" : "Listen here"}</span>
        </button>
        <button className={me ? "key who" : "key who primary"} onClick={() => setPanel(me ? "account" : "signin")}>
          <UserIcon aria-hidden />
          <span>{me?.name ?? "Sign in"}</span>
        </button>
      </header>
      <Tuner onStations={() => setPanel("stations")} />
      <nav className="tabs" aria-label="Panels">
        {TABS.filter(([id]) => id !== "effects" || pads).map(([id, name]) => (
          <button key={id} aria-pressed={tab === id} onClick={() => go(id)}>
            {name}
          </button>
        ))}
      </nav>
      <div className="levels" data-panel="sound">
        <Meters power={sounding} />
        <Equaliser />
      </div>
      <Talk />
      <div className="out" data-panel="sound">
        <Volume />
      </div>
      {pads && <Pads onEdit={() => setPanel("library")} />}
      <div className="say" data-panel="say">
        <Announce />
      </div>
      <div className="plan" data-panel="week">
        <Week />
      </div>
      {panel === "stations" && <Stations close={close} />}
      {panel === "library" && <Library close={close} />}
      {panel === "signin" && <SignIn close={close} />}
      {panel === "account" && <Account close={close} go={setPanel} />}
      {panel === "users" && <Users close={close} />}
      {panel === "activity" && <Activity close={close} />}
    </main>
  );
}
