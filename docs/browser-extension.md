[← Open Download Manager](../README.md)

# Browser extension

The extension (Manifest V3) catches browser downloads and sends them to the app with the page's
cookies and referrer, so downloads behind a login keep working. If the app is not running, it
starts; if it is not installed, the browser keeps the download. Hold **Alt** while clicking a link
to leave that one to the browser.

It finds the videos on a page, shows how many on its icon, and puts the
[download button](features.md#the-download-button-on-videos) on videos. Right-click a link or a page for
**Download with Open Download Manager** or **Download all links with Open Download Manager**.

There are two builds of the extension, from the same code. The Chrome Web Store does not allow
YouTube downloads, so:

| Build | YouTube | Use it in |
|---|---|---|
| Edge | Download button and quality menu on YouTube | Microsoft Edge |
| Chrome | Off on YouTube: copy the video's link and the app offers the quality menu | Google Chrome |
