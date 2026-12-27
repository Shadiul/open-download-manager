[← Open Download Manager](../README.md)

# Features

<p align="center">
  <a href="media/demo.mp4">
    <img src="media/demo.gif" width="900" alt="A video handed over from a web page with the corner button, the new-download window, the progress window, the tray flyout, the completion screen and the appearance options">
  </a>
  <br>
  <sub>From the browser to a finished file in 40 seconds. <a href="media/demo.mp4">Watch it in full quality (MP4)</a>.</sub>
</p>

Open Download Manager splits each file over many connections, resumes after a pause, a quit or a
restart, keeps a queue with a schedule, and downloads videos from YouTube and many other sites
through yt-dlp. It is for files and videos you have the right to download: it does not get around
DRM, paywalls, or logins you do not have.

<table>
  <tr>
    <td width="50%" valign="top">
      <b>Fast and reliable</b><br>
      Up to 32 connections per file. Downloads carry on after a pause, a quit or a restart of Windows.
    </td>
    <td width="50%" valign="top">
      <b>Videos from the sites you use</b><br>
      YouTube, Vimeo, X, Reddit, TikTok and the other sites yt-dlp supports, from 2160p down to MP3.
    </td>
  </tr>
  <tr>
    <td valign="top">
      <b>Catches browser downloads</b><br>
      An extension for Edge, Chrome, Brave, Vivaldi and Opera sends downloads to the app, logins included.
    </td>
    <td valign="top">
      <b>Made for Windows 11</b><br>
      Mica, light and dark themes, your accent colour, a tray flyout and a progress window per download.
    </td>
  </tr>
</table>

## The download button on videos

> **Point at a video on a web page, and a *Download this video* button appears in its corner.**
> One click hands that video to the app.

<p align="center">
  <img src="screenshots/corner-button.png" width="720" alt="A video on a web page with the Download this video button in its top-right corner">
</p>

- The button always takes the video it sits on, even on a page with several.
- On YouTube and on post sites (X, Reddit, Instagram, TikTok, Vimeo) it opens a quality menu first.
  On other sites it sends the stream the browser played for that video.
- The **×** next to it hides it for that video. Turn it off for good in the extension's popup or
  settings, or list sites to leave alone.
- The Chrome build leaves YouTube out, because the Chrome Web Store does not allow YouTube
  downloads (see [Browser extension](browser-extension.md)).

## A new download starts at once

A download from the browser starts straight away while the new-download window asks for the name
and folder. The change applies when it finishes.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="screenshots/new-download-dark.png">
    <img src="screenshots/new-download-light.png" width="560" alt="The new-download window: size, source, file name and folder, with Download, Download later and Cancel">
  </picture>
</p>

## Fast, and it keeps going

- Splits each file over up to 32 connections. When one connection finishes, it takes over half of
  the slowest remaining part, so no connection sits idle near the end.
- Pause, quit, or restart Windows: downloads continue where they stopped. If the file changed on
  the server, the download starts over instead of mixing two versions.
- Retries dropped connections, slows down for servers that say they are busy, and stays on one
  mirror for files served from many.
- A queue with a limit on parallel downloads, a daily time window, and sleep or shut down when
  everything is done. Speed limits overall and per download, in KB/s or MB/s.
- A progress window per download, after the Windows file-copy dialog: a plain progress bar, a live
  speed graph under **More details**, and a table of the chunks with each one's progress and speed.

*The progress window in these pictures comes with the next version. In 0.4.0 it shows the speed graph
and each connection's part of the file.*

<p align="center">
  <img src="screenshots/progress-light.png" width="440" alt="The progress window with details open: percentage, speed graph, name, time and size remaining">
  &nbsp;
  <img src="screenshots/progress-details-dark.png" width="440" alt="The progress window in dark theme with the chunks open: how much of each of eight chunks has arrived, its percentage and its speed">
</p>

## Everything at a glance in the tray

