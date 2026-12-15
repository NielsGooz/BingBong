"use client";
import { useState } from "react";
import type { Station } from "@/lib/stations";

export const logoOf = (s?: Station) => (s?.logo ? `/api/logos/${s.id}?${s.logo}` : null);

/** Album cover or station logo. Disappears when the picture cannot be loaded. */
export function Artwork({ src, logo, className = "" }: { src: string | null; logo?: boolean; className?: string }) {
  const [broken, setBroken] = useState<string | null>(null);
  if (!src || src === broken) return null;
  return (
    // A static export has no image optimiser. The server sends these in the right size.
    // eslint-disable-next-line @next/next/no-img-element
    <img key={src} className={`artwork ${className}`} data-logo={logo} src={src} alt="" onError={() => setBroken(src)} />
  );
}
