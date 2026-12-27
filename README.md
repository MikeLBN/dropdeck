<p align="center"><img src="docs/img/icon.png" width="88" alt=""></p>

<h1 align="center">DropDeck</h1>

<p align="center"><b>A dynamic island for Windows.</b><br>
Drag a file, copy a link or play a song, and it opens into what you can do with it.</p>

<p align="center">
  <a href="https://github.com/MikeLBN/dropdeck/releases/latest/download/DropDeck.zip"><b>Download</b></a> &nbsp;·&nbsp;
  <a href="https://mikelbn.github.io/dropdeck/">Website</a> &nbsp;·&nbsp;
  <a href="https://github.com/MikeLBN/dropdeck/wiki">Wiki</a> &nbsp;·&nbsp;
  <a href="https://github.com/MikeLBN/dropdeck/releases">All releases</a>
</p>

<p align="center"><img src="docs/img/tiles.webp" width="82%" alt="The island after copying a YouTube link, open with tiles: Play in MPC-HC, Download, Save as .txt, Note and Open link"></p>

The rest of the time it's a small clock at the top of the screen that fades when your mouse is over it, so you can click what's behind it.

## What it does

| You | The island |
|---|---|
| **Drag files** | Opens into tiles that fit them: convert, resize, zip, back up, copy or move to a folder, collect for later. A tile with a › opens its choices, like the formats to convert to |
| **Copy something** | Shows a short "Copied" pill. Hover it for the same kind of tiles |
| **Copy a video link** | Downloads it with yt-dlp (best quality to 480p, or only the sound) or plays it in MPC-HC |
| **Play music or a video** | Shows the cover, title and time left, with controls and a seek bar when you open it |
| **Rest the mouse on it** | Opens: clock, processor, memory, drives, battery, volume, network, running jobs, notes |
| **Click the time or the date** | Stopwatch, timer and alarms, or a calendar with events and notifications |
| **Press Win+Alt+V** | Clipboard history with search. Off until you switch it on |

It also shows when the charger, sound output, Caps Lock or a Bluetooth device changes. Every one of these can be turned off.

<p align="center">
  <img src="docs/img/drag.webp" width="49%" alt="Dragging a picture from a folder onto the island, with the tile Convert under the mouse">
  <img src="docs/img/convert.webp" width="49%" alt="A moment later, Convert has opened: JPG, PNG, WebP, AVIF and ICO">
</p>

<p align="center">
  <img src="docs/img/timer.webp" width="49%" alt="The open island with clock, system readings and the timer">
  <img src="docs/img/calendar.webp" width="49%" alt="The open island with the calendar">
</p>

## Install

Windows 10 or 11. Nothing else is needed to run it.

1. Download [DropDeck.zip](https://github.com/MikeLBN/dropdeck/releases/latest/download/DropDeck.zip) and unzip it anywhere, for example `C:\Tools\DropDeck`.
2. Run `DropDeck.exe`. It isn't signed, so Windows may warn you the first time: click **More info**, then **Run anyway**.
3. Right-click its tray icon and turn on **Start with Windows** if you want it.

Some tiles use programs you install yourself. Without them, everything else still works.

| For | Program | Install |
|---|---|---|
| Archives and backups | [7-Zip](https://www.7-zip.org) | `winget install 7zip.7zip` |
| Converting pictures, video and sound | [FFmpeg](https://ffmpeg.org) | `winget install Gyan.FFmpeg` |
| Video links | [yt-dlp](https://github.com/yt-dlp/yt-dlp) | `winget install yt-dlp.yt-dlp` |
| Other downloads, magnets | [aria2](https://aria2.github.io) | `winget install aria2.aria2` |
| Playing videos and links | [MPC-HC](https://github.com/clsid2/mpc-hc) | `winget install clsid2.mpc-hc` |

**Updates:** DropDeck looks for a new version in the [releases here](https://github.com/MikeLBN/dropdeck/releases) when it starts and once a day. Install it in **Control Center › About**.

## Make it yours

Right-click the island or the tray icon and open **Control Center**. Changes apply right away.

- **Look:** island or notch, six places on the screen, size, font, accent color, opacity
- **Tiles:** drag them where you want them and make them wider or narrower
- **Folders:** where copies, backups and downloads go. Set your own for **Movies**, **Series** and **Backup**
- **Actions:** every tile can be changed, and you can add your own: any program, folder or command. See [Actions](https://github.com/MikeLBN/dropdeck/wiki/Actions)
- **Quick toggles:** buttons in the island for the microphone, camera, Bluetooth and more, and your own: any program or command, and it shows whether it's really on. See [Quick toggles](https://github.com/MikeLBN/dropdeck/wiki/Quick-toggles)
- **Stealth:** hides the clock until your mouse comes near

<p align="center">
  <img src="docs/img/closed.webp" width="49%" alt="The closed island in four states: the clock, a song, a copied link, and files being dragged">
  <img src="docs/img/notch.webp" width="49%" alt="The menu of the island in its notch shape, with Keep open, Stealth, Control Center and Quit DropDeck">
</p>
<p align="center"><img src="docs/img/toggle.webp" width="60%" alt="The open island with a toggle for Windows' dark mode, off and on"></p>

<p align="center"><img src="docs/img/settings.webp" width="46%" alt="Control Center, the page General"></p>

## Light and private

- One small program written in C# for the .NET Framework that is part of Windows. No Electron, no Node.js, no browser inside.
- It redraws only when something changes. The processor, memory and network readings run only while the island is open.
- No account and no tracking. By itself it only goes online to look for a new version, and you can turn that off. Downloads you start go to the sites you picked.
- Settings are in `%APPDATA%\DropDeck`, logs in `%LOCALAPPDATA%\DropDeck\logs`.

<sub>The pictures show DropDeck on a test PC, GitHub's Windows machine, with that machine's own readings. Some are cut out and put on a plain background. On your PC it uses the font SF Pro if you have it, otherwise Segoe UI.</sub>

## Build it yourself

Run `build.bat` on Windows. It uses the C# compiler that comes with Windows, so there is nothing to install. More in [Building](https://github.com/MikeLBN/dropdeck/wiki/Building).

## Disclaimer

**Made by Claude, Anthropic's AI model, directed by MikeLBN.** MikeLBN decided what it should do and steered the changes. Claude wrote the code.

It is provided "as is", without warranty of any kind, express or implied, including but not limited to the warranties of merchantability, fitness for a particular purpose and noninfringement. In no event shall MikeLBN, or anyone else involved in making it, be liable for any claim, damages, loss of data or other liability arising from the software or from using it. You use it at your own risk, so keep backups of anything that matters.

It is not an official product of Anthropic or of any company whose products it works with. Names and trademarks belong to their owners.

## Dependencies

- .NET Framework 4.8 and robocopy, both part of Windows
- Microsoft's [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) (MIT) and the list of video sites from [yt-dlp](https://github.com/yt-dlp/yt-dlp) (Unlicense), both built in. See [third-party notices](THIRD-PARTY-NOTICES.md)
- Optional, installed separately: 7-Zip, FFmpeg, yt-dlp, aria2, MPC-HC
- Only for the tests on GitHub: the [Source Sans](https://github.com/adobe-fonts/source-sans) font (SIL OFL 1.1)
