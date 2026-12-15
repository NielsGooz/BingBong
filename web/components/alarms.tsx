"use client";
import { useState, type FormEvent } from "react";
import { DayPicker } from "./days";
import { Dialog, DialogContent, DialogDescription, DialogTitle } from "@/components/ui/dialog";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Switch } from "@/components/ui/switch";
import { engine, useEngine } from "@/lib/engine";
import { daysText, hhmm, parseTime, type Alarm } from "@/lib/schedule";

const fresh = (): Alarm => ({ id: crypto.randomUUID(), days: [0, 1, 2, 3, 4], minute: 600, effectId: "break-bell", on: true });

/** Sounds at a fixed time. They ring on their own, whatever plays. */
export function Alarms({ first, close }: { first: string | null; close: () => void }) {
  const alarms = useEngine((s) => s.alarms);
  const library = useEngine((s) => s.library);
  const effects = library?.sounds.filter((x) => x.effect) ?? [];
  const [edit, setEdit] = useState<Alarm>(() => alarms.find((a) => a.id === first) ?? fresh());
  const [time, setTime] = useState(hhmm(edit.minute));
  const [error, setError] = useState("");
  const isNew = !alarms.some((a) => a.id === edit.id);
  const name = (id: string) => effects.find((x) => x.id === id)?.title ?? "Unknown sound";
  const load = (a: Alarm) => {
    setEdit(a);
    setTime(hhmm(a.minute));
    setError("");
  };
  const save = (e: FormEvent) => {
    e.preventDefault();
    if (!time) return setError("Fill in a time.");
    if (!edit.days.length) return setError("Pick at least one day.");
    const made = { ...edit, days: [...edit.days].sort(), minute: parseTime(time) };
    engine.setAlarms(isNew ? [...alarms, made] : alarms.map((a) => (a.id === made.id ? made : a)));
    load(fresh());
  };
  return (
    <Dialog open onOpenChange={(o) => !o && close()}>
      <DialogContent className="sheet wide">
        <DialogTitle>Alarms</DialogTitle>
        <DialogDescription>An alarm rings at its time, also while the music is paused or the week plan is off.</DialogDescription>
        {alarms.length > 0 && (
          <ul className="alarm-list">
            {[...alarms]
              .sort((a, b) => a.minute - b.minute)
              .map((a) => (
                <li key={a.id} data-on={a.on} aria-current={edit.id === a.id}>
                  <Switch checked={a.on} onCheckedChange={(on) => engine.setAlarms(alarms.map((x) => (x.id === a.id ? { ...x, on } : x)))} aria-label={`${hhmm(a.minute)} ${name(a.effectId)}`} />
                  <time>{hhmm(a.minute)}</time>
                  <b>{name(a.effectId)}</b>
                  <em>{daysText(a.days)}</em>
                  <button className="key" onClick={() => load(a)} aria-label={`Change ${hhmm(a.minute)} ${name(a.effectId)}`}>
                    Change
                  </button>
                </li>
              ))}
          </ul>
        )}
        <form onSubmit={save} aria-label={isNew ? "New alarm" : "Change alarm"}>
          <div className="pair">
            <label className="field">
              <span>Time</span>
              <input type="time" required value={time} onChange={(e) => (setTime(e.target.value), setError(""))} />
            </label>
            <div className="field">
              <span id="alarm-sound">Sound</span>
              <Select items={Object.fromEntries(effects.map((x) => [x.id, x.title]))} value={edit.effectId} onValueChange={(v) => v && setEdit({ ...edit, effectId: v as string })}>
                <SelectTrigger aria-labelledby="alarm-sound">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent alignItemWithTrigger={false}>
                  {effects.map((x) => (
                    <SelectItem key={x.id} value={x.id}>
                      {x.title}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
          </div>
          <DayPicker value={edit.days} onChange={(days) => (setEdit({ ...edit, days }), setError(""))} />
          {error && <p role="alert">{error}</p>}
          <footer>
            {!isNew && (
              <>
                <button type="button" className="key danger" onClick={() => (engine.setAlarms(alarms.filter((a) => a.id !== edit.id)), load(fresh()))}>
                  Delete alarm
                </button>
                <button type="button" className="key" onClick={() => load(fresh())}>
                  Cancel
                </button>
              </>
            )}
            <button className="key primary">{isNew ? "Add alarm" : "Save alarm"}</button>
          </footer>
        </form>
      </DialogContent>
    </Dialog>
  );
}
