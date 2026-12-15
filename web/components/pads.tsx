"use client";
import { SquareIcon } from "lucide-react";
import type { CSSProperties } from "react";
import { engine, useEngine, useMay } from "@/lib/engine";
import { colorFor } from "@/lib/stations";

/** Sound effects as a row of cart machine keys. One press and the whole company hears it. */
export function Pads({ onEdit }: { onEdit: () => void }) {
  const library = useEngine((s) => s.library);
  const playing = useEngine((s) => s.engine?.effect ?? null);
  const may = useMay("effects");
  const mayEdit = useMay("library");
  return (
    <section className="pads" data-panel="effects" aria-labelledby="pads-title">
      <header>
        <h2 id="pads-title">Sound effects</h2>
        {may && <p>Everyone hears these, also while the music is paused.</p>}
        {mayEdit && (
          <button className="link" onClick={onEdit}>
            Edit music and sounds
          </button>
        )}
      </header>
      {may && (
        <div className="pad-row">
          {library?.sounds
            .filter((x) => x.effect)
            .map((x, i) => (
              <button
                key={x.id}
                className="pad"
                data-playing={playing === x.id}
                disabled={playing !== null && playing !== x.id}
                aria-label={playing === x.id ? `Stop ${x.title}` : `Play ${x.title}`}
                style={{ "--c": colorFor(i), "--t": `${x.seconds}s` } as CSSProperties}
                onClick={() => (playing === x.id ? engine.stopEffect() : engine.playEffect(x.id))}
              >
                <b>{x.title}</b>
                <small>{playing === x.id ? <SquareIcon aria-hidden /> : `${Math.max(1, Math.round(x.seconds))} s`}</small>
              </button>
            ))}
        </div>
      )}
    </section>
  );
}
