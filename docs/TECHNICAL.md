# ZERO//SIGNAL technical notes

Architecture, design decisions, security review and validation results for v1.0.0.
For installation and everyday use see the [README](../README.md).

![ZERO//SIGNAL](screenshots/cyan.png)

## Build

```
dist\ZeroSignal\ZeroSignal.exe
```

Rebuild everything (fetches presets and compiles projectM if they are missing):

```
powershell -ExecutionPolicy Bypass -File scripts\build.ps1                 # working build in dist\
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Release 1.0.0  # kept release in release\
```

`--profile <name>` starts a separate instance with its own settings, history and tool pipe
(used for validation so tests never touch the everyday profile).

Requirements: Windows 11 (Windows 10 is untested), the Apple Music app from the
Microsoft Store, .NET 11 runtime, WebView2 runtime (ships with Windows 11). For the AI terminal:
Claude Code CLI, signed in. Building projectM needs Visual Studio with the C++ desktop workload.

## Layout

| Panel | Contents |
|---|---|
| Left | Apple Music link state, audio tap, AI engine state, live spectrum and levels, preset info, measured FPS / frame time / CPU / GPU / memory |
| Centre | projectM visualizer; previous, next, favourite, auto rotation, favourites only, hold time, blend time, FPS limit |
| Right | Artwork, track, artist, album, progress (click to seek), shuffle / previous / play / next / repeat, listening mode |
| Bottom | AI terminal with command history (up / down), listening mode buttons |

Title bar: four themes (cyan, emerald, amber, crimson), PIN (always on top), window controls.
Double-click the visualizer for the next preset. The window is frameless but resizes from every edge.

## Terminal

Instant, literal commands:

```
song <title artist>      album <name>         add <title artist>
play  pause  next  prev  shuffle  repeat      seek <m:ss | seconds | 50%>
mode focus|flow|energy|chill|discover
preset next|prev|fav|favs|auto|lock|find <text>
theme <name>   fps <10-165>   rotate <sec>   transition <sec>   top on|off   design a|b|c
status   history   reset   abort   clear   signin   help
```

Anything else goes to the AI DJ: `play something like Tycho but darker`, `build a 10 track
synthwave set`, `what should I hear next`. Esc aborts a running request.

Listening modes steer what the AI selects and set the visualizer pacing (hold time, beat cuts).

## How it works

```
Apple Music app ──(audio of AMPLibraryAgent.exe only, WASAPI process loopback)──▶ ring buffer ──▶ projectM (OpenGL)
       ▲   │                                                                          └────────▶ FFT ──▶ spectrum panel
       │   └─(System Media Transport Controls)──▶ now playing, artwork, play/pause/next/previous
       └────(music:// links + UI Automation)──── play a song or album, add to queue, seek, shuffle, repeat

AI terminal ──▶ Claude Code CLI (headless) ──MCP──▶ ZeroSignal.exe --mcp ──named pipe──▶ the running app's tools
                                           └─MCP──▶ applemusic-mcp (library, playlists, recommendations; needs sign-in)
```

- **Host**: .NET 11 Windows Forms shell. The interface is HTML/CSS/JS in WebView2; the visualizer is a
  native OpenGL 3.3 child window placed over the centre viewport.
- **Playback stays in Apple Music.** The app never decodes, plays or stores music. It opens content
  with Apple Music's own `music://` links and presses Apple Music's own buttons and menu items through
  Windows UI Automation (the accessibility interface), including the track menu's `Play`, `Play Next`
  and `Add to Queue`, so queues are Apple Music's native queue.
- **AI engine**: the locally installed Claude Code CLI in headless mode, on your existing sign-in. No
  API key is stored. It is locked down to no built-in tools (no shell, no file access) and two MCP
  servers. Catalog search uses Apple's public iTunes Search API, so search and playback work without
  any account setup.
- **Local data**: settings and a listening log (title, artist, time, mode) in `%APPDATA%\ZeroSignal`.
  The log is what the AI uses to personalise before the Apple Music API is signed in.

## Audio capture, privacy and content protection

- Capture uses the Windows Application Loopback API aimed at **one process**. Probing showed Apple
  Music renders sound from its helper `AMPLibraryAgent.exe`, not `AppleMusic.exe` (a loopback on
  `AppleMusic.exe` returns digital silence), so the helper is the target. No other application is
  captured, and the system mix is never used.
- Samples live in a 0.7 second in-memory ring that is continuously overwritten. Nothing is written
  to disk or sent anywhere.
- **Finding on protected audio:** Apple Music's output is *not* silenced for process loopback on this
  machine (Apple Music 1.1795, Windows 11 build 26300): the loopback peak matched the Windows session
  meter. No content protection is bypassed; the app reads the same post-decode audio Windows already
  mixes for the speakers. If a future Apple Music or Windows update flags the stream as protected, the
  loopback will return silence and the app will show `NO SIGNAL`.
- **Nothing is simulated.** With no signal the spectrum is empty, projectM receives no samples, and
  the visualizer drops to a 15 fps standby (shown as `STANDBY`). Presets still drift on their own
  clock, which is how MilkDrop presets behave without audio.

## Security

**AI tool permissions.** The Claude CLI is started per request with `--tools ""` (no shell, file,
web or other built-in tools), `--strict-mcp-config` (none of your other MCP servers load) and an
explicit allow-list: this app's tools plus four Apple Music tools (`catalog`, `discover`, `library`,
`playlist`). The Apple Music server's `config` tool (sign-out, credential reset) and its `playback`
and `queue` tools are denied outright. No permission-bypass mode is used.

