import type { NextConfig } from "next";

// Every page is live client UI, so nginx serves a plain static export.
// Cache Components does not support `output: "export"`.
const nextConfig: NextConfig = {
  output: "export",
  turbopack: {
    rules: {
      "*.css": { loaders: ["@tailwindcss/turbopack"], as: "*.css" },
    },
  },
};

export default nextConfig;