Click the tray icon for the total speed, every running download with its own pause button, a box to
paste a link, **Pause all**, and what to do when everything is done.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="screenshots/tray-dark.png">
    <img src="screenshots/tray-light.png" width="380" alt="The tray flyout: total speed, four downloads with their progress and a paused one, a paste-a-link box, Pause all and When done">
  </picture>
</p>

## After a download

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="screenshots/complete-focus-dark.png">
    <img src="screenshots/complete-focus-light.png" width="520" alt="Download complete: the time taken and average speed, and the file as a card with its icon, name, type and size">
  </picture>
</p>

When a download finishes, its window shows the file as a card: open it with Enter or a
double-click, or drag it into another app or Explorer. The folder and the source link sit under it,
each with a copy button, and the **⋯** menu has Open with, Copy file path, Copy download link,
Download again and Delete file.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="screenshots/complete-dark.png">
    <img src="screenshots/complete-light.png" width="440" alt="The finished download window with the file card, its folder and source, and Open, Show in folder and Close">
  </picture>
</p>

- Open the file, show it in its folder, or extract ZIP, 7z, RAR and TAR archives into a folder next
  to them (and send the archive to the Recycle Bin). Programs and scripts are never started by
  themselves.
- When everything is done: sleep, hibernate, shut down, restart, sign out, lock, or close the app,
  after a countdown you can cancel. Set it in Settings, or for just this time from the status bar
  or the tray.
- Download again, rename or move finished files, and a separate "finishing" state while a file is
  saved or a video's picture and sound are merged.
- Sorts files into Video, Music, Documents, Programs, Archives and Other folders.
- Marks finished files as downloaded from the internet (Mark of the Web), so Windows and your
  antivirus check them like browser downloads.

## Make it yours

Light and dark themes, Windows' accent or any colour of your own, and Mica, Mica Alt, Acrylic or a
solid window. Settings show a live preview of every change.

<p align="center">
  <img src="screenshots/rows-ring.png" width="440" alt="Rows in dark theme with a dot-matrix fill and a ring beside each percentage">
  &nbsp;
  <img src="screenshots/rows-bar.png" width="440" alt="Rows in light theme with a glass fill and a bar beside each percentage">
</p>

- **Progress across the row:** a bar that fills the whole row, a thin underline, or off. Its look
  is a dot matrix, a solid or glass fill, or stripes.
- **Progress in the Progress column:** a ring or a bar beside the percentage, or text only, in the
  same four looks.
- A band of light that moves along downloading rows (calm, lively or off). Tint rows subtly or
  vividly, by status or by file type.
- Three row densities, columns you choose, filters, and search in the title bar (Ctrl+F).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="screenshots/row-styles-dark.png">
    <img src="screenshots/row-styles-light.png" width="720" alt="Appearance settings: tiles for the row progress (bar, underline, off) and the column progress (ring, bar, text only), each in four looks">
  </picture>
</p>

**Two app icons.** Pick Orbit or Smoke in Settings → Appearance. It changes the windows, the
taskbar, Alt+Tab and the Start menu and desktop shortcuts.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="screenshots/app-icon-dark.png">
    <img src="screenshots/app-icon-light.png" width="420" alt="The App icon setting with the Orbit and Smoke icons">
  </picture>
</p>

## Video

- Video pages from YouTube, Vimeo, X, Reddit, TikTok and the other sites
  [yt-dlp](https://github.com/yt-dlp/yt-dlp) supports, with a quality menu: 2160p down to 360p,
  M4A, or MP3. Video and audio are merged into one MP4.
- Streams the browser plays (HLS, DASH, MP4) show up in the extension's popup, each with its own
  thumbnail.

## Everyday comforts

Notifications, keeps the PC awake while downloading, starts with Windows, and offers to download
links you copy.

## Coming in the next version

[Torrents](torrents.md): magnet links and `.torrent` files, in the same list as your other downloads.
