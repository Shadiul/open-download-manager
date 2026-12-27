[← Open Download Manager](../README.md)

# Privacy and what it is for

- Open Download Manager is for files and videos you have the right to download. It does not get
  around DRM, paywalls, or logins you do not have.
- The extension sends downloads only to the app on your own PC, through the browser's native
  messaging; there is no server of its own. Besides that it reads only what the page itself loads,
  such as a video's playlist to tell its qualities apart.
- With each download it passes along the page's cookies and referrer, so that downloads behind a
  login you have keep working.
- Finished files are marked as downloaded from the internet (Mark of the Web), so Windows and your
  antivirus check them like browser downloads. Programs and scripts are never started by
  themselves.
- Deno is not in the installer: the app downloads it, and checks its checksum, the first time a
  YouTube video needs it.
