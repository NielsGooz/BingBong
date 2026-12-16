"use client";
import { useEffect, useRef, useState, type CSSProperties, type PointerEvent } from "react";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { engine, useEngine, useMay, type Talk as TalkState } from "@/lib/engine";
import { intercom } from "@/lib/intercom";
import { live, onFrame } from "@/lib/live";

const TALK: Record<TalkState, [string, string]> = {
  idle: ["Hold to talk", "everyone hears you"],
  asking: ["Allow the mic", "your browser is asking"],
  recording: ["Speak now", "let go when you are done"],
  sending: ["Busy", "your message is playing"],
};

const typing = (t: EventTarget | null) =>
  t instanceof HTMLElement && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT|BUTTON)$/.test(t.tagName) || !!t.closest("[role=dialog],[role=slider],[role=listbox]"));

export function Talk() {
  const talk = useEngine((s) => s.talk);
  const may = useMay("intercom");
  const me = useEngine((s) => s.me?.name);
  const talker = useEngine((s) => s.engine?.talker);
  const other = talker && talker !== `${me} is talking` ? talker : null;
  const off = talk === "idle" && (!may || !!other);
  const [big, small] = !off ? TALK[talk] : other ? ["Busy", other] : ["Intercom", me ? "your account may not talk" : "needs an account"];
  const notice = useEngine((s) => s.notice);
  const ref = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    const own = (e: KeyboardEvent) => e.code === "Space" && (e.target === ref.current || !typing(e.target));
    const down = (e: KeyboardEvent) => {
      if (!own(e)) return;
      e.preventDefault();
      if (!e.repeat) void intercom.press();
    };
    const up = (e: KeyboardEvent) => e.code === "Space" && intercom.release();
    // Losing focus while holding must never leave the channel open.
    const drop = () => intercom.release();
    addEventListener("keydown", down);
    addEventListener("keyup", up);
    addEventListener("blur", drop);
    let level = 0;
    const stop = onFrame((dt) => {
      level += (live.mic - level) * Math.min(1, dt * (live.mic > level ? 40 : 7));
      ref.current?.style.setProperty("--level", level.toFixed(3));
    });
    return () => {
      removeEventListener("keydown", down);
      removeEventListener("keyup", up);
      removeEventListener("blur", drop);
      stop();
    };
  }, []);

  return (
    <div className="talk" data-talk={off ? "off" : talk}>
      <button
        ref={ref}
        aria-disabled={off || talk === "sending"}
        onPointerDown={(e: PointerEvent<HTMLButtonElement>) => {
          if (e.button) return;
          e.currentTarget.setPointerCapture(e.pointerId);
          navigator.vibrate?.(12);
          void intercom.press();
        }}
        onPointerUp={intercom.release}
        onPointerCancel={intercom.release}
        onContextMenu={(e) => e.preventDefault()}
      >
        <span className="dome" aria-hidden />
        <span className="talk-text">
          <b>{big}</b>
          <small>{small}</small>
        </span>
      </button>
      {notice && (
        <p role="status" className="notice">
          {notice}{" "}
          <button className="link" onClick={engine.dismiss}>
            Close
          </button>
        </p>
      )}
    </div>
  );
}

export function Volume() {
  const volume = useEngine((s) => s.volume);
  const may = useMay("volume");
  const from = useRef<{ y: number; x: number; v: number } | null>(null);
  const put = (v: number) => may && engine.setVolume(Math.round(Math.min(1, Math.max(0, v)) * 100) / 100);
  return (
    <div className="volume">
      <div
        className="knob"
        role="slider"
        tabIndex={0}
        aria-label="Volume"
        aria-disabled={!may}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={Math.round(volume * 100)}
        style={{ "--v": volume } as CSSProperties}
        onPointerDown={(e) => {
          e.currentTarget.setPointerCapture(e.pointerId);
          from.current = { y: e.clientY, x: e.clientX, v: volume };
        }}
        onPointerMove={(e) => from.current && put(from.current.v + (from.current.y - e.clientY + e.clientX - from.current.x) / 220)}
        onPointerUp={() => (from.current = null)}
        onPointerCancel={() => (from.current = null)}
        onKeyDown={(e) => {
          const step = { ArrowUp: 0.02, ArrowRight: 0.02, ArrowDown: -0.02, ArrowLeft: -0.02, PageUp: 0.1, PageDown: -0.1 }[e.key];
          if (step) put(volume + step);
          else if (e.key === "Home") put(0);
          else if (e.key === "End") put(1);
          else return;
          e.preventDefault();
        }}
      >
        <i className="ring" />
        <i className="cap" />
      </div>
      <div>
        <h2>Volume</h2>
        <output>{Math.round(volume * 100)}</output>
      </div>
    </div>
  );
}

