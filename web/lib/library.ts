export type Sound = { id: string; effect: boolean; title: string; artist: string | null; seconds: number; builtIn: boolean };
export type Playlist = { id: string; shuffle: boolean; tracks: string[] };
export type Library = { sounds: Sound[]; playlists: Playlist[] };

export const MOST_BYTES = 300_000_000;

/** 3:07, or 1:02:09 for a long mix. */
export const length = (seconds: number) => {
  const s = Math.max(1, Math.round(seconds));
  const two = (n: number) => String(n).padStart(2, "0");
  return s < 3600 ? `${Math.floor(s / 60)}:${two(s % 60)}` : `${Math.floor(s / 3600)}:${two(Math.floor(s / 60) % 60)}:${two(s % 60)}`;
};

const plain = (s: string) => s.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase();
/** Every word has to be somewhere in the title or the artist. Accents and capitals do not matter. */
export const search = (sounds: Sound[], words: string) => {
  const all = plain(words).split(/\s+/).filter(Boolean);
  return sounds.filter((x) => {
    const text = plain(`${x.title} ${x.artist ?? ""}`);
    return all.every((w) => text.includes(w));
  });
};
