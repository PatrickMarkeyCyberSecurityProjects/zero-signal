# ZERO//SIGNAL

**Your music. Your focus. Your command center.**

ZERO//SIGNAL is an AI-powered desktop music companion for Windows that combines real-time audio
visualization, natural language music controls and personalized listening experiences inside a
futuristic cybersecurity-inspired interface.

![ZERO//SIGNAL playing a track, with the visualizer, now-playing deck and AI terminal](docs/screenshots/cyan.png)

## Features

- **Real-time audio-reactive visualizations** powered by the projectM (MilkDrop) engine and driven by what Apple Music is actually playing.
- **Apple Music integration**: artwork, track details, playback controls and queueing through the official Apple Music app.
- **AI-powered music discovery**: ask for a mood, a genre or "more like this" and it finds and plays it.
- **Natural language playback controls** from a built-in command terminal.
- **Focus and productivity listening sessions** with five modes: Focus, Flow, Energy, Chill and Discover.
- **Thousands of visualization presets** with favourites, automatic rotation and smooth blends.
- **Customizable themes**: cyan, emerald, amber and crimson.
- **Lightweight, resizable desktop interface** with an always-on-top option, made to sit on a second monitor.

## Screenshots

![Live visualization and the AI terminal building a listening session](docs/demo.gif)

| Emerald | Crimson | Amber |
|---|---|---|
| ![Emerald theme](docs/screenshots/emerald.png) | ![Crimson theme](docs/screenshots/crimson.png) | ![Amber theme](docs/screenshots/amber.png) |

## Getting Started

### Requirements

- Windows 11 (developed and tested on Windows 11; Windows 10 is untested)
- The [Apple Music app](https://apps.microsoft.com/detail/9pfhdd62mxs1) from the Microsoft Store, with an Apple Music subscription
- [.NET 11 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0) (x64)
- For the AI terminal (optional): [Claude Code](https://claude.com/claude-code), installed and signed in

### Install

1. Download `ZeroSignal-v1.0.0-win-x64.zip` from the [latest release](../../releases/latest) and unzip it anywhere.
2. Download the visualization presets (one time, about 115 MB once unpacked). In the unzipped folder, right-click
   `Get-Presets.ps1` and choose **Run with PowerShell**, or run:

   ```
   powershell -ExecutionPolicy Bypass -File Get-Presets.ps1
   ```

3. Open Apple Music, then start `ZeroSignal.exe`.

The app is not code-signed, so Windows SmartScreen may ask you to confirm the first launch
(**More info**, then **Run anyway**).

### Optional: your library and recommendations

Playback, search and the visualizer work straight away. To let the AI use your Apple Music library,
playlists and recommendations, install [uv](https://docs.astral.sh/uv/) and sign in once:

```
uvx applemusic-mcp login
```

## Example Commands

Type these into the terminal at the bottom of the window:

```
play music for deep focus
start a cybersecurity-inspired listening session
discover new atmospheric electronic artists
create a productivity playlist
play music similar to the current track
```

Quick commands run instantly without the AI:

```
song daft punk derezzed      album tron legacy       add m83 midnight city
pause   play   next   prev   shuffle   repeat        seek 1:30
mode focus                   theme emerald           preset next
help
```

## Good to know

- **Playback stays in Apple Music.** ZERO//SIGNAL controls the official app; it never decodes, stores or redistributes music.
- **Private by design.** Only Apple Music's audio is captured, it is used in memory for the visualizer and never recorded. No account details are stored by the app.
- **English Apple Music only, for now.** Playing or queueing a specific song relies on Apple Music's English menu labels.
- Opening a song briefly brings the Apple Music window forward before focus returns to what you were doing.

Architecture, security review and test results are in [docs/TECHNICAL.md](docs/TECHNICAL.md).

## Build from source

Requires the .NET 11 SDK, git, and Visual Studio with the C++ desktop workload (to compile projectM).

```
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

## License and credits

ZERO//SIGNAL is released under the [MIT License](LICENSE). Third-party components keep their own
licenses: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Built on [projectM](https://github.com/projectM-visualizer/projectm), with an interface inspired by
[eDEX-UI](https://github.com/GitSquared/edex-ui). This is an independent project and is not
affiliated with Apple Inc. Apple Music is a trademark of Apple Inc.
