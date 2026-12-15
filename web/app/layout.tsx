import type { Metadata, Viewport } from "next";
import { Archivo } from "next/font/google";
import "./globals.css";
import "./console.css";

// One variable family. The width axis does the work a second typeface would do.
const archivo = Archivo({ subsets: ["latin"], axes: ["wdth"], variable: "--font-archivo" });

export const metadata: Metadata = {
  title: "BingBong",
  description: "Company radio, week plan and intercom.",
};
export const viewport: Viewport = { themeColor: "#15171b", viewportFit: "cover" };

export default function RootLayout({ children }: LayoutProps<"/">) {
  return (
    <html lang="en" className={`${archivo.variable} dark`}>
      <body>{children}</body>
    </html>
  );
}
