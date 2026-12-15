import type { Metadata } from "next";
import { Speaker } from "@/components/speaker";

export const metadata: Metadata = { title: "BingBong speaker" };

export default function Page() {
  return <Speaker />;
}
