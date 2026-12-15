/** Listens to one MediaMTX path over WHEP. Reconnects by itself for as long as it is open. */
export type Link = "connecting" | "on" | "lost";

export function listen(path: string, onStream: (s: MediaStream) => void, onLink: (l: Link) => void) {
  let closed = false;
  let stop = () => {};
  let wait = 500;

  const connect = async () => {
    const pc = new RTCPeerConnection({ iceServers: [] });
    let session: string | null = null;
    let watch: ReturnType<typeof setInterval> | undefined;
    let over = false;
    const end = () => {
      if (over) return;
      over = true;
      clearInterval(watch);
      pc.close();
      if (session) void fetch(session, { method: "DELETE", keepalive: true }).catch(() => {});
      if (closed) return;
      onLink("lost");
      setTimeout(() => !closed && connect(), wait);
      wait = Math.min(wait * 2, 5000);
    };
    stop = end;
    try {
      pc.addTransceiver("audio", { direction: "recvonly" });
      pc.ontrack = (e) => onStream(e.streams[0] ?? new MediaStream([e.track]));
      pc.onconnectionstatechange = () => {
        if (pc.connectionState === "connected") {
          wait = 500;
          onLink("on");
        }
        if (pc.connectionState === "failed" || pc.connectionState === "disconnected") end();
      };
      const offer = await pc.createOffer();
      // Browsers decode Opus as mono unless the offer asks for stereo.
      offer.sdp = offer.sdp!.replace(/(a=fmtp:\d+ [^\r\n]*useinbandfec=1)/g, "$1;stereo=1");
      await pc.setLocalDescription(offer);
      await gathered(pc);
      const answer = await fetch(`/${path}/whep`, {
        method: "POST",
        headers: { "Content-Type": "application/sdp" },
        body: pc.localDescription!.sdp,
        signal: AbortSignal.timeout(8000),
      });
      if (!answer.ok) throw new Error(`WHEP answered ${answer.status}`);
      session = answer.headers.get("Location");
      await pc.setRemoteDescription({ type: "answer", sdp: await answer.text() });

      // The connection can stay "connected" while no sound arrives, for example after an encoder restart.
      let packets = 0;
      let still = 0;
      watch = setInterval(async () => {
        let n = 0;
        (await pc.getStats()).forEach((s) => s.type === "inbound-rtp" && (n += s.packetsReceived));
        still = n === packets ? still + 1 : 0;
        packets = n;
        if (still >= 3) end();
      }, 1000);
    } catch {
      end();
    }
  };
  onLink("connecting");
  void connect();
  return () => {
    closed = true;
    stop();
  };
}

const gathered = (pc: RTCPeerConnection) =>
  new Promise<void>((done) => {
    const check = () => pc.iceGatheringState === "complete" && done();
    pc.onicegatheringstatechange = check;
    setTimeout(done, 1000); // One slow network card must not hold up the rest.
    check();
  });
