"use client";
import { useState } from "react";
import { Artwork, logoOf } from "./artwork";
import { Dialog, DialogContent, DialogDescription, DialogTitle } from "@/components/ui/dialog";
import { engine, useEngine } from "@/lib/engine";
import { colorFor, PLAYLIST } from "@/lib/stations";

const RESULT = {
  testing: "Listening for sound…",
  sound: "Sound received. This stream works.",
  silent: "Connected, but the stream is silent.",
  failed: "No playable stream at this address. Use the direct stream URL, not the station's web page.",
};

/** Makes any picture this browser can read small enough for a logo. */
async function shrink(file: File): Promise<Blob | null> {
  const img = new Image();
  img.src = URL.createObjectURL(file);
  try {
    await img.decode();
  } catch {
    return null;
  } finally {
    URL.revokeObjectURL(img.src);
  }
  const canvas = document.createElement("canvas");
  const size = 320 / Math.max(img.naturalWidth, img.naturalHeight, 1);
  canvas.width = Math.max(1, Math.round(img.naturalWidth * size));
  canvas.height = Math.max(1, Math.round(img.naturalHeight * size));
  canvas.getContext("2d")!.drawImage(img, 0, 0, canvas.width, canvas.height);
  return new Promise((done) => canvas.toBlob(done, "image/webp", 0.92));
}

export function Stations({ close }: { close: () => void }) {
  const { stations, slots } = useEngine((s) => s);
  const [name, setName] = useState("");
  const [url, setUrl] = useState("");
  const [test, setTest] = useState<keyof typeof RESULT | null>(null);
  const [unread, setUnread] = useState<string | null>(null);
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
        <DialogDescription>Add any radio stream that has a direct web address. Click a tile to choose a logo.</DialogDescription>
        <ul className="station-list">
          {stations.map((s) => {
            const used = slots.filter((x) => x.stationId === s.id).length;
            return (
              <li key={s.id}>
                <label className="logo-tile" style={{ background: s.logo ? undefined : s.color }}>
                  <Artwork src={logoOf(s)} logo />
                  {!s.logo && <span aria-hidden>{s.name[0]}</span>}
                  <input
                    type="file"
                    accept="image/*"
                    aria-label={`Logo of ${s.name}`}
                    onChange={async (e) => {
                      const file = e.target.files?.[0];
                      e.target.value = "";
                      if (!file) return;
                      const picture = await shrink(file);
                      setUnread(picture ? null : file.name);
                      if (picture) void engine.setLogo(s.id, picture);
                    }}
                  />
                </label>
                <b>{s.name}</b>
                <span>
                  {s.url === PLAYLIST ? "Playlist" : new URL(s.url).hostname}
                  {s.logo && (
                    <button className="link" onClick={() => engine.setLogo(s.id, null)} aria-label={`Remove the logo of ${s.name}`}>
                      Remove logo
                    </button>
                  )}
                </span>
                {s.url !== PLAYLIST && (
                  <button className={doomed === s.id ? "key danger" : "key"} onClick={() => remove(s.id)} aria-label={`Remove ${s.name}`}>
                    {doomed === s.id ? `Remove with ${used} planned ${used === 1 ? "block" : "blocks"}` : "Remove"}
                  </button>
                )}
              </li>
            );
          })}
        </ul>
        {unread && <p role="alert">{unread} is not a picture this browser can read.</p>}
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
