"use client";
import { useState } from "react";
import { Dialog, DialogContent, DialogDescription, DialogTitle } from "@/components/ui/dialog";
import { engine, useEngine } from "@/lib/engine";
import { colorFor } from "@/lib/stations";

const RESULT = {
  testing: "Listening for sound…",
  sound: "Sound received. This stream works.",
  silent: "Connected, but the stream is silent.",
  failed: "No playable stream at this address. Use the direct stream URL, not the station's web page.",
};

export function Stations({ close }: { close: () => void }) {
  const { stations, slots } = useEngine((s) => s);
  const [name, setName] = useState("");
  const [url, setUrl] = useState("");
  const [test, setTest] = useState<keyof typeof RESULT | null>(null);
  const [doomed, setDoomed] = useState<string | null>(null);

  const remove = (id: string) => {
    const used = slots.filter((s) => s.stationId === id).length;
    if (used && doomed !== id) return setDoomed(id);
    setDoomed(null);
    engine.setStations(stations.filter((s) => s.id !== id));
  };
  return (
    <Dialog open onOpenChange={(o) => !o && close()}>
      <DialogContent className="sheet wide">
        <DialogTitle>Stations</DialogTitle>
        <DialogDescription>Add any radio stream that has a direct web address.</DialogDescription>
        <ul className="station-list">
          {stations.map((s) => {
            const used = slots.filter((x) => x.stationId === s.id).length;
            return (
              <li key={s.id}>
                <i className="dot" style={{ background: s.color }} />
                <b>{s.name}</b>
                <span>{new URL(s.url).hostname}</span>
                <button className={doomed === s.id ? "key danger" : "key"} onClick={() => remove(s.id)} aria-label={`Remove ${s.name}`}>
                  {doomed === s.id ? `Remove with ${used} planned ${used === 1 ? "block" : "blocks"}` : "Remove"}
                </button>
              </li>
            );
          })}
        </ul>
        <form
          onSubmit={async (e) => {
            e.preventDefault();
            setTest("testing");
            const r = await engine.test(url);
            setTest(r);
            if (r !== "sound") return;
            engine.setStations([...stations, { id: crypto.randomUUID(), name: name.trim(), url, color: colorFor(stations.length) }]);
            setName("");
            setUrl("");
          }}
        >
          <label className="field">
            <span>Name</span>
            <input required maxLength={24} value={name} onChange={(e) => setName(e.target.value)} placeholder="Sublime" />
          </label>
          <label className="field">
            <span>Stream address</span>
            <input required type="url" pattern="https?://.+" title="Starts with https:// or http://" value={url} onChange={(e) => (setUrl(e.target.value), setTest(null))} placeholder="https://" />
          </label>
          <p role="status">{test && RESULT[test]}</p>
          <footer>
            <button className="key primary" disabled={test === "testing" || !name.trim() || !url}>
              Test and add
            </button>
          </footer>
        </form>
      </DialogContent>
    </Dialog>
  );
}
