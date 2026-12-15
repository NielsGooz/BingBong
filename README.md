# BingBong

Self-hosted radio for the whole company, with a week plan, a live equaliser and an intercom that sounds gloriously terrible.

![The BingBong console playing a Dutch radio station](docs/console.png)

The goal: everyone on the network hears the same sound. The speaker in the canteen plays it from a browser page, and anyone with permission can change the station, plan the week, or hold the red button and make an announcement.

> [!IMPORTANT]
> BingBong is in early development. The shared server plays one station on every device. The console is still a preview in your own browser and does not control the server yet. See [Status](#status).

## Features

**In the console preview**

- Real radio streams. Eight Dutch stations are included, and you can add your own.
- A strict week plan. Drag blocks to plan stations per day. An empty block is silence.
- A 10-band equaliser with presets, over the live spectrum.
- VU meters with real needle behaviour.
- Hold to talk, with a bing-bong chime and a full intercom effect.
- A "Shittiness" slider, from office lobby (0) to train station in a storm (100).
- Works with mouse, touch and keyboard, on a desktop or a phone.

**Planned**

- Accounts made in the app, with permissions per feature and an activity log.
- First-time setup that creates the admin account.
- Track title, station logo and album cover.
- Sound effects and scheduled alarms, such as a break bell.
- Your own music and playlists, for example for the company party.
- Spoken announcements from typed text, in Dutch and English.
- A status page that proves the sound really plays.

[PLAN.md](PLAN.md) has the phases and the decisions behind them.

| Hold to talk | On a phone | Week plan on a phone |
|---|---|---|
| ![The console turns red while someone talks](docs/talking.png) | <img src="docs/phone-sound.png" alt="The sound panel on a phone" width="260"> | <img src="docs/phone-week.png" alt="The week plan on a phone" width="260"> |

## Status

| Part | State |
|---|---|
| Console | Works as a preview. Sound and settings stay in the browser that opened it. |
| Audio engine | Works. Plays one source without gaps in tests of a few minutes. A 24-hour test is still to come. |
| Server in Docker and speaker page | Works. A change in the engine is heard in the browser in about 0.2 s. |
| Accounts and permissions | Planned. Do not expose the server to people you do not trust. |

## Try the console

You need [Node.js](https://nodejs.org) 24 and [pnpm](https://pnpm.io) 10.

```sh
git clone https://github.com/NielsGooz/BingBong.git
cd BingBong
pnpm --dir web install
pnpm --dir web dev
```

Open http://localhost:3000 and press **Switch on**.

The week plan is on at first, with an example plan for weekdays from 08:00 to 18:00. Outside those hours it is silent. Switch the plan off to choose a station yourself.

## Run the server

You need Docker with Compose and about 10 GB of free disk space. The server runs on Linux, or on Windows with Docker Desktop.

1. Copy `.env.example` to `.env` and set `LAN_IP` to the network address of the computer.
2. Start it:

   ```sh
   docker compose up -d --build
   ```

3. Open `http://<address>/speaker` on the computer that has the speaker.

In this phase the server plays one source, which you set with `SOURCE` in `.env`.

![The speaker page with live VU meters](docs/speaker.png)

Browsers wait for a click before they play sound. To start the speaker by itself on Windows, use Edge with this command:

```powershell
start msedge "--kiosk http://<address>/speaker --edge-kiosk-type=fullscreen --autoplay-policy=no-user-gesture-required"
```

**HTTPS.** Listening works over plain HTTP at `http://<address>/speaker`. The console needs HTTPS, because browsers only allow a microphone over HTTPS. Put your certificate in `deploy/certs` as `tls.crt` and `tls.key`. Without one, BingBong makes a temporary certificate and browsers show a warning.

**Ports.** Open TCP 80 and 443, plus TCP and UDP 8189 for the sound. BingBong is made for a local network. Do not put it on the internet.

## How it works

```mermaid
flowchart LR
  source[Radio stream or file] --> engine[Engine, .NET]
  engine -- Opus over RTSP --> mediamtx[MediaMTX]
  mediamtx -- WebRTC --> browsers[Speaker page and listeners]
  engine -- levels and state --> api[API, ASP.NET Core]
  api -- SignalR --> browsers
```

- The **engine** does all mixing and sound processing in frames of 20 ms. It keeps playing while the API restarts.
- **MediaMTX** sends the sound to every browser with low delay.
- The **API** passes the engine's state to the pages.
- **nginx** serves the Next.js console and handles HTTPS.

## Development

| Command | What it does |
|---|---|
| `dotnet test engine.tests` | Tests the sound processing |
| `pnpm --dir web test` | Tests the week plan and equaliser logic |
| `pnpm --dir web e2e` | Tests the console in a real browser |
| `./verify.sh` | Runs everything, including the containers |

The browser tests use Playwright. Set `CHANNEL=msedge` to use an installed Edge, or run `pnpm --dir web exec playwright install chromium` once. They play real stations, so they need internet.

The engine needs the [.NET 10 SDK](https://dotnet.microsoft.com/download). Read [CLAUDE.md](CLAUDE.md) for the rules of the audio thread before you change it.

## Music rights

BingBong does not include any music. Playing radio or music at work usually needs a licence. In the Netherlands that is Buma/Stemra and Sena. Station names belong to their owners, and BingBong is not connected to them.

## License

[MIT](LICENSE). Tools that BingBong runs next to its own code keep their own licences, such as FFmpeg and MediaMTX.
