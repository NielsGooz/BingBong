export type Station = { id: string; name: string; url: string; color: string; logo?: string | null };

/** A playlist is a station with this word as address. */
export const PLAYLIST = "playlist:";

const COLORS = ["#4fe3c1", "#ffb3a0", "#c8e64f", "#8fb8ff", "#f29bff", "#ffc46b"];
export const colorFor = (n: number) => COLORS[n % COLORS.length];
