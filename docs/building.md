[← Open Download Manager](../README.md)

# Build from source

You need the Rust toolchain (1.88 or later, MSVC), the Visual Studio C++ build tools, the .NET 9
SDK, and Node.js 22.

```powershell
powershell -ExecutionPolicy Bypass -File scripts\fetch-tools.ps1   # yt-dlp and ffmpeg (LGPL), hash-checked
dotnet build windows\OpenDownloadManager -c Release
windows\OpenDownloadManager\bin\Release\net9.0-windows10.0.26100.0\win-x64\OpenDownloadManager.exe
```

The app build runs `cargo build --release` for the core first (skip it with
`-p:SkipRustBuild=true`) and copies `odm.dll`, `odm-host.exe` and `tools\` next to the app. On
every start the app registers the browser connection for Chrome and Edge under `HKCU`.

For the extension, load the `extension` folder unpacked (that is the Edge build), or run
`npm run build` for `dist\edge` and `dist\chrome`. Its ID, `ohammiojomdnbnfhigkofgahnghdmolg`, is
fixed by the `key` in `manifest.json` and is the ID the app allows.

`scripts\package.ps1` builds everything a release ships (it needs
[Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer, or pass `-SkipInstaller`).

Setting `ODM_PROFILE=name` runs a second copy of the app with its own data and downloads folder,
next to your everyday one: handy for trying changes.

## Tests

```powershell
cd core; cargo test --workspace     # engine against a misbehaving local server, queue, browser pipe, host
npm test                            # extension unit tests
npm install; npm run test:e2e       # loads the extension in Chromium with a test host
```

## How it is built

```
core/                         Rust core, shared with a planned macOS app
  crates/odm-core             engine, queue, SQLite state, yt-dlp, browser pipe, protocol
  crates/odm-host             native messaging host: relays the extension to the app
  crates/odm-ffi              odm.dll, the C interface the Windows app calls
windows/OpenDownloadManager/  WinUI 3 app (C#, .NET 9)
extension/                    browser extension (Manifest V3)
installer/                    Inno Setup script for the Windows installer
native-host/PROTOCOL.md       messages between the extension and the app
scripts/                      tool fetching, packaging, versioning, icon rendering
tests/                        extension unit and end-to-end tests
```

## Bundled tools

[yt-dlp](https://github.com/yt-dlp/yt-dlp) (Unlicense), an LGPL build of
[FFmpeg](https://github.com/BtbN/FFmpeg-Builds) that runs as a separate program, and
[Deno](https://github.com/denoland/deno) (MIT), the JavaScript runtime yt-dlp uses for YouTube. Deno
is not in the installer: the app downloads it, and checks its checksum, the first time a YouTube
video needs it.
