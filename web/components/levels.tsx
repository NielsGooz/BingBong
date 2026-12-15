"use client";
import { useEffect, useRef, useState } from "react";
import { BANDS, EQ_MAX, eqResponse, Needle, PRESETS } from "@/lib/dsp";
import { engine, useEngine, useMay } from "@/lib/engine";
import { bandLevel, live, onFrame } from "@/lib/live";

// A VU scale is linear in voltage: 0 VU sits at 71% of full travel, +3 VU at 100%.
const MARKS = [-20, -10, -7, -5, -3, -2, -1, 0, 1, 2, 3];
const SWEEP = 94;
const angle = (volts: number) => -SWEEP / 2 + SWEEP * Math.min(1.04, volts * 0.708);
const volts = (vu: number) => 10 ** (vu / 20);
const PIVOT = { x: 150, y: 190 };
const polar = (deg: number, r: number) => {
  const a = ((deg - 90) * Math.PI) / 180;
  // Rounded, so server and browser print the same markup.
  return `${(PIVOT.x + r * Math.cos(a)).toFixed(2)} ${(PIVOT.y + r * Math.sin(a)).toFixed(2)}`;
};

function Vu({ side, power }: { side: "left" | "right"; power: boolean }) {
  const hand = useRef<SVGGElement>(null);
  const shade = useRef<SVGGElement>(null);
  const led = useRef<SVGCircleElement>(null);
  useEffect(() => {
    const move = new Needle();
    let hold = 0;
    return onFrame((dt) => {
      const a = angle(move.step(live[side], dt)).toFixed(2);
      hand.current!.style.transform = `rotate(${a}deg)`;
      shade.current!.style.transform = `translate(3px, 5px) rotate(${a}deg)`;
      hold = live.peak > 0.97 ? 0.25 : hold - dt;
      led.current!.style.opacity = hold > 0 ? "1" : "0.16";
    });
  }, [side]);
  return (
    <svg className="vu" viewBox="0 0 300 176" role="img" aria-label={`VU meter, ${side} channel`} data-power={power}>
      <defs>
        <radialGradient id={`lamp-${side}`} cx="50%" cy="104%" r="96%">
          <stop offset="0" stopColor="#fff6d8" />
          <stop offset=".5" stopColor="#f6dfa8" />
          <stop offset="1" stopColor="#b98e4c" />
        </radialGradient>
        <clipPath id={`face-${side}`}>
          <rect width="300" height="176" rx="9" />
        </clipPath>
      </defs>
      <g clipPath={`url(#face-${side})`}>
        <rect width="300" height="176" fill="#4a3f2d" />
        <rect className="vu-lamp" width="300" height="176" fill={`url(#lamp-${side})`} />
        <path d={`M${polar(angle(0), 128)} A128 128 0 0 1 ${polar(angle(volts(0)), 128)}`} className="vu-arc" />
        <path d={`M${polar(angle(volts(0)) + 0.6, 130)} A130 130 0 0 1 ${polar(angle(volts(3)), 130)}`} className="vu-hot" />
        {MARKS.map((m) => {
          const a = angle(volts(m));
          const [x, y] = polar(a, 151).split(" ");
          return (
            <g key={m} className={m > 0 ? "vu-mark hot" : "vu-mark"}>
              <path d={`M${polar(a, 128)} L${polar(a, m % 10 === 0 || m === 3 ? 143 : 138)}`} />
              <text x={x} y={y} transform={`rotate(${a.toFixed(2)} ${x} ${y})`}>
                {Math.abs(m)}
              </text>
            </g>
          );
        })}
        <text x="150" y="118" className="vu-name">
          VU
        </text>
        <text x="20" y="158" className="vu-side">
          {side === "left" ? "L" : "R"}
        </text>
        <circle ref={led} cx="276" cy="153" r="5.5" fill="#f5200c" />
        <g ref={shade} className="vu-hand" opacity=".22">
          <path d={`M${PIVOT.x} ${PIVOT.y} V44`} />
        </g>
        <g ref={hand} className="vu-hand">
          <path d={`M${PIVOT.x} ${PIVOT.y} V42`} />
        </g>
        <path d="M110 176 a40 24 0 0 1 80 0z" fill="#17150f" />
        <path d="M0 0 H300 V30 Q150 62 0 78z" fill="#fff" opacity=".1" />
      </g>
    </svg>
  );
}

export const Meters = ({ power }: { power: boolean }) => (
  <div className="meters">
    <Vu side="left" power={power} />
    <Vu side="right" power={power} />
  </div>
);

const label = (f: number) => (f < 1000 ? `${f}` : `${f / 1000}k`);

