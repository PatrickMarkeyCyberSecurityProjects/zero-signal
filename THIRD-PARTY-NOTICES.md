# Third-party notices

ZERO//SIGNAL is an independent project. It is not affiliated with, endorsed by or sponsored by
Apple Inc., Anthropic, the projectM team or the eDEX-UI project. Apple Music is a trademark of
Apple Inc.

## Included in the Windows release

| Component | Version | Licence | Text |
|---|---|---|---|
| [libprojectM](https://github.com/projectM-visualizer/projectm) (`projectM-4.dll`, `projectM-4-playlist.dll`) | 4.1.8 | LGPL-2.1 | `licenses/projectM-LGPL-2.1.txt` |
| [GLEW](https://github.com/nigels-com/glew) (`glew32.dll`) | 2.3.1 | Modified BSD / MIT | `licenses/GLEW.txt` |
| [Microsoft WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2) | 1.0.4402.50 | Microsoft (BSD-style) | `licenses/WebView2.txt` |
| [System.Diagnostics.PerformanceCounter](https://www.nuget.org/packages/System.Diagnostics.PerformanceCounter) and the .NET Windows SDK projections | 11.0.1 | MIT | `licenses/dotnet-MIT.txt` |

### libprojectM (LGPL-2.1)

libprojectM is used unmodified and linked dynamically. The DLLs in the release are built from the
upstream `v4.1.8` tag by [`scripts/build-projectm.ps1`](scripts/build-projectm.ps1). The complete
corresponding source is attached to the same GitHub release as
`libprojectM-4.1.8-source.zip`, and is also available upstream. You may replace `projectM-4.dll`
with your own build of the library.

## Not included: downloaded by you

**MilkDrop presets and textures.** The visualization presets
([Cream of the Crop](https://github.com/projectM-visualizer/presets-cream-of-the-crop)) and
[textures](https://github.com/projectM-visualizer/presets-milkdrop-texture-pack) are **not**
redistributed with ZERO//SIGNAL. `Get-Presets.ps1` downloads them directly from the projectM
project. Their authors released them freely over two decades without a formal licence; the projectM
team treats them as public domain and removes any preset on its author's request. Because no
licence grants redistribution, this project does not bundle them.

## Used at runtime, installed separately

- **Apple Music for Windows**: playback happens in Apple's own app. ZERO//SIGNAL does not decode,
  store or redistribute music.
- **.NET Desktop Runtime** and **Microsoft Edge WebView2 Runtime**: Microsoft.
- **Claude Code CLI** (optional, for the AI terminal): Anthropic.
- **[applemusic-mcp](https://github.com/epheterson/applemusic-mcp)** (optional, for library and
  recommendations): MIT.

## Design reference

The interface takes visual inspiration from [eDEX-UI](https://github.com/GitSquared/edex-ui)
(GPL-3.0). No eDEX-UI code, fonts, images or other assets are used.

## Screenshots

Album artwork and track names visible in screenshots belong to their respective owners and appear
only to show the application in use.
