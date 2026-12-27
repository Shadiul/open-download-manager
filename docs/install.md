[← Open Download Manager](../README.md)

# Install

You need Windows 10 (version 2004) or later, 64-bit.

1. From the [latest release](https://github.com/Shadiul/open-download-manager/releases/latest),
   download **OpenDownloadManager-…-setup-x64.exe** and run it. It installs for your user only and
   needs no administrator rights. There is also a portable zip.
2. Start the app. A short welcome sets the look, the download folder and starting with Windows.
3. **Add the extension.** The welcome lists the browsers on your PC (Edge, Chrome, Brave, Vivaldi,
   Opera); choose **Add** next to each one you use. The app opens the browser's extensions page
   with the extension's folder beside it: turn on **Developer mode** and drag the folder onto the
   page. The app notices when the extension is in, and the extension updates with the app.
   You can add it later from **Settings → Browsers**.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="screenshots/welcome-dark.png">
    <img src="screenshots/welcome-light.png" width="440" alt="The welcome window: Welcome to Open Download Manager, with Get started">
  </picture>
  &nbsp;
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="screenshots/welcome-browsers-dark.png">
    <img src="screenshots/welcome-browsers-light.png" width="440" alt="The welcome step that adds the extension: Microsoft Edge with an Add button, Google Chrome already added">
  </picture>
</p>

The extension also comes as a zip on each release (**…-extension-edge.zip**,
**…-extension-chrome.zip**) to load by hand with **Load unpacked**.

The installer is not code-signed yet, so Windows SmartScreen may warn about it: choose
**More info**, then **Run anyway**. Each release lists SHA-256 checksums in `SHA256SUMS.txt`.

Browsers only install extensions from outside their stores by hand, which is why adding it takes
those steps. Store listings are planned; with them, adding it becomes a single click.
