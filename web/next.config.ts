import tls from "node:tls";
import type { NextConfig } from "next";

const dev = process.env.NODE_ENV === "development";
// `pnpm dev` shows this console on a running server.
const server = process.env.SERVER ?? "https://localhost";

// That server usually has a self-made certificate, and Next's proxy has no option to accept it.
// So trust exactly the certificate the server shows at the start. Only for development.
const trustServer = () =>
  new Promise<void>((done) => {
    const { protocol, hostname, port } = new URL(server);
    if (protocol !== "https:") return done();
    const socket = tls.connect({ host: hostname, port: Number(port || 443), servername: hostname, rejectUnauthorized: false }, () => {
      const pem = socket.getPeerX509Certificate()?.toString();
      if (pem) tls.setDefaultCACertificates([...tls.getCACertificates("default"), pem]);
      socket.destroy();
      done();
    });
    socket.on("error", (e) => {
      console.error(`No connection to ${server}: ${e.message}. Start the server first.`);
      done();
    });
  });

// Every page is live client UI, so nginx serves a plain static export.
// Cache Components does not support `output: "export"`.
const nextConfig: NextConfig = {
  ...(dev ? {
        rewrites: async () => {
          await trustServer();
          return ["api", "hub", "live"].map((p) => ({ source: `/${p}/:path*`, destination: `${server}/${p}/:path*` }));
        },
      } : { output: "export" }),
  turbopack: {
    rules: {
      "*.css": { loaders: ["@tailwindcss/turbopack"], as: "*.css" },
    },
  },
};

export default nextConfig;
