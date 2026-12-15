# BingBong

Company web radio: shared sound, strict week plan, intercom. Read PLAN.md for decisions, phases and permissions. Data goes in SQLite, owned by the API.

## Commands

- `./verify.sh` runs every check. It must pass before a phase is committed.
- `docker compose up -d --build` starts the server. Copy `.env.example` to `.env` first.
- `dotnet test engine.tests` runs the sound tests only.
- `pnpm --dir web dev` starts the console on http://localhost:3000.
- `CHANNEL=msedge pnpm --dir web e2e` runs the console tests with the installed Edge.

## Architecture

```
radio stream or file -> ffmpeg -> engine (.NET) -> ffmpeg (Opus) -> RTSP -> MediaMTX -> WHEP -> browsers
                                  engine -> event stream -> api -> SignalR -> pages
```

- `engine/` owns all mixing and sound processing. It keeps playing when the API is down.
- `api/` passes engine state to pages. It is the only client of the engine.
- `web/` is a static Next.js export, served by nginx with TLS.
- `web/lib/engine.ts` is the preview engine: the console still plays in the browser only. Phase 2 replaces it.
- `/speaker` plays the real shared stream.

## Engine rules

- 48 kHz, stereo, float32, 20 ms frames. Frame n is due at start + n * 20 ms, so there is no drift.
- On the audio thread: no allocations, no locks, no I/O, no logging. A test checks the allocations.
- Every source has a ring buffer. A dead source is silence, never a crash.
- Every gain change ramps over 30 ms.
- ffmpeg is supervised: restart with backoff, kill after 8 s without progress.

## Product rules

- The week plan is strict. While it is on, an empty block is silence and nobody can pick a station.
- The server checks permissions on every command. The console only hides what is not allowed.
- Never say sound works because code compiles. Measure it.
- Do not weaken a check to make it pass.