**Prompt injection.** Track titles, playlist names and descriptions come from the internet and are
read by the model, so they are treated as hostile:

- The app's own tools can only do low-impact things (play, queue, transport, mode, preset). `play`
  and `queue` accept only `music.apple.com` links, which are rebuilt into `music://` links before
  being opened, so a tool call cannot launch anything else.
- Library-changing calls are vetted by a deterministic guard, not by the model: a Claude Code
  `PreToolUse` hook (`ZeroSignal.exe --guard`) blocks any Apple Music action containing delete,
  remove, clear, reset or logout unless **your own typed request** contained a delete/remove word.
  That signal travels in an environment variable that tool results cannot change, and the guard
  fails closed if it cannot read a call. Verified: "erase the playlist …" was blocked and the
  playlist survived; "delete the playlist …" removed it.
- Remaining exposure: injected text could still make the model play or queue something, switch mode
  or preset, or create or add to a playlist. Those are visible and reversible.

**Credentials.** The app stores none. Claude authentication stays in the Claude CLI's own store;
Apple Music tokens stay in `applemusic-mcp`'s folders (`~\.config\applemusic-mcp`,
`~\.applemusic-mcp`), readable only by your account, SYSTEM and Administrators. The files the app
writes (`settings.json`, `history.jsonl`, `ai\mcp.json`, `ai\system-prompt.txt`,
`ai\guard-settings.json`) contain no tokens.

**What is recorded.**

- Audio: never. Samples exist only in the 0.7 s in-memory ring.
- Screen: never in normal use. The only capture code is the `--shot` test hook, which uses
  `PrintWindow` on the app's own window and cannot include other applications.
- Listening log: title, artist, album, time and mode per track, in `%APPDATA%\ZeroSignal\history.jsonl`.
- AI conversations: the Claude CLI keeps its usual local session transcripts (under
  `~\.claude\projects\…ZeroSignal-ai`) so a conversation can continue; they include whatever the
  DJ looked up, including library data. `reset` starts a fresh conversation.
- Network: the app itself calls only Apple's public iTunes Search API (search terms). Everything
  else goes through the Claude CLI and `applemusic-mcp`.

**Dependencies** (scanned at release): NuGet packages pinned and clean per
`dotnet list package --vulnerable --include-transitive`; `applemusic-mcp` 0.24.1 and its 42 pinned
dependencies clean per `pip-audit`. libprojectM 4.1.8 and GLEW 2.3.1 are current releases built
from source; there is no automated advisory feed for them here, so they were not scanned.

## Reference study and licensing

