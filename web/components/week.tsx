"use client";
import { BellIcon } from "lucide-react";
import { useEffect, useRef, useState, type CSSProperties, type FormEvent, type PointerEvent } from "react";
import { Alarms } from "./alarms";
import { DayPicker } from "./days";
import { Dialog, DialogContent, DialogDescription, DialogTitle } from "@/components/ui/dialog";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Switch } from "@/components/ui/switch";
import { engine, useEngine, useMay } from "@/lib/engine";
import { amsterdam, clash, copyDay, DAY_END, DAYS, hhmm, parseTime, STEP, type Slot } from "@/lib/schedule";

type Edit = { slot: Slot; isNew: boolean };
type Drag = { mode: "new" | "move" | "start" | "end"; grab: number; origin: Slot; slot: Slot; moved: boolean };
const snap = (m: number) => Math.round(m / STEP) * STEP;
const limit = (v: number, a: number, b: number) => Math.min(b, Math.max(a, v));

export function Week() {
  const { slots, stations, planOn, alarms, library } = useEngine((s) => s);
  const may = useMay("plan");
  const [bell, setBell] = useState<{ id: string | null } | null>(null);
  const grid = useRef<HTMLDivElement>(null);
  const scroller = useRef<HTMLDivElement>(null);
  const [drag, setDrag] = useState<Drag | null>(null);
  const [edit, setEdit] = useState<Edit | null>(null);
  const [copy, setCopy] = useState<number | null>(null);
  const [now, setNow] = useState<{ day: number; minute: number } | null>(null);
  const station = (id: string) => stations.find((s) => s.id === id);

  useEffect(() => {
    const read = () => setNow(amsterdam(new Date()));
    const first = setTimeout(read);
    const t = setInterval(read, 20_000);
    // Narrow screens open at the start of the working day, the first time the panel is visible.
    const size = new ResizeObserver(() => {
      if (!grid.current!.clientWidth) return;
      scroller.current!.scrollLeft = grid.current!.clientWidth * (7.5 / 24);
      size.disconnect();
    });
    size.observe(scroller.current!);
    return () => {
      size.disconnect();
      clearTimeout(first);
      clearInterval(t);
    };
  }, []);

  const spot = (e: PointerEvent) => {
    const r = grid.current!.getBoundingClientRect();
    return {
      day: limit(Math.floor(((e.clientY - r.top) / r.height) * 7), 0, 6),
      minute: limit(((e.clientX - r.left) / r.width) * DAY_END, 0, DAY_END),
    };
  };
  const down = (e: PointerEvent) => {
    if (!may || e.pointerType === "touch" || e.button || !stations.length) return;
    const p = spot(e);
    const el = e.target as HTMLElement;
    const hit = slots.find((s) => s.id === el.closest<HTMLElement>("[data-slot-id]")?.dataset.slotId);
    e.currentTarget.setPointerCapture(e.pointerId);
    const start = Math.min(Math.floor(p.minute / STEP) * STEP, DAY_END - STEP);
    const origin = hit ?? { id: crypto.randomUUID(), day: p.day, start, end: start + STEP, stationId: stations[0].id };
    const mode = hit ? ((el.dataset.edge as "start" | "end") ?? "move") : "new";
    setDrag({ mode, grab: hit ? p.minute - hit.start : start, origin, slot: origin, moved: false });
  };
  const move = (e: PointerEvent) => {
    if (!drag) return;
    const p = spot(e);
    const o = drag.origin;
    let next = o;
    if (drag.mode === "new") {
      const to = snap(p.minute);
      next = { ...o, start: Math.min(drag.grab, to), end: Math.max(drag.grab + (to < drag.grab ? 0 : STEP), to) };
    } else if (drag.mode === "move") {
      const len = o.end - o.start;
      const start = limit(snap(p.minute - drag.grab), 0, DAY_END - len);
      next = { ...o, day: p.day, start, end: start + len };
    } else if (drag.mode === "start") next = { ...o, start: limit(snap(p.minute), 0, o.end - STEP) };
    else next = { ...o, end: limit(snap(p.minute), o.start + STEP, DAY_END) };
    const s = drag.slot;
    if (next.day !== s.day || next.start !== s.start || next.end !== s.end) setDrag({ ...drag, slot: next, moved: true });
  };
  const up = () => {
    if (!drag) return;
    setDrag(null);
    const bad = clash(slots, drag.slot);
    if (drag.mode === "new") {
      // A plain click on empty space proposes one hour, or up to the next block.
      const slot = drag.moved ? drag.slot : { ...drag.slot, end: Math.min(drag.slot.start + 60, DAY_END, ...slots.filter((s) => s.day === drag.slot.day && s.start > drag.slot.start).map((s) => s.start)) };
      if (!clash(slots, slot)) setEdit({ slot, isNew: true });
    } else if (!drag.moved) setEdit({ slot: drag.origin, isNew: false });
    else if (!bad) engine.setSlots(slots.map((s) => (s.id === drag.slot.id ? drag.slot : s)));
  };

  const shown = drag ? [...slots.filter((s) => s.id !== drag.slot.id), drag.slot] : slots;
  const firstFree = (): Slot => {
    const day = now?.day ?? 0;
    const base = { id: crypto.randomUUID(), day, stationId: stations[0].id };
    for (let start = 480; start <= DAY_END - 60; start += 60) if (!clash(slots, { ...base, start, end: start + 60 })) return { ...base, start, end: start + 60 };
    return { ...base, start: 480, end: 540 };
  };

  return (
    <section className="week" aria-labelledby="week-title" data-on={planOn} data-may={may}>
      <header>
        <h2 id="week-title">Week plan</h2>
        <label className="toggle">
          <Switch checked={planOn} disabled={!may} onCheckedChange={(on) => engine.setPlanOn(on)} aria-label="Follow the week plan" />
          {planOn ? "On" : "Off"}
        </label>
        {may && (
          <>
            <p>Drag to add. Click a block to change it.</p>
            <button className="key" disabled={!stations.length} onClick={() => setEdit({ slot: firstFree(), isNew: true })}>
              Add block
            </button>
            <button className="key" onClick={() => setBell({ id: null })}>
              Alarms
            </button>
          </>
        )}
      </header>
      <div className="week-scroll" ref={scroller}>
        <div className="week-inner">
          <div className="hours" aria-hidden>
            {Array.from({ length: 12 }, (_, i) => (
              <span key={i}>{String(i * 2).padStart(2, "0")}</span>
            ))}
          </div>
          <div className="day-names">
            {DAYS.map((d, i) => (
              <button key={d} disabled={!may} data-today={now?.day === i} onClick={() => setCopy(i)} aria-label={`Copy ${d} to other days`} title={`Copy ${d} to other days`}>
                {d.slice(0, 3)}
              </button>
            ))}
          </div>
          <div className="slots" ref={grid} onPointerDown={down} onPointerMove={move} onPointerUp={up} onPointerCancel={() => setDrag(null)}>
            {shown.map((s) => {
              const st = station(s.stationId);
              const dragging = drag?.slot.id === s.id;
              return (
                <button
                  key={s.id}
                  className="airtime"
                  data-slot-id={s.id}
                  data-dragging={dragging}
                  data-bad={dragging && !!clash(slots, s)}
                  data-live={planOn && !!now && now.day === s.day && s.start <= now.minute && now.minute < s.end}
                  title={`${st?.name}, ${hhmm(s.start)} to ${hhmm(s.end)}`}
                  aria-label={`${DAYS[s.day]} ${hhmm(s.start)} to ${hhmm(s.end)}, ${st?.name}`}
                  style={{ "--c": st?.color, "--d": s.day, "--s": s.start / DAY_END, "--w": (s.end - s.start) / DAY_END } as CSSProperties}
                  onClick={(e) => may && (e.detail === 0 || matchMedia("(pointer: coarse)").matches) && setEdit({ slot: s, isNew: false })}
                >
                  <i data-edge="start" />
                  <b>{st?.name}</b>
                  <small>
                    {hhmm(s.start)} to {hhmm(s.end)}
                  </small>
                  <i data-edge="end" />
                </button>
              );
            })}
            {alarms
              .filter((a) => a.on)
              .flatMap((a) => a.days.map((day) => ({ ...a, day })))
              .map((a) => {
                const what = `${DAYS[a.day]} ${hhmm(a.minute)}, ${library?.sounds.find((x) => x.id === a.effectId)?.title ?? "alarm"}`;
                return (
                  <button
                    key={a.id + a.day}
                    className="bell"
                    disabled={!may}
                    title={what}
                    aria-label={what}
                    style={{ "--d": a.day, "--s": a.minute / DAY_END } as CSSProperties}
                    onPointerDown={(e) => e.stopPropagation()}
                    onClick={() => setBell({ id: a.id })}
                  >
                    <BellIcon aria-hidden />
                  </button>
                );
              })}
            {now && <div className="now" style={{ "--d": now.day, "--s": now.minute / DAY_END } as CSSProperties} aria-hidden />}
          </div>
        </div>
      </div>
      {edit && <BlockDialog key={edit.slot.id} edit={edit} close={() => setEdit(null)} />}
      {bell && <Alarms first={bell.id} close={() => setBell(null)} />}
      {copy !== null && <CopyDialog from={copy} close={() => setCopy(null)} />}
    </section>
  );
}

