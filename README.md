# BingBong

Self-hosted radio for the whole company, with a week plan, a live equaliser and an intercom that sounds gloriously terrible.

![The BingBong console with the song, the album cover and the station on the display](docs/console.png)

The goal: everyone on the network hears the same sound. The speaker in the canteen plays it from a browser page, and anyone with permission can change the station, plan the week, or hold the red button and make an announcement.

> [!IMPORTANT]
> BingBong is in early development. Radio, week plan, equaliser and accounts are shared by everyone. The intercom and announcements are still a preview that only you hear. See [Status](#status).

## Features

- Real radio streams, the same sound on every device. Eight Dutch stations are included, and you can add your own.
- Song, artist and album cover on every screen, in step with the sound. Each station can have its own logo.
- A strict week plan. Drag blocks to plan stations per day. An empty block is silence.
- A 10-band equaliser with shared presets, volume and pause.
- Accounts made in the app, with permissions per feature and an activity log. Listening needs no account.
- VU meters with real needle behaviour, driven by the sound engine.
- Works with mouse, touch and keyboard, on a desktop or a phone.

**Preview, only you hear it**

- Hold to talk, with a bing-bong chime and a full intercom effect.
- A "Shittiness" slider, from office lobby (0) to train station in a storm (100).
- Spoken announcements from typed text.

**Planned**

- The intercom and announcements on the shared speaker.
- Sound effects and scheduled alarms, such as a break bell.
- Your own music and playlists, for example for the company party.
- A status page that proves the sound really plays.

[PLAN.md](PLAN.md) has the phases and the decisions behind them.

| Hold to talk | On a phone | Week plan on a phone |
|---|---|---|
| ![The console turns red while someone talks](docs/talking.png) | <img src="docs/phone-sound.png" alt="The sound panel on a phone" width="260"> | <img src="docs/phone-week.png" alt="The week plan on a phone" width="260"> |

## Status

| Part | State |
|---|---|
| Radio, equaliser, volume, pause | Works for everyone at once. A change is heard in about 0.2 s. |
| Song, artist, cover, station logo | Works with stations that send track text. All eight included stations do. |
| Week plan | Works. The server follows it, also when no console is open. |
| Accounts, permissions, activity log | Works. The server checks every command. |
| Intercom and announcements | Preview in your own browser. |
| Long runs | The engine corrects for stations with a slightly different clock. A 24-hour test is still to come. |

## Run the server

You need Docker with Compose and about 10 GB of free disk space. The server runs on Linux, or on Windows with Docker Desktop.

1. Copy `.env.example` to `.env` and set `LAN_IP` to the network address of the computer.
2. Start it:

   ```sh
   docker compose up -d --build
   ```

3. Open `https://<address>` and make the admin account. Do this right away: until then, whoever opens the page first becomes the admin.
4. Open `http://<address>/speaker` on the computer that has the speaker.

A fresh install is silent. Choose a station, or fill the week plan and switch it on.

![The speaker page with live VU meters](docs/speaker.png)

Browsers wait for a click before they play sound. To start the speaker by itself on Windows, use Edge with this command:

```powershell
start msedge "--kiosk http://<address>/speaker --edge-kiosk-type=fullscreen --autoplay-policy=no-user-gesture-required"
```

**HTTPS.** Listening works over plain HTTP at `http://<address>/speaker`. The console needs HTTPS, because browsers only allow a microphone over HTTPS. Put your certificate in `deploy/certs` as `tls.crt` and `tls.key`. Without one, BingBong makes a temporary certificate and browsers show a warning.

**Accounts.** The admin adds other people under their own name, then **Users**. Each person gets only the permissions they need: music, sound, week plan or users. Taking one away works at once.

![The admin gives each person their own permissions](docs/users.png)

**Logos.** Click **Edit stations**, then the coloured tile of a station, and choose a picture. Any picture your browser can open works.

**Album covers.** The server looks covers up in Apple's iTunes Search and sends only the artist and title. Your browsers get the cover from your own server. To switch this off, put `COVERS=` in `.env`.

**Backup.** Accounts, stations, logos, week plan and log are in one Docker volume, `bingbong_api-data`. Stop the `api` service before you copy it.

**Ports.** Open TCP 80 and 443, plus TCP and UDP 8189 for the sound. BingBong is made for a local network. Do not put it on the internet.

## How it works

```mermaid
flowchart LR
  source[Radio stream] --> engine[Engine, .NET]
  engine -- Opus over RTSP --> mediamtx[MediaMTX]
  mediamtx -- WebRTC --> browsers[Speaker page and listeners]
  api[API, ASP.NET Core] -- what to play --> engine
  engine -- levels and state --> api
  api -- SignalR --> browsers
  browsers -- commands over HTTPS --> api
  api --- db[(SQLite)]
```

- The **engine** does all mixing and sound processing in frames of 20 ms. It keeps playing while the API restarts.
- **MediaMTX** sends the sound to every browser with low delay.
- The **API** keeps accounts, stations and the week plan, and looks up album covers. It checks every command and tells the engine what to play.
- **nginx** serves the Next.js console and handles HTTPS.

## Development

| Command | What it does |
|---|---|
| `dotnet test engine.tests -c Release` | Tests the sound processing |
| `dotnet test api.tests` | Tests accounts, permissions and the week plan |
| `pnpm --dir web test` | Tests the week plan and equaliser logic of the console |
| `pnpm --dir web dev` | Starts the console on http://localhost:3000, connected to the server on this computer |
| `./verify.sh` | Runs everything, including the containers and the browser tests |

You need [Node.js](https://nodejs.org) 24 and [pnpm](https://pnpm.io) 10. Run `pnpm --dir web install` first. The browser tests use the installed Edge. For Playwright's own Chromium, run `pnpm --dir web exec playwright install chromium` once and start `CHANNEL= ./verify.sh`.

The engine and the API need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Read [CLAUDE.md](CLAUDE.md) for the rules of the audio thread before you change it.

## Music rights

BingBong does not include any music. Playing radio or music at work usually needs a licence. In the Netherlands that is Buma/Stemra and Sena. Station names, logos and album covers belong to their owners, and BingBong is not connected to them. The song and cover in the pictures above are invented.

## License

[MIT](LICENSE). Tools that BingBong runs next to its own code keep their own licences, such as FFmpeg and MediaMTX.