const PLACES = [
  [0, "Office lobby"],
  [25, "Supermarket"],
  [50, "School PA"],
  [75, "Football ground"],
  [100, "Train station in a storm"],
] as const;

const QUICK = [
  { nl: "De lunch staat klaar.", en: "Lunch is ready." },
  { nl: "De vergadering begint over vijf minuten.", en: "The meeting starts in five minutes." },
  { nl: "Er staat een bezoeker bij de receptie.", en: "There is a visitor at reception." },
];
const VOICES = { noor: "Noor, Dutch", daan: "Daan, Dutch", heart: "Heart, English", michael: "Michael, English" };

export function Announce() {
  const shittiness = useEngine((s) => s.shittiness);
  const waiting = useEngine((s) => s.announcements);
  const may = useMay("announce");
  const me = useEngine((s) => !!s.me);
  const [text, setText] = useState("");
  const [voice, setVoice] = useState<keyof typeof VOICES>("noor");
  const [busy, setBusy] = useState(false);
  const lang = VOICES[voice].endsWith("Dutch") ? "nl" : "en";
  const say = async (what: string) => {
    setBusy(true);
    const done = await engine.announce(what, voice);
    setBusy(false);
    return done;
  };
  const place = PLACES.reduce((a, b) => (Math.abs(b[0] - shittiness) < Math.abs(a[0] - shittiness) ? b : a));
  const rough = (shittiness / 100) ** 1.5;
  return (
    <div className="announce">
      <p>
        {may ? "A voice reads your text to everyone, after the chime." : me ? "Your account may not make announcements." : "Only people with an account make announcements."}
      </p>
      <svg width="0" height="0" aria-hidden className="absolute">
        <filter id="rough" x="-5%" y="-30%" width="110%" height="160%">
          <feTurbulence type="fractalNoise" baseFrequency={`${(0.015 + rough * 0.03).toFixed(3)} ${(0.12 + rough * 0.5).toFixed(3)}`} numOctaves="2" seed={shittiness} />
          <feDisplacementMap in="SourceGraphic" scale={(rough * 9).toFixed(2)} xChannelSelector="R" yChannelSelector="G" />
        </filter>
      </svg>
      <div className="shit">
        <label htmlFor="shittiness">Shittiness</label>
        <output>{shittiness}</output>
        <input id="shittiness" type="range" min={0} max={100} value={shittiness} aria-valuetext={`${shittiness}, ${place[1]}`} onChange={(e) => engine.setShittiness(e.currentTarget.valueAsNumber)} />
        <strong style={{ filter: shittiness ? "url(#rough)" : undefined }}>{place[1]}</strong>
      </div>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          if (text.trim() && !busy) void say(text.trim()).then((done) => done && setText(""));
        }}
      >
        <textarea
          value={text}
          maxLength={300}
          disabled={!may || busy}
          rows={2}
          aria-label="Announcement"
          placeholder={lang === "nl" ? "Typ een omroepbericht" : "Type an announcement"}
          onChange={(e) => setText(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Enter" && !e.shiftKey) {
              e.preventDefault();
              e.currentTarget.form!.requestSubmit();
            }
          }}
        />
        <div className="send">
          <Select items={VOICES} value={voice} disabled={!may} onValueChange={(v) => v && setVoice(v as keyof typeof VOICES)}>
            <SelectTrigger aria-label="Voice">
              <SelectValue />
            </SelectTrigger>
            <SelectContent alignItemWithTrigger={false}>
              {Object.entries(VOICES).map(([k, v]) => (
                <SelectItem key={k} value={k}>
                  {v}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <button className="key primary" disabled={!may || busy || !text.trim()}>
            {busy ? "One moment" : "Announce"}
          </button>
        </div>
      </form>
      <div className="quick" role="group" aria-label="Quick phrases">
        {QUICK.map((q) => (
          <button key={q.en} disabled={!may || busy} onClick={() => void say(q[lang])}>
            {q[lang]}
          </button>
        ))}
      </div>
      {waiting.length > 0 && (
        <ol className="queue" aria-label="Announcements">
          {waiting.map((q) => (
            <li key={q.id}>
              <span>{q.text}</span>
              {may && (
                <button aria-label={`Stop: ${q.text}`} onClick={() => void engine.stopAnnouncement(q.id)}>
                  ×
                </button>
              )}
            </li>
          ))}
        </ol>
      )}
    </div>
  );
}
