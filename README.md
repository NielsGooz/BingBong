# BingBong

[![CI](https://github.com/NielsGooz/BingBong/actions/workflows/ci.yml/badge.svg)](https://github.com/NielsGooz/BingBong/actions/workflows/ci.yml)

Self-hosted radio for the whole company, with a week plan, a live equaliser and an intercom that sounds gloriously terrible.

![The BingBong console with the song, the album cover and the station on the display](docs/console.png)

The goal: everyone on the network hears the same sound. The speaker in the canteen plays it from a browser page, and anyone with permission can change the station, plan the week, ring the break bell, or hold the red button and make an announcement.

> [!IMPORTANT]
> BingBong is in early development. Radio, own music, sound effects, week plan, equaliser, intercom, announcements and accounts are shared by everyone. See [Status](#status).

## Features

- Real radio streams, the same sound on every device. Eight Dutch stations are included, and you can add your own.
- Song, artist and album cover on every screen, in step with the sound. Each station can have its own logo.
- A strict week plan. Drag blocks to plan stations per day. An empty block is silence.
- Your own music in playlists, for example for the company party. A playlist works like a station: pick it by hand or plan it.
- Sound effects on big keys: break bell, gong, alarm, or sounds you upload. The music gets softer while they play.
- Alarms at a fixed time, such as the break bell every workday at 10:00. They ring even while the music is paused.
- An intercom: hold the red button and talk to everyone, after a bing-bong chime. The music goes down and every screen shows who talks.
- Type an announcement and a natural voice reads it to everyone, in Dutch or English. The voices run on your own server.
- A "Shittiness" slider for both, from office lobby (0) to train station in a storm (100).
- A 10-band equaliser with shared presets, volume and pause.
- Accounts made in the app, with permissions per feature and an activity log. Listening needs no account.
- VU meters with real needle behaviour, driven by the sound engine.
- Works with mouse, touch and keyboard, on a desktop or a phone.

**Planned**

- A status page that proves the sound really plays.

[PLAN.md](PLAN.md) has the phases and the decisions behind them.

| Hold to talk | Sound effects on a phone | Week plan on a phone |
|---|---|---|
| ![The console turns red while someone talks](docs/talking.png) | <img src="docs/phone-effects.png" alt="The sound effect keys on a phone" width="260"> | <img src="docs/phone-week.png" alt="The week plan on a phone" width="260"> |

## Status

| Part | State |
|---|---|
| Radio, equaliser, volume, pause | Works for everyone at once. A change is heard in about 0.2 s. |
| Song, artist, cover, station logo | Works with stations that send track text. All eight included stations do. |
| Own music and playlists | Works. Files are brought to the same loudness as the radio. |
| Sound effects and alarms | Work. An effect is heard in about 0.2 s. |
| Week plan | Works. The server follows it, also when no console is open. |
| Accounts, permissions, activity log | Works. The server checks every command. |
| Intercom | Works. The chime is heard about 0.4 s after you press, and your words follow right after it. |
| Typed announcements | Work. A short text is heard in about 2 s on a fast PC, and in up to 10 s on a small server. Two Dutch and two English voices. |
| Long runs | The engine corrects for stations with a slightly different clock. A 24-hour test is still to come. |

## Run the server

You need Docker with Compose 2.23.1 or newer. The server runs on Linux, or on Windows with Docker Desktop. The images are for Intel and AMD computers. Keep 10 GB of disk space and 2 GB of memory free for them.

1. Put [`compose.yaml`](compose.yaml) in an empty folder. You do not need the rest of the code.
2. Make a file `.env` beside it, with the network address of the computer:

   ```sh
   LAN_IP=192.168.1.10
   ```

   [`.env.example`](.env.example) lists the other settings.
3. Start it:

   ```sh
   docker compose up -d
   ```

4. Open `https://<address>` and make the admin account. Do this right away: until then, whoever opens the page first becomes the admin.
5. Open `http://<address>/speaker` on the computer that has the speaker.

A fresh install is silent. Choose a station, or fill the week plan and switch it on.

![The speaker page with live VU meters](docs/speaker.png)

Browsers wait for a click before they play sound. To start the speaker by itself on Windows, use Edge with this command:

```powershell
start msedge "--kiosk http://<address>/speaker --edge-kiosk-type=fullscreen --autoplay-policy=no-user-gesture-required"
```

**With Portainer.** Choose **Stacks**, **Add stack**, and name it `bingbong`. Paste [`compose.yaml`](compose.yaml) in the web editor. Under **Environment variables** add `LAN_IP` with the address of the server, and click **Deploy the stack**. Other settings from [`.env.example`](.env.example) go in the same place. You do not make a `.env` or `stack.env` file: Portainer does that. To update, open the stack, click **Update the stack** and switch on pulling the images again.

**From your own fork.** A fork is useful when your company wants to change BingBong, or decide itself when to update.

1. Fork the repository and switch on the workflows under **Actions**. Every push to `main` in your fork is then checked, and its images are published under your own name.
2. In Portainer, choose **Repository** instead of the web editor. Fill in the address of your fork, `refs/heads/main`, and the compose path `compose.yaml`.
3. Add `LAN_IP` as above, and `BINGBONG_IMAGES=ghcr.io/<owner>` with the name of the fork's owner in small letters. Without it, you get the images of this repository.
4. New packages on GitHub can start as private. Make the four `bingbong` packages public, or add ghcr.io with a login under **Registries** in Portainer.

A fork of a public repository is public too. Keep addresses, certificates and passwords out of it, and put them in Portainer.

**With a `stack.env` file.** Docker Compose itself only reads `.env`. For another name, add it to each command: `docker compose --env-file stack.env up -d`.

**Updating.** Back up first, then run `docker compose pull` and `docker compose up -d`. Every version is also published under its full commit number. To stay on one, put `BINGBONG_VERSION=<commit>` in `.env`. The database only moves forward, so going back to an older version needs the backup.

**HTTPS.** Listening works over plain HTTP at `http://<address>/speaker`. The console needs HTTPS, because browsers only allow a microphone over HTTPS. Put your certificate in `deploy/certs` as `tls.crt` and `tls.key`. Without one, BingBong makes a temporary certificate and browsers show a warning.

**Behind your own proxy.** See [below](#behind-your-own-proxy).

**Accounts.** The admin adds other people under their own name, then **Users**. Each person gets only the permissions they need: music, volume, sound, week plan, library, effects, intercom, announce or users. Taking one away works at once.

![The admin gives each person their own permissions](docs/users.png)

**Logos.** Click **Edit stations**, then the coloured tile of a station, and choose a picture. Any picture your browser can open works.

**Your own music.** Click **Edit music and sounds** next to the effect keys. Upload files there, up to 300 MB each, and make a playlist. MP3, M4A, FLAC, Ogg, Opus, WAV, AAC, WMA and AIFF work. Title and artist come from the tags in the file, or from a name like `Artist - Title.mp3`. Together the files can take 20 GB. Change that with `LIBRARY_GB` in `.env`.

![The library with a playlist open](docs/library.png)

**Alarms.** Click **Alarms** above the week plan, then choose a time, a sound and the days. An alarm works on its own, also when the week plan is off.

**Album covers.** The server looks covers up in Apple's iTunes Search and sends only the artist and title. Your browsers get the cover from your own server. To switch this off, put `COVERS=` in `.env`.

**Backup.** Accounts, stations, logos, week plan and log are in the Docker volume `bingbong_api-data`. Uploaded music and sounds are in `bingbong_library`. Copy both together, and stop the `api` service before you do.

**Ports.** Open TCP 80 and 443, plus TCP and UDP 8189 for the sound. `HTTP_PORT`, `HTTPS_PORT` and `RTC_PORT` in `.env` change them. BingBong is made for a local network. Do not put it on the internet.

## Behind your own proxy

Your proxy handles the name and the certificate. BingBong stays on other ports, so nothing clashes when both run on one server.

1. Put this in `.env`, beside [`compose.yaml`](compose.yaml), or in the environment variables of your stack in Portainer:

   ```sh
   # The address of the Docker server, as listeners reach it
   LAN_IP=192.168.1.10
   HTTP_PORT=8080
   HTTPS_PORT=8443
   ```

2. Start it with `docker compose up -d`.
3. Add [`deploy/proxy/bingbong.conf`](deploy/proxy/bingbong.conf) to your nginx and change the four marked lines. Then run `nginx -t` and `nginx -s reload`.
4. Let every listener reach the Docker server on **port 8189, TCP and UDP**. The sound goes there directly, because WebRTC does not pass through a web proxy. If the page works but stays silent, look here first.
5. Open `https://<your name>` and make the admin account right away. The speaker page is `https://<your name>/speaker`.

Another proxy works too, if it does these things:

| What | Why |
|---|---|
| Send everything to `https://<server>:8443` and accept its temporary certificate | Plain HTTP on 8080 only carries listening, and sends the rest back to HTTPS. |
| Keep the `Host` header that the browser sent | The intercom only opens for its own address. |
| Allow WebSockets, also quiet ones | Live state and the microphone. |
| Allow requests of 300 MB | Music uploads. |
| Give BingBong a name of its own, such as `bingbong.example.com` | It does not work under a path such as `example.com/bingbong`. |

Do not put a login page of the proxy in front of `/speaker` or `/live`, or the speaker stops when that login ends.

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
  api -- uploads --> files[(Music and sounds)]
  files --> engine
```

- The **engine** does all mixing and sound processing in frames of 20 ms. It keeps playing while the API restarts.
- **MediaMTX** sends the sound to every browser with low delay.
- The **API** keeps accounts, stations and the week plan, and looks up album covers. It checks every command and tells the engine what to play.
- **nginx** serves the Next.js console and handles HTTPS.

## Development

| Command | What it does |
|---|---|
| `dotnet test engine.tests -c Release` | Tests the sound processing |
| `dotnet test api.tests` | Tests accounts, permissions, the week plan, the library and alarms |
| `pnpm --dir web test` | Tests the week plan and equaliser logic of the console |
| `pnpm --dir web dev` | Starts the console on http://localhost:3000, connected to the server on this computer |
| `docker compose up -d --build` | Builds the images from your own copy of the code and starts them |
| `./verify.sh` | Runs everything, including the containers and the browser tests. Needs about 10 GB of free disk space |

You need [Node.js](https://nodejs.org) 24 and [pnpm](https://pnpm.io) 10. Run `pnpm --dir web install` first. The browser tests use the installed Edge, plus WebKit, which `verify.sh` downloads once. For Playwright's own Chromium, run `pnpm --dir web exec playwright install chromium` once and start `CHANNEL= ./verify.sh`.

The engine and the API need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Read [CLAUDE.md](CLAUDE.md) for the rules of the audio thread before you change it.

## Music rights

BingBong does not include any music. The built-in sound effects are calculated by its own code, so they are free to use. Playing radio or your own music files at work usually needs a licence. In the Netherlands that is Buma/Stemra and Sena. Station names, logos and album covers belong to their owners, and BingBong is not connected to them. The song and cover in the pictures above are invented.

## License

[MIT](LICENSE). Tools that BingBong runs next to its own code keep their own licences, such as FFmpeg and MediaMTX.
