<p align="center">
  <img src="windows/OpenDownloadManager/Assets/app.png" width="112" height="112" alt="Open Download Manager icon: a rocket circling the globe">
</p>

<h1 align="center">Open Download Manager</h1>

<p align="center">
  <b>A free download manager for Windows.</b><br>
  It brings in big files fast, saves videos from the web, and picks up where it was after a break.<br>
  Open source, with no ads and no account.
</p>

<p align="center">
  <a href="https://github.com/Shadiul/open-download-manager/releases/latest"><img src="docs/media/download-button.svg" width="340" height="64" alt="Download for Windows"></a>
</p>

<p align="center">
  <a href="https://shadiul.github.io/open-download-manager/"><b>Visit the website</b></a> ·
  <a href="https://shadiul.github.io/open-download-manager/changelog/">What's new</a> ·
  <a href="docs/features.md">All features</a>
</p>

<p align="center">
  <a href="https://github.com/Shadiul/open-download-manager/releases/latest"><img src="https://img.shields.io/github/v/release/Shadiul/open-download-manager?label=version&color=2f7cf6" alt="Latest version"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Shadiul/open-download-manager?color=2f7cf6" alt="License: GPL-3.0"></a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/hero-dark.png">
    <img src="docs/screenshots/hero-light.png" width="900" alt="The app's download list. Finished, paused, running and waiting downloads, and each row fills up as its file comes in.">
  </picture>
</p>

## What it does for you

- **Brings big files in fast.** A file comes in up to 32 pieces at the same time, instead of one long line.
- **Keeps what you have.** Wi-Fi drops, a restart, the end of the day: the download goes on from where it was. A few servers don't allow that, and then the file starts over.
- **Saves videos from the web.** Point at a video and a button appears in its corner. Pick a quality, from 2160p down to MP3.
- **Works with your browser.** Click download like you always do, in Edge, Chrome, Brave, Vivaldi or Opera, and the app takes it from there.
- **Looks after the rest.** Line up downloads, set a speed limit, and let the PC go to sleep when the last file lands.

Coming in the next version: [torrents](docs/torrents.md), in the same list as your other downloads.

See it all, with pictures, in [Features](docs/features.md), or [watch the 40-second video](docs/media/demo.mp4).

## Install

1. [Download the installer](https://github.com/Shadiul/open-download-manager/releases/latest) (the file ending in `setup-x64.exe`) and run it. You need Windows 10 (version 2004) or newer, 64-bit. No administrator rights needed.
2. Windows may show a warning, because the installer isn't code-signed yet. Choose **More info**, then **Run anyway**. To be sure you have the real file, [compare its checksum](https://shadiul.github.io/open-download-manager/download/#check).
3. When the app starts, choose **Add** next to your browser and follow the steps.

There is also a portable version. More in [Install](docs/install.md).

## The browser extension

It comes with the app and sends your downloads and videos to it, even from sites where you're logged in. On YouTube, the button works in Edge. In the other browsers, copy the video's link and the app offers the same choices. [How the extension works](docs/browser-extension.md)

Your downloads stay your business: the app has no account and no tracking. It is for files and videos you have the right to download, and it doesn't get around DRM, paywalls or logins you don't have. [Privacy](docs/privacy.md)

## Come and help

Something doesn't work, or you have an idea that would make it better? [Tell us in an issue](https://github.com/Shadiul/open-download-manager/issues). You don't need to be a developer, and small things count too.

Want to change the code? Pull requests are welcome. Start with [Contributing](docs/CONTRIBUTING.md) and [Build from source](docs/building.md). And if you like the app, a star helps other people find it.

## License

Free software under the [GNU General Public License v3.0](LICENSE). It comes with a few other open-source tools, [listed here](docs/building.md#bundled-tools).
