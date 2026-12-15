"use client";
import { useEffect, useRef, useState } from "react";
import { Backdrop } from "./backdrop";
import { Meters } from "./levels";
import { follow, type EngineState } from "@/lib/hub";
import { playStream, type Player } from "@/lib/player";
import type { Link } from "@/lib/whep";

/** The page that drives the real speaker. Plays the shared stream and shows the engine's own meters. */
export function Speaker() {
  const player = useRef<Player>(null);
  const [sound, setSound] = useState<{ link: Link; playing: boolean }>({ link: "connecting", playing: false });
  const [engine, setEngine] = useState<EngineState | null>(null);
  const { link, playing } = sound;

  useEffect(() => {
    const p = (player.current = playStream((link, playing) => setSound({ link, playing })));
    const stopFollowing = follow({ state: setEngine });
    return () => {
      p.stop();
      stopFollowing();
    };
  }, []);

  const on = playing && link === "on" && engine?.signal === "on" && !engine.paused;
  const blocked = link === "on" && !playing;
  const [title, detail] =
    link !== "on" ? ["No connection", "Trying again by itself."]
    : blocked ? ["Ready", "This browser waits for a click before it plays sound."]
    : !engine ? ["Playing", "The control server does not answer. The sound goes on."]
    : engine.paused ? ["Paused", "Someone paused the music for everyone."]
    : engine.signal === "off" ? ["Silence", "Nothing is planned or chosen for this moment. Leave this page open."]
    : engine.signal === "connecting" ? ["Tuning in", "The station is connecting."]
    : engine.signal === "lost" ? ["No signal", "The station sends no sound. The engine keeps trying."]
    : ["On air", "This page is the speaker. Leave it open."];

  return (
    <main className="speaker" data-link={link} data-playing={playing}>
      <Backdrop lit={on} />
      <header>
        <span className="badge">BingBong</span>
        <span className="zone">Speaker, Everywhere</span>
      </header>
      <div className="speaker-text" aria-live="polite">
        <h1>{title}</h1>
        <p>{detail}</p>
        {blocked && (
          <button className="key" onClick={() => player.current?.start()}>
            Start speaker
          </button>
        )}
      </div>
      <Meters power={on} />
    </main>
  );
}
