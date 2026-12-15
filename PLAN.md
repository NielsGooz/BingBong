# BingBong plan

Company web radio with a shared sound, a strict week plan and an intercom.
Runs in Docker on a Windows PC. The speaker on that PC plays through a browser page.

## Decisions

| Topic | Decision |
|---|---|
| Host | Docker Desktop on the Windows PC that has the speaker. A Linux box also works, without code changes. |
| Speaker | Edge in kiosk mode on `/speaker`. |
| Web server | nginx with the company certificate. A temporary self-signed certificate until then. |
| Week plan | Strict. While it is on, only the plan decides. An empty block is silence. To choose a station by hand, switch the plan off. |
| Pause | Stops the music for everyone and stays paused until someone resumes, also when a new block starts. Intercom, announcements and alarms still sound. |
| Users | Personal accounts with permissions per feature, see below. Listening needs no account. |
| Database | SQLite, one file inside the app. No separate database server. Holds accounts, stations, week plan and activity log. |
| Speech during the chime | Held, and played after the chime. |
| Voices | Only Piper voices cleared for commercial use. |

## Users and permissions

Listening and looking are open to everyone on the company network. Everything that others can hear or see needs an account.

| Permission | Allows |
|---|---|
| Music | Pause, resume, volume, choose a station or playlist while the plan is off |
| Sound | Equaliser and presets |
| Plan | Change the week plan, switch it on or off, manage stations and alarms |
| Library | Upload and delete music and sound effects |
| Effects | Play a sound effect or alarm now |
| Announce | Send a typed announcement |
| Intercom | Hold to talk |
| Users | Create accounts, set permissions, read the activity log |

- A user manager creates accounts. Nobody can register themselves.
- The server checks every command. Hiding a button is not the protection.
- The microphone stream is checked as well, at the moment MediaMTX accepts it.
- Taking a permission away or blocking a user works at once, also on open pages.
- The activity log records who did what and when. Intercom recordings are not kept.
- Intercom, effects and announcements have a maximum length and a waiting time per user, so one person cannot flood the speaker.
- A fresh install opens a first-time setup page, where the admin account is made. That page closes for good once an account exists.
- Until then, whoever opens the app first becomes admin. So do the setup right after installing.
- Passwords are stored hashed. Repeated wrong passwords lock the account for a while.

## Phases

Each phase ends with passing checks in `verify.sh` and a commit.

1. **Shared engine.** One file, engine, ffmpeg, MediaMTX, browser. `/speaker` page with real VU meters and pause. **STOP: listen, also on a locked iPhone.**
2. **Live console.** The console controls the engine: EQ, volume, presets, pause. Two browsers stay in sync.
   First-time setup, users, permissions and the activity log, in SQLite.
3. **Stations and plan.** Dutch streams in the engine, with drift correction. Strict week plan on the server. Now playing: station logo, artist, title, album cover.
4. **Sounds and own music.**
   - Sound effects: break bell, end of break, end of day, gong, alarm. Upload your own.
   - Alarms in the week plan, for example the break bell every workday at 10:00.
   - Music library: upload or copy files, make playlists such as "Christmas party".
   - A playlist works like a station: pick it by hand with the plan off, or put it in a plan block.
5. **Proof.** Status page, canary, test signal, kiosk view, OpenTelemetry.
6. **Announcements and intercom sound.** Piper and the FX chain. **STOP: WAV files at 0, 50 and 100.**
7. **Live push-to-talk.**
8. **More zones, MP3 stream, 24-hour soak.**

## Now playing: what is known

Measured on 2026-12-15 by reading the streams:

- All eight default stations send track text (ICY `StreamTitle`).
- NPO 1, 2 and 3FM also send the programme name between songs.
- Qmusic sends title and artist the other way around, and marks its advert at connect with `adw_ad='true'`.
- No station sends a logo. Logos are uploaded per station.
- Streams carry no album cover. The plan is to look it up by artist and title in the iTunes Search API.
  That sends the track name to Apple, nothing else. Results are cached. No match shows the station logo.

## Open questions

- Hostname on the company certificate.
- Does the speaker PC reach the internet directly, or through a proxy?
