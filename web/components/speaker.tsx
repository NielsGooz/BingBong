"use client";
import { useEffect, useRef, useState, type CSSProperties } from "react";
import { Artwork, logoOf } from "./artwork";
import { Backdrop } from "./backdrop";
import { Meters } from "./levels";
import { playingNow } from "@/lib/engine";
import { follow, type EngineState, type RadioView, type Track } from "@/lib/hub";
import { playStream, tellDevice, type Player } from "@/lib/player";
import type { Link } from "@/lib/whep";

/** The page that drives the real speaker. Plays the shared stream and shows the engine's own meters. */
export function Speaker() {
  const player = useRef<Player>(null);
  const [sound, setSound] = useState<{ link: Link; playing: boolean }>({ link: "connecting", playing: false });
  const [engine, setEngine] = useState<EngineState | null>(null);
  const [view, setView] = useState<RadioView | null>(null);
  const [heard, setTrack] = useState<Track | null>(null);
  const { link, playing } = sound;

  useEffect(() => {
    const p = (player.current = playStream((link, playing) => setSound({ link, playing })));
    const stopFollowing = follow({ state: setEngine, radio: setView, track: setTrack });
    return () => {
      p.stop();
      stopFollowing();
    };
  }, []);

  const on = playing && link === "on" && engine?.signal === "on" && !engine.paused;
  const blocked = link === "on" && !playing;
  const station = view?.radio.stations.find((x) => x.id === view.stationId);
  const track = on && !engine.talker ? playingNow({ engine, track: heard, stationId: view?.stationId ?? null }) : null;
  const logo = on ? logoOf(station) : null;
  const picture = track?.cover ?? logo;
  const name = station?.name ?? "BingBong";
  useEffect(() => tellDevice(track?.title ?? name, track ? [track.artist, name].filter(Boolean).join(", ") : "BingBong", picture), [track, name, picture]);
  const [title, detail] =
    link !== "on" ? ["No connection", "Trying again by itself."]
    : blocked ? ["Ready", "This browser waits for a click before it plays sound."]
    : !engine ? ["Playing", "The control server does not answer. The sound goes on."]
    : engine.talker ? ["Attention please", `${engine.talker} is talking.`]
    : engine.paused ? ["Paused", "Someone paused the music for everyone."]
    : engine.signal === "off" ? ["Silence", "Nothing is planned or chosen for this moment. Leave this page open."]
    : engine.signal === "connecting" ? ["Tuning in", "The station is connecting."]
    : engine.signal === "lost" ? ["No signal", "The station sends no sound. The engine keeps trying."]
    : track ? [track.title, "This page is the speaker. Leave it open."]
    : ["On air", "This page is the speaker. Leave it open."];

  return (
    <main className="speaker" data-link={link} data-playing={playing}>
      <Backdrop lit={on} />
      <header>
        <span className="badge">BingBong</span>
        <span className="zone">Speaker, Everywhere</span>
      </header>
      <div className="speaker-text" aria-live="polite" data-picture={!!picture}>
        <Artwork src={picture} logo={!track?.cover} />
        <div className="words" style={{ "--length": Math.max(title.length, 5) } as CSSProperties}>
          {on && station && (
            <span className="station">
              {track?.cover && <Artwork src={logo} logo />}
              {name}
            </span>
          )}
          <h1 key={title}>{title}</h1>
          {track?.artist && <span className="artist">{track.artist}</span>}
        </div>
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