function BlockDialog({ edit, close }: { edit: Edit; close: () => void }) {
  const { slots, stations } = useEngine((s) => s);
  const [stationId, setStation] = useState(edit.slot.stationId);
  const [days, setDays] = useState([edit.slot.day]);
  const [start, setStart] = useState(hhmm(edit.slot.start));
  const [end, setEnd] = useState(hhmm(edit.slot.end));
  const [error, setError] = useState("");

  const save = (e: FormEvent) => {
    e.preventDefault();
    if (!start || !end) return setError("Fill in a start and an end time.");
    const a = parseTime(start);
    const b = parseTime(end, true);
    if (b <= a) return setError("The end must be later than the start. For a block past midnight, add a second block on the next day.");
    if (!days.length) return setError("Pick at least one day.");
    const rest = slots.filter((s) => s.id !== edit.slot.id);
    const made = days.map((day, i) => ({ id: i ? crypto.randomUUID() : edit.slot.id, day, start: a, end: b, stationId }));
    const hit = made.map((m) => clash(rest, m)).find(Boolean);
    if (hit) return setError(`${stations.find((s) => s.id === hit.stationId)?.name} already plays on ${DAYS[hit.day]} from ${hhmm(hit.start)} to ${hhmm(hit.end)}.`);
    engine.setSlots([...rest, ...made]);
    close();
  };
  return (
    <Dialog open onOpenChange={(o) => !o && close()}>
      <DialogContent className="sheet">
        <DialogTitle>{edit.isNew ? "Add block" : "Change block"}</DialogTitle>
        <form onSubmit={save} onChange={() => setError("")}>
          <div className="field">
            <span id="st">Station</span>
            <Select items={Object.fromEntries(stations.map((s) => [s.id, s.name]))} value={stationId} onValueChange={(v) => v && setStation(v as string)}>
              <SelectTrigger aria-labelledby="st">
                <SelectValue />
              </SelectTrigger>
              <SelectContent alignItemWithTrigger={false}>
                {stations.map((s) => (
                  <SelectItem key={s.id} value={s.id}>
                    <i className="dot" style={{ background: s.color }} />
                    {s.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <DayPicker value={days} onChange={(d) => (setDays(d), setError(""))} />
          <div className="pair">
            <label className="field">
              <span>From</span>
              <input type="time" step={300} required value={start} onChange={(e) => setStart(e.target.value)} />
            </label>
            <label className="field">
              <span>Until</span>
              <input type="time" step={300} required value={end} onChange={(e) => setEnd(e.target.value)} />
            </label>
          </div>
          {error && <p role="alert">{error}</p>}
          <footer>
            {!edit.isNew && (
              <button type="button" className="key danger" onClick={() => (engine.setSlots(slots.filter((s) => s.id !== edit.slot.id)), close())}>
                Delete block
              </button>
            )}
            <button className="key primary">{edit.isNew ? "Add block" : "Save block"}</button>
          </footer>
        </form>
      </DialogContent>
    </Dialog>
  );
}

function CopyDialog({ from, close }: { from: number; close: () => void }) {
  const slots = useEngine((s) => s.slots);
  const [days, setDays] = useState<number[]>([]);
  const lost = slots.filter((s) => days.includes(s.day)).length;
  return (
    <Dialog open onOpenChange={(o) => !o && close()}>
      <DialogContent className="sheet">
        <DialogTitle>Copy {DAYS[from]}</DialogTitle>
        <DialogDescription>{lost ? `This replaces ${lost} ${lost === 1 ? "block" : "blocks"} on the days you picked.` : "Pick the days that get the same plan."}</DialogDescription>
        <DayPicker value={days} onChange={setDays} locked={from} />
        <footer>
          <button className="key primary" disabled={!days.length} onClick={() => (engine.setSlots(copyDay(slots, from, days)), close())}>
            Copy day
          </button>
        </footer>
      </DialogContent>
    </Dialog>
  );
}
