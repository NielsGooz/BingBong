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
| Voices | Canora for Dutch and Kokoro for English, both Apache 2.0. They run on the server itself, without a graphics card. |

## Users and permissions

Listening and looking are open to everyone on the company network. Everything that others can hear or see needs an account.

| Permission | Allows |
|---|---|
| Music | Pause, resume, choose a station or playlist while the plan is off |
| Volume | The volume knob and nothing else |
| Sound | Equaliser and presets |
| Plan | Change the week plan, switch it on or off, manage stations and alarms |
| Library | Upload and delete music and sound effects |
| Effects | Play a sound effect or alarm now |
| Announce | Send a typed announcement |
| Intercom | Hold to talk |
| Users | Create accounts, set permissions, read the activity log |

- A user manager creates accounts. Nobody can register themselves.
- The server checks every command. Hiding a button is not the protection.
- The microphone is checked as well, at the moment its connection opens.
- Taking a permission away or blocking a user works at once, also on open pages.
- The activity log records who did what and when. Intercom recordings are not kept.
- Intercom, effects and announcements have a maximum length and a waiting time per user, so one person cannot flood the speaker.
- A fresh install opens a first-time setup page, where the admin account is made. That page closes for good once an account exists.
- Until then, whoever opens the app first becomes admin. So do the setup right after installing.
- Passwords are stored hashed. Repeated wrong passwords lock the account for a while.

## Phases

Each phase ends with passing checks in `verify.sh` and a commit.

1. **Shared engine.** One file, engine, ffmpeg, MediaMTX, browser. `/speaker` page with real VU meters and pause. **STOP: listen, also on a locked iPhone.**
2. **Live console.** The console controls the engine: stations, strict week plan, EQ, volume, presets, pause. Two browsers stay in sync.
   First-time setup, users, permissions and the activity log, in SQLite. Done on 2026-12-15.
3. **Now playing.** Drift correction for streams that run for days. Station logo, artist, title, album cover.
   Done on 2026-12-15.
4. **Sounds and own music.**
   - Sound effects: break bell, end of break, end of day, gong, alarm. Upload your own.
   - Alarms in the week plan, for example the break bell every workday at 10:00.
   - Music library: upload files, make playlists such as "Christmas party".
   - A playlist works like a station: pick it by hand with the plan off, or put it in a plan block.
   - Done on 2026-12-15.
5. **Proof.** Status page, canary, test signal, kiosk view, OpenTelemetry.
6. **Intercom.** Live push-to-talk through the FX chain. WAV files at 0, 50 and 100. Done on 2026-12-16.
7. **Announcements.** Typed text, spoken through the same FX chain. Done on 2026-12-16.
8. **More zones, MP3 stream, 24-hour soak.**

## Now playing: what is known

Measured on 2026-12-15 by reading the streams:

- All eight default stations send track text (ICY `StreamTitle`).
- NPO 1, 2 and 3FM also send the programme name between songs.
- Qmusic sends title and artist the other way around, and marks its advert at connect with `adw_ad='true'`.
- ffmpeg reports the text at the place in the stream where it changes, so one connection per station is enough.
  The engine holds the text back until the sound of that place is played.
- Text that starts with the station name is a programme. Anything else with a dash is "Artist - Title".
- Qmusic and Sky Radio play an advert of about 25 s at every connect. No track is shown during that time.
- No station sends a logo. Logos are uploaded per station.
- Streams carry no album cover. The API looks it up by artist and title in the iTunes Search API.
  That sends the track name to Apple, nothing else. Results are cached in memory. No match shows the station logo.
  Of 26 songs sent in 15 minutes by the eight stations, 25 were found. The lookup also shows which way around a station writes.

## Sounds and own music: what was decided