/** The response curve over the live spectrum, on the same frequency axis as the faders below it. */
function Scope({ gains }: { gains: number[] }) {
  const ref = useRef<HTMLCanvasElement>(null);
  const eq = useRef(gains);
  useEffect(() => void (eq.current = gains), [gains]);
  useEffect(() => {
    const el = ref.current!;
    const c = el.getContext("2d")!;
    const dpr = Math.min(devicePixelRatio, 2);
    const fit = new ResizeObserver(() => {
      el.width = el.clientWidth * dpr;
      el.height = el.clientHeight * dpr;
    });
    fit.observe(el);
    const shown = [...eq.current];
    const stop = onFrame((dt) => {
      const w = el.width;
      const h = el.height;
      const k = 1 - Math.exp(-dt * 22);
      shown.forEach((g, i) => (shown[i] = g + (eq.current[i] - g) * k));
      c.clearRect(0, 0, w, h);
      const lamp = getComputedStyle(el).color;
      // Fader columns are one octave wide, so the axis runs half an octave past both ends.
      const hz = (x: number) => 31.25 * 2 ** ((x / w) * 10 - 0.5);
      c.fillStyle = lamp;
      const step = 5 * dpr;
      for (let x = 0; x < w; x += step) {
        const v = bandLevel(hz(x), hz(x + step));
        const bar = v ** 1.5 * h * 0.92;
        c.globalAlpha = 0.1 + v * 0.34;
        c.fillRect(x, h - bar, step - 1.5 * dpr, bar);
      }
      c.globalAlpha = 0.25;
      c.fillRect(0, h / 2, w, dpr);
      c.globalAlpha = 1;
      c.strokeStyle = lamp;
      c.lineWidth = 2.25 * dpr;
      c.shadowColor = lamp;
      c.shadowBlur = 9 * dpr;
      c.beginPath();
      for (let x = 0; x <= w; x += 3 * dpr) {
        const y = h / 2 - (eqResponse(shown, hz(x)) / 16) * (h / 2);
        if (x) c.lineTo(x, y);
        else c.moveTo(x, y);
      }
      c.stroke();
      c.shadowBlur = 0;
    });
    return () => {
      stop();
      fit.disconnect();
    };
  }, []);
  return <canvas ref={ref} className="scope" role="img" aria-label="Equaliser curve over the live sound" />;
}

export function Equaliser() {
  const eq = useEngine((s) => s.eq);
  const own = useEngine((s) => s.presets);
  const may = useMay("sound");
  const [name, setName] = useState("");
  const same = (g: number[]) => g.every((v, i) => v === eq[i]);
  const known = [...PRESETS, ...own].some((p) => same(p.gains));
  return (
    <div className="eq">
      <Scope gains={eq} />
      <fieldset className="faders" disabled={!may}>
        {BANDS.map((f, i) => (
          <label key={f} className="fader">
            <output data-flat={eq[i] === 0}>{eq[i] > 0 ? `+${eq[i]}` : eq[i]}</output>
            <input
              type="range"
              min={-EQ_MAX}
              max={EQ_MAX}
              step={1}
              value={eq[i]}
              aria-label={`${label(f)} hertz`}
              aria-valuetext={`${eq[i]} decibel`}
              onChange={(e) => engine.setEq(eq.with(i, e.currentTarget.valueAsNumber))}
              onDoubleClick={() => engine.setEq(eq.with(i, 0))}
            />
            <span>{label(f)}</span>
          </label>
        ))}
      </fieldset>
      <fieldset className="keys" disabled={!may} aria-label="Sound presets">
        {PRESETS.map((p) => (
          <button key={p.name} className="key" aria-pressed={same(p.gains)} onClick={() => engine.setEq(p.gains)}>
            {p.name}
          </button>
        ))}
        {own.map((p) => (
          <span key={p.name} className="key-own">
            <button className="key" aria-pressed={same(p.gains)} onClick={() => engine.setEq(p.gains)}>
              {p.name}
            </button>
            <button className="key-x" aria-label={`Delete preset ${p.name}`} onClick={() => engine.deletePreset(p.name)}>
              ×
            </button>
          </span>
        ))}
        {may && !known && (
          <form
            className="save"
            onSubmit={(e) => {
              e.preventDefault();
              if (!name.trim()) return;
              engine.savePreset(name.trim());
              setName("");
            }}
          >
            <input value={name} maxLength={16} onChange={(e) => setName(e.target.value)} placeholder="Name this sound" aria-label="Preset name" />
            <button className="key" disabled={!name.trim()}>
              Save
            </button>
          </form>
        )}
      </fieldset>
    </div>
  );
}
