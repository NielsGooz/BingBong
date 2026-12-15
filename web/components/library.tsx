"use client";
import { useState, type ReactNode } from "react";
import { Dialog, DialogContent, DialogDescription, DialogTitle } from "@/components/ui/dialog";
import { Switch } from "@/components/ui/switch";
import { call, engine, useEngine, type Library as Files, type Sound } from "@/lib/engine";
import { length, MOST_BYTES, search } from "@/lib/library";
import { colorFor } from "@/lib/stations";

type Draft = { id: string; name: string; color: string; shuffle: boolean; tracks: string[]; isNew: boolean };
const TABS = [
  ["music", "Music"],
  ["effects", "Sound effects"],
] as const;

/** Own music, playlists and sound effects. */
export function Library({ close }: { close: () => void }) {
  const library = useEngine((s) => s.library);
  const stations = useEngine((s) => s.stations);
  const [tab, setTab] = useState<(typeof TABS)[number][0]>("music");
  const [draft, setDraft] = useState<Draft | null>(null);
  const [filter, setFilter] = useState("");
  const [busy, setBusy] = useState("");
  const [errors, setErrors] = useState<string[]>([]);
  const effects = tab === "effects";
  const sounds = library?.sounds.filter((x) => x.effect === effects) ?? [];
  const shown = search(sounds, filter);
  const playlists = stations.filter((s) => library?.playlists.some((p) => p.id === s.id));

  const run = async (work: () => Promise<void>) => {
    setErrors([]);
    try {
      await work();
    } catch (e) {
      setErrors([(e as Error).message]);
    }
  };
  const upload = async (files: File[]) => {
    const bad: string[] = [];
    // One at a time, so a large batch does not take the line away from the radio.
    for (const [i, f] of files.entries()) {
      setBusy(files.length > 1 ? `Uploading ${i + 1} of ${files.length}: ${f.name}` : `Uploading ${f.name}`);
      const before = new Set(engine.sounds().map((x) => x.id));
      try {
        if (f.size > MOST_BYTES) throw new Error("A file can be 300 MB at most.");
        const now = await call<Files>("POST", `library?name=${encodeURIComponent(f.name)}&effect=${effects}`, f);
        engine.setLibrary(now);
        const made = now.sounds.filter((x) => !x.effect && !before.has(x.id)).map((x) => x.id);
        // Uploaded with a playlist open, so that is where it belongs.
        setDraft((d) => d && { ...d, tracks: [...d.tracks, ...made.filter((id) => !d.tracks.includes(id))] });
      } catch (e) {
        bad.push(`${f.name}: ${(e as Error).message}`);
      }
    }
    setBusy("");
    setErrors(bad);
  };
  const open = (id: string) => {
    const s = stations.find((x) => x.id === id)!;
    const p = library!.playlists.find((x) => x.id === id)!;
    setErrors([]);
    setDraft({ id, name: s.name, color: s.color, shuffle: p.shuffle, tracks: p.tracks, isNew: false });
  };
  const save = (d: Draft) =>
    run(async () => {
      // Songs can be deleted while this list is open.
      const tracks = d.tracks.filter((t) => engine.sounds().some((x) => x.id === t));
      engine.setLibrary(await call<Files>("PUT", `library/playlists/${d.id}`, { name: d.name.trim(), color: d.color, shuffle: d.shuffle, tracks }));
      setDraft(null);
    });

  return (
    <Dialog open onOpenChange={(o) => !o && close()}>
      <DialogContent
        className="sheet library"
        onDragOver={(e) => e.preventDefault()}
        onDrop={(e) => {
          e.preventDefault();
          if (!busy) void upload([...e.dataTransfer.files]);
        }}
      >
        <DialogTitle>Music and sounds</DialogTitle>
        <DialogDescription>
          {effects ? "Short sounds for the effect keys and the alarms, 30 seconds at most." : "Your own music. A playlist gets its own place on the dial and in the week plan."}
        </DialogDescription>
        <div className="library-bar">
          <nav className="tabs always" aria-label="Kind">
            {TABS.map(([id, name]) => (
              <button key={id} aria-pressed={tab === id} onClick={() => (setTab(id), setDraft(null), setFilter(""), setErrors([]))}>
                {name}
              </button>
            ))}
          </nav>
          <label className="key primary upload" aria-disabled={!!busy}>
            Upload files
            <input
              type="file"
              multiple
              disabled={!!busy}
              accept="audio/*,.mp3,.m4a,.flac,.ogg,.opus,.wav,.aac,.wma,.aif,.aiff"
              onChange={(e) => {
                const files = [...(e.target.files ?? [])];
                e.target.value = "";
                void upload(files);
              }}
            />
          </label>
        </div>
        <p role="status">{busy}</p>
        {errors.length > 0 && (
          <div role="alert">
            {errors.map((e) => (
              <p key={e}>{e}</p>
            ))}
          </div>
        )}
        {!effects && (
          <div className="playlists" role="group" aria-label="Playlists">
            {playlists.map((s) => (
              <button key={s.id} className="key" aria-pressed={draft?.id === s.id} onClick={() => (draft?.id === s.id ? setDraft(null) : open(s.id))}>
                <i className="dot" style={{ background: s.color }} /> {s.name} <small>{library!.playlists.find((p) => p.id === s.id)!.tracks.length}</small>
              </button>
            ))}
            <button className="key" onClick={() => setDraft({ id: crypto.randomUUID(), name: "", color: colorFor(stations.length), shuffle: true, tracks: [], isNew: true })}>
              New playlist
            </button>
          </div>
        )}
        {draft && (
          <form
            className="playlist"
            onSubmit={(e) => {
              e.preventDefault();
              void save(draft);
            }}
          >
            <label className="field">
              <span>Name</span>
              <input required autoFocus={draft.isNew} maxLength={24} value={draft.name} onChange={(e) => setDraft({ ...draft, name: e.target.value })} placeholder="Christmas party" />
            </label>
            <label className="field colour">
              <span>Colour</span>
              <input type="color" value={draft.color} onChange={(e) => setDraft({ ...draft, color: e.target.value })} />
            </label>
            <label className="toggle">
              <Switch checked={draft.shuffle} onCheckedChange={(shuffle) => setDraft({ ...draft, shuffle })} aria-label="Shuffle" />
              Shuffle
            </label>
            <footer>
              {!draft.isNew && (
                <Doomed
                  text="Delete playlist"
                  sure="Delete, also from the week plan"
                  onSure={() =>
                    run(async () => {
                      engine.setLibrary(await call<Files>("DELETE", `library/playlists/${draft.id}`));
                      setDraft(null);
                    })
                  }
                />
              )}
              <button className="key primary" disabled={!draft.name.trim() || !!busy}>
                Save playlist
              </button>
            </footer>
          </form>
        )}
        {sounds.length > 8 && (
          <div className="find">
            <input type="search" aria-label="Find" placeholder={effects ? "Find a sound" : "Find a song or artist"} value={filter} onChange={(e) => setFilter(e.target.value)} />
            {draft && (
              <button className="key" onClick={() => setDraft({ ...draft, tracks: [...new Set([...draft.tracks, ...shown.map((x) => x.id)])] })}>
                Add all {shown.length}
              </button>
            )}
          </div>
        )}
        {shown.length > 0 ? (
          <ul className="songs">
            {shown.map((x) => (
              <Row key={x.id} sound={x} onDelete={() => run(async () => engine.setLibrary(await call<Files>("DELETE", `library/${x.id}`)))}>
                {draft && (
                  <input
                    type="checkbox"
                    aria-label={`${x.title} in this playlist`}
                    checked={draft.tracks.includes(x.id)}
                    onChange={(e) => setDraft({ ...draft, tracks: e.target.checked ? [...draft.tracks, x.id] : draft.tracks.filter((t) => t !== x.id) })}
                  />
                )}
              </Row>
            ))}
          </ul>
        ) : (
          <p className="empty">{filter ? "Nothing found." : "No music yet. Upload files, or drop them here."}</p>
        )}
      </DialogContent>
    </Dialog>
  );
}

function Row({ sound, children, onDelete }: { sound: Sound; children: ReactNode; onDelete: () => void }) {
  const body = (
    <>
      {children}
      <b>{sound.title}</b>
      <span>{sound.artist}</span>
      <time>{length(sound.seconds)}</time>
    </>
  );
  return (
    <li>
      {children ? <label>{body}</label> : <div>{body}</div>}
      {sound.builtIn ? <small>Built in</small> : <Doomed text="Delete" sure="Delete for good" label={sound.title} onSure={onDelete} />}
    </li>
  );
}

/** A delete button that asks once more. */
function Doomed({ text, sure, label, onSure }: { text: string; sure: string; label?: string; onSure: () => void }) {
  const [asked, setAsked] = useState(false);
  return (
    <button type="button" className={asked ? "key danger" : "key"} aria-label={label && `${asked ? sure : text}: ${label}`} onBlur={() => setAsked(false)} onClick={() => (asked ? onSure() : setAsked(true))}>
      {asked ? sure : text}
    </button>
  );
}