- A playlist is a station with the address `playlist:`, so the dial, the week plan and the logos need nothing special.
- Every upload is opened by ffmpeg in the engine, with local files and sound formats only. What ffmpeg cannot play is refused.
- Own music is brought to -12 LUFS, by 12 dB at most. Five Dutch stations measured between -9.9 and -13.7 LUFS on 2026-12-15.
- Effects last 30 s at most and play one at a time. The music goes down 14 dB under them.
- After an effect the same person waits for its length plus 10 s.
- Alarms have their own switch. They ring with the plan off and during a pause, once per minute, and try for 2 minutes when another effect plays.
- An alarm whose minute passed while the server was off is not made up for later.
- "Next song" is allowed while the plan is on: the playlist stays what was planned.
- Not made: changing the order of songs, changing a title, covers from inside the file, and reading a folder on the server.

## Intercom: what was decided

- The microphone goes over a WebSocket to the API and from there to the engine, not over WHIP to MediaMTX as first planned.
  So it passes the same permission check as every command, nothing can publish to MediaMTX from outside, and there is no extra ffmpeg to start.
- The channel opens after the button is held for 0.12 s, because a shorter press is a mistake. What was said in that time is kept.
- Speech is played 1.25 s after the chime starts, so a message is always heard a little later than it was spoken.
- The sound of the talker's own device is muted until the message is over.
- One talker at a time. A message is one minute at most, and the same person waits 5 s after it.
- A person goes before a sound effect. An effect or alarm that plays is stopped, an alarm that comes up during a message rings after it.
- The slider belongs to the talker and goes along with each message.
- A gate closes 14 dB below the voice. Without it a speaker in the same room makes the message go round.
  Measured: it stays away while the speaker is at least 12 dB softer than the voice at the microphone. From about 7 dB it goes round
  until the talker lets go. So do not talk right beside the speaker. If that is needed, play the message only after the button is released.
- Every screen shows the account name of who talks, also `/speaker`, which needs no account.
- User managers got the new permission. They decide who else may talk.

Measured on 2026-12-16 with test browsers and the server on one PC: from pressing the button to the chime on another device
353 ms as median, 428 ms at worst. That includes the 0.12 s of holding.

The first press of a visit also opens the microphone, which took up to 0.7 s on a slow computer. The chime does not wait for that when the
microphone was allowed before. The very first time, the browser asks for permission, and then nothing sounds until the answer.

## Announcements: what was decided

- Canora instead of Piper: its makers measured 4.2 out of 5 for naturalness against 3.7 for the best Dutch Piper voice, with an automatic measure.
  It is a young project, so the image holds one fixed version of every file, checked by its checksum.
- The container `tts` has no internet and no open port. Only the API reaches it. Texts are never sent to anyone.
- The voice is made while the sender waits, so a problem is known at once. 17 s of speech took 3.3 s on the test PC.
  GitHub's small computers are about five times slower: a message of 6 s started after 8.1 s there, and after 1.6 s on the test PC.
- 300 characters at most, three announcements a minute per person, ten waiting at most. Anyone who may announce can stop one.
- An announcement waits while someone talks. One that could not play within five minutes is dropped. A restart of the API empties the list.
- The text is in the activity log.
- Known limits: English is made with a simpler table of sounds than Kokoro's own tool uses, so a rare word can sound odd.
  English words in a Dutch text are read the Dutch way.

## Images: what was decided

- BingBong stays five containers instead of one. An update or a crash of one part leaves the music playing, and the voices have no internet.
Installing is one file and one setting either way. `compose.override.yaml` holds what is only for building.
A commit that passed on a branch is not checked again on `main`.

GitHub builds four images after every push to `main` that passes the checks: engine, api, web and tts. MediaMTX stays the maker's own image.
- The settings of MediaMTX are inside `compose.yaml`, so that file and `.env` are a complete installation.
- `latest` moves only after the published images started in an empty folder and the sound stream arrived.
- GitHub runs the whole `./verify.sh` after every push, also on branches. The repository is public, so it only uses GitHub's own runners.

## Clocks

A station's clock and ours are never equal. The engine keeps 2 s of each stream in hand and plays up to 0.2 % faster or
slower to stay there. That is 3.5 cents at most, which nobody hears. Files have no clock, so they play unchanged.

## Open questions

- Hostname on the company certificate.
- Does the speaker PC reach the internet directly, or through a proxy?
