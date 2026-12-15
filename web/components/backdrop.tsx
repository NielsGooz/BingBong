"use client";
import { useEffect, useRef } from "react";
import { createGlass } from "@/lib/glass";
import { onFrame } from "@/lib/live";

const AMBER: [number, number, number] = [1, 0.59, 0.19];

/** The tuner glass as a full-page background. */
export function Backdrop({ lit }: { lit: boolean }) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const goal = useRef(0);
  useEffect(() => void (goal.current = lit ? 1 : 0.4), [lit]);
  useEffect(() => {
    const gl = createGlass(canvas.current!);
    const calm = matchMedia("(prefers-reduced-motion: reduce)").matches;
    let power = 0;
    const stop = onFrame((dt, now) => {
      power += (goal.current - power) * (1 - Math.exp(-dt * 4));
      gl?.draw({ time: calm ? 0 : now / 1000, power, needle: 0.5, onair: 0, lamp: AMBER });
    });
    return () => {
      stop();
      gl?.destroy();
    };
  }, []);
  return <canvas ref={canvas} aria-hidden />;
}