| Component | How it is used | Licence |
|---|---|---|
| [eDEX-UI](https://github.com/GitSquared/edex-ui) | Visual inspiration only (thin rules, tick-marked panel titles, angled tabs, monochrome themes). Archived since 2021, Electron, GPL-3.0. **No code, fonts or assets are used**; its United Sans font is proprietary, so the UI uses Cascadia Mono, which ships with Windows. | n/a |
| [libprojectM](https://github.com/projectM-visualizer/projectm) 4.1.8 | The actual engine, built unmodified from the release tag by `scripts/build-projectm.ps1` and **dynamically linked** (`projectM-4.dll`). | LGPL-2.1 |
| GLEW | OpenGL loader projectM 4.1 requires on Windows (`glew32.dll`). | BSD / MIT |
| [Cream of the Crop presets](https://github.com/projectM-visualizer/presets-cream-of-the-crop) and texture pack | Fetched to `presets\` by `scripts/Get-Presets.ps1`, not bundled. 9,791 presets; 181 with crude titles are skipped. | No formal licence; treated as public domain by the projectM team (see its LICENSE.md) |
| WebView2, .NET | Runtime | Microsoft |
| [applemusic-mcp](https://github.com/epheterson/applemusic-mcp) | Optional Apple Music API access for the AI | MIT |

Licence texts ship in the `licenses` folder; see [THIRD-PARTY-NOTICES](../THIRD-PARTY-NOTICES.md). Because projectM is
linked dynamically and built from an unmodified tag, the LGPL relinking requirement is met by
replacing the DLL.

projectM integration options considered: native library (chosen: real engine, about 1 ms per frame),
projectM compiled to WebAssembly (would need the Emscripten toolchain and gives up native speed), and
Butterchurn (a separate JavaScript reimplementation, not projectM).

## The three prototypes

All three are real layouts of the running app (`design a|b|c`), measured at 1280×760 with the same
preset and the same track playing, 60 fps limit, RTX 4080 SUPER.

| | A · Tron Grid | **B · Monolith (selected)** | C · Blade |
|---|---|---|---|
| Idea | Closest to eDEX-UI: boxed panels, full-width terminal | Full-height rails with hairline dividers, terminal under the visualizer | Slim telemetry rail, wide artwork deck, chamfered panels |
| Visualizer area | 714×432 | **778×458 (+15%)** | 724×430 |
| Left rail at this size | Sheds rows to fit | Shows everything | Truncates labels |
| CPU / GPU (in-app, before tuning) | 3.3% / 4.2% | 3.0% / 4.1% | 3.2% / 4.2% |
| Chrome | Medium | Least | Most |

B was selected: the visualizer is the centrepiece and B gives it the most room, it is the only one
whose status panels fit without truncation in a compact window, and it is the most minimal. Resource
use is the same within noise because the cost is the visualizer, not the chrome. Screenshots are in
[`prototypes/`](prototypes).

## Measured cost (layout B, 1280×760, 8-thread CPU, RTX 4080 SUPER)

| State | CPU | Private memory | Notes |
|---|---|---|---|
| Music paused (standby, 15 fps) | 0.8% of the machine (6% of one core) | 345 MB | |
| Playing, 60 fps | 2.2% of the machine (17% of one core) | 382 MB | about 1.0 ms per frame, GPU about 4% |
| Playing, 30 fps | about 1% of the machine (in-app readout) | | GPU about 2% |

About 190 MB of the memory is WebView2's fixed footprint. `scripts/profile.ps1` reproduces the
numbers. Rendering stops entirely while the window is minimised.

## Validation (v1.0.0)

Run against the live Apple Music app on this machine, using the release build in an isolated
`--profile`.

| Area | Result |
|---|---|
| Authenticated Apple Music API | Pass. Status reports signed in; recently played returned 50 items, recommendations returned personalised picks. Heavy rotation returned 0 items (the API had no data for it). |
| Playlist management | Pass on a throwaway playlist: create, add two songs, rename, delete, each confirmed by a follow-up read. Adding by playlist name failed and the DJ retried by id; renaming by id failed and worked by name. |
| Personalised AI DJ commands | Pass. Library-based focus picks; "play one track that fits energy mode" set the mode, searched, and played in about 7 s. |
| projectM reacts to Apple Music | Pass. With a probe preset whose image changes only with the audio bands, consecutive frames differed by about 50 (of 255) while Apple Music played, and by 0.00 once paused. |
| Capture limited to Apple Music | Pass. While another process played a loud alarm (loopback peak 0.36 on that process), the app reported `signal none` and the probe image matched a no-audio control run. |
| Playback controls | Pass. Play a song, play an album, add to queue (seen in Apple Music's queue), next, previous, pause, resume, seek, shuffle, repeat. |
| Deletion guard | Pass. "erase the playlist" blocked before reaching Apple; "delete the playlist" allowed. |
| Stability | Pass. 6 minutes of continuous playback with a preset change every 5 s (about 70 loads): no crash, no failed preset, handles steady near 1,320, threads near 31. |
| Memory | Host process rose from 171 MB to about 200 MB in the first three minutes and stayed flat; total with the interface processes settled near 410 MB. |
| CPU | 1.1 to 1.7% of the machine during the soak at 60 fps; about 0.8% paused. |
| Interface | Four themes, always on top, FPS limits (30 and 60 measured), window sizes 760×480 to 1800×1000. |
| Dependency scan | NuGet and `applemusic-mcp` dependencies: no known vulnerabilities. Native libraries not scanned (see Security). |

Before any audio has been fed, projectM's band values idle near 1.0 with a slight drift (measured
in the control run); after real audio stops they fall to zero. That is the engine's own start-up
state, not input from this app.

## Limitations

- UI Automation depends on Apple Music's current control ids and **English** menu labels; an Apple
  Music update or another display language can break song-level play and queueing (album play uses
  ids only).
- Opening content makes the Apple Music window come forward for a moment. Focus is handed straight
  back and the window is re-minimised or sent behind, but the flash is visible. If Apple Music is
  the window you are using, it is left alone.
- Apple Music exposes no media session until something has played since it was launched, and drops
  it when playback stops; the deck shows `NO TRACK` in that state. Seek, shuffle and repeat are not
  in the media session at all, so they go through UI Automation.
- Queueing costs 1 to 3 seconds per song; albums and playlists can be played but not appended.
- Asking to play the song that is already playing reports a failure (its menu offers Pause, not
  Play); playback simply continues.
- Catalog search is fixed to the US storefront.
- Each AI request starts the Claude CLI and its MCP servers, so answers take several seconds.
- The deletion guard keys on the words delete, remove, unfavourite, unlove and "clear out" in your
  request; other phrasings ("erase", "get rid of") are refused and you are asked to rephrase.
- Prompt injection can still trigger low-impact, reversible actions (see Security).
- The Apple Music API session comes from a browser sign-in and will eventually expire; run
  `uvx applemusic-mcp login` again when `status` reports sign-in required.
- Not tested: a second monitor (only one display is attached), other DPI scales, Apple Music signed
  out or without a subscription, multi-hour runs.
