"use client";
import { DAYS } from "@/lib/schedule";

export function DayPicker({ value, onChange, locked }: { value: number[]; onChange: (d: number[]) => void; locked?: number }) {
  return (
    <div className="days" role="group" aria-label="Days">
      {DAYS.map((d, i) => (
        <button key={d} type="button" className="key" aria-label={d} disabled={i === locked} aria-pressed={value.includes(i)} onClick={() => onChange(value.includes(i) ? value.filter((x) => x !== i) : [...value, i])}>
          {d.slice(0, 2)}
        </button>
      ))}
    </div>
  );
}
