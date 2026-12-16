# BingBong

Company web radio: shared sound, strict week plan, intercom. Read PLAN.md for decisions, phases and permissions. Data goes in SQLite, owned by the API.

## Commands

- `./verify.sh` runs every check. It must pass before a phase is committed.
- `docker compose up -d --build` starts the server. Copy `.env.example` to `.env` first.
- `dotnet test engine.tests -c Release` runs the sound tests, `dotnet test api.tests` the accounts, permissions, week plan, library and alarms.
- `dotnet tool restore`, then `DATA=/tmp/x dotnet ef migrations add <Name> --project api` after a change in `api/Data.cs`. Never edit a migration that was released.
- `pnpm --dir web dev` starts the console on http://localhost:3000, connected to the server on https://localhost (or `SERVER`).
- A push to `main` runs `verify.sh` on GitHub and then publishes the images to ghcr.io (`.github/workflows/ci.yml`). `latest` moves only after the published images started with `compose.yaml` alone, so keep that file free of other files from the repository.
- `deploy/proxy/bingbong.conf` is the rule for people with their own nginx. `web/e2e/proxy.spec.ts` runs through that file.
- The browser tests need the test containers and an empty database, so `verify.sh` starts them.

## Architecture

```
radio stream -> ffmpeg -> engine (.NET) -> ffmpeg (Opus) -> RTSP -> MediaMTX -> WHEP -> browsers
pages -> HTTPS commands -> api (SQLite) -> PUT /desired -> engine
                                  engine -> event stream -> api -> SignalR -> pages
```

- `engine/` owns all mixing and sound processing. It keeps playing when the API is down.
- `api/` owns accounts, stations, week plan and the activity log. It is the only client of the engine, and sends the full set of orders each time. The engine stores the last set and plays on without the API.
- `engine/Library.cs` inspects uploads and plays playlists, `engine/Effects.cs` holds the built-in sounds. The volume `library` is shared: the API writes, the engine only reads.
- `api/Library.cs` keeps files and playlists, `api/Ringer.cs` plays effects and rings alarms. A playlist is a `Station` with the address `playlist:`.
- Intercom: page -> WebSocket `/api/talk` -> `api/Talker.cs` (permission, one at a time, limits) -> `POST /talk` -> `engine/Voice.cs` (chime, effect chain, squelch).
- Announcements: `api/Announcer.cs` (queue, limits) gets the voice from `tts/` (Python, Canora and Kokoro, no internet) and plays it through the same `POST /talk`.
- `api/NowPlaying.cs` reads the track text and looks up covers. Pages never load pictures from outside.
- `web/` is a static Next.js export, served by nginx with TLS.
- `web/lib/engine.ts` holds the shared state in the console and sends commands. `web/lib/intercom.ts` sends the microphone.
- `/speaker` plays the stream. Listening needs no account and works over plain HTTP.

## Engine rules

- 48 kHz, stereo, float32, 20 ms frames. Frame n is due at start + n * 20 ms, so there is no drift.
- On the audio thread: no allocations, no locks, no I/O, no logging. A test checks the allocations.
- Every source has a ring buffer. A dead source is silence, never a crash.
- Every gain change ramps over 30 ms.
- Live sources go through `Resampler`, which keeps 2 s in the buffer. Build tables before the audio thread needs them.
- Track text travels with the sound: `Decoder.Title` changes when the sound of that place is played.
- ffmpeg is supervised: restart with backoff, kill after 8 s without progress.

## Product rules

- The week plan is strict. While it is on, an empty block is silence and nobody can pick a station.
- A change goes to the engine first and to the disk second. Saving can take seconds on a busy computer.
- Effects and alarms sound over everything, also during a pause and with the plan off. One at a time, with a waiting time per person.
- ffmpeg opens uploads with a whitelist of protocols and formats. Never open an uploaded file without it.
- The server checks permissions on every command. The console only hides what is not allowed. A test finds commands without a check.
- The SignalR hub is for listening only. Commands are HTTP requests. Only the microphone is a WebSocket, with the same permission check and a check of `Origin`.
- Never say sound works because code compiles. Measure it.
- Do not weaken a check to make it pass.
