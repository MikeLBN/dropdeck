# DropDeck

A "dynamic island" for Windows: a small black pill at the top of the screen. It morphs into whatever you need:

| When | The island shows |
|---|---|
| Idle | Clock (optionally the date). It fades and lets clicks through when your mouse is over it. |
| Media playing | Album art, title · artist, clock. Works with Spotify, Firefox, YouTube, Media Player and anything else in the Windows media flyout. |
| Rest the mouse on it (or at the top edge) | Opens: big clock, CPU / RAM / disk / battery, a **media card** (source app, seek bar, ⏮ ⏯ ⏭, shuffle, repeat), running jobs, and clipboard actions. Click the app's name to bring its window to the front; click any system stat (CPU, RAM, disk, battery, network speed) to open Task Manager. Scroll over **VOL** to change the volume, click it to mute. |
| You start dragging files | A drop pill. Hover it and it opens into action tiles that match what you're dragging (videos → Movies/Series, archives → extract …). Tiles with a › open more tiles: see *Tiles that open more tiles*. |
| You copy something | A short "Copied …" pill for a few seconds. Hover it to see the same actions for the clipboard content. |
| You copy any other link or a magnet | Hover it for **Download** (aria2: many connections, resumes, torrents/magnets too). Video links yt-dlp recognises get the yt-dlp tiles instead. |
| You want other sounds | Control Center → Settings → **Notifications** → *Sounds*: Windows' sounds, any wav/mp3 of yours, or none; volume and how long it rings. |
| You need a stopwatch, timer or alarm | Click the **time** in the opened island (it shows seconds there): tabs for **Stopwatch** (start/pause, laps, reset), **Timer** (any length from 1 second: scroll or click the hours, minutes or seconds; −/+ a minute; presets 10 s–1 h; pause, +1 min) and **Alarm** (click or scroll hours/minutes, once or daily, on/off, snooze 5 min). A running one shows in the island; a finished timer or alarm rings until you stop it. |
| You want more from the system tiles | Click **disk** to list every drive (click one to open it in Explorer). Hover **network** for your local IP (the icon shows Wi-Fi or wired); click it for Resource Monitor. Hover **CPU** for the current clock speed. Every tile shows a detail on hover: RAM used/total, disk % full, battery time left (⚙ opens power settings), the output device (mixer button), boot time; the IP has a copy button. Next to the clock: **microphone** (mutes every mic) and **camera** (Windows' "let apps use the camera" switch) toggles, with an orange/green dot while in use; muted/blocked shows in the closed island too. Only the tiles you switched on are read, and only while the island is open. |
| You want to manage events or alarms | Control Center → **Controls**: *Calendar* (events with any number of notifications) and *Alarms* (time, name, once/daily, on/off). The rest of Control Center is **Settings**. |
| You want your tiles somewhere else | Drag any tile in the opened island onto another tile's place; drag a tile's right edge to make it 1–4 slots wide. Quick-setting buttons drag along their row too. While Control Center is open the island stays open for arranging, and tiles and buttons don't act on clicks. Saved. |
| You want quick settings | Control Center → Island → Quick settings: microphone, camera, Bluetooth, mobile hotspot, night light (DropDeck's warm screen), airplane mode, as round buttons under the date. Hover one to see its name and state. |
| You want the island to stay open | Right-click it → **Keep open** (a small pin shows after the date). The menu also has Stealth, Control Center and **Quit DropDeck**. |
| You want the island out of sight | Right-click it (or the tray icon) → **Stealth**. The closed island hides while it would show just the clock and appears when the mouse comes near. Jobs, pop-ups, timers, what's playing, the mic / camera in use, drags and the clipboard still show. |
| You want something you copied earlier | Switch on **Clipboard history** in Control Center (it's off until you do). Press **Win+Alt+V** (or right-click the island / the tray icon → Clipboard history): search, then click an entry to paste it into the window you were in, or right-click to only put it back on the clipboard. Del removes one, Clear all empties it. Text, pictures and files (as paths), newest first, 50 by default. Password managers' copies and apps on the Clipboard ignore list are never kept. It's forgotten at restart unless you switch on **Keep it after a restart**. |
| You want a calendar | Click the **date** in the opened island: month view with ISO week numbers, arrows or scroll to change month. Days with events have a dot; click a day for its events, **+ Event** to add one. Events are edited in Control Center → Calendar, each with as many notifications as you like (at the start, minutes, hours, days or weeks before); they pop up in the island with a chime and can be snoozed. |
| A Bluetooth device connects | The island shows its name and battery level, when the device reports one. |
| Several jobs run at once | The island takes turns showing each one (1/3, 2/3 …) with a short crossfade. |
| Charger, battery, sound output, Caps/Num Lock change | The island briefly shows it (each can be turned off in Control Center → Settings → Notifications). |
| You want a different font look | Control Center → General → Font, then **Weight** (only the weights that font has, e.g. Thin…Black for SF Pro) and **Width** (shown when the font has Condensed/Expanded… variants). |
| You prefer a notch | Control Center → General → Position → Shape: **Notch** hangs from the screen edge in the shape of a Firefox (Australis) tab. |
| A download, conversion or archive finishes | A card names the file it produced, with **Open** and **Folder** buttons. |
| You copy a video link | Hover it for **Play in MPC-HC** (streams it) or download it: **Download** opens Best quality, 1080p, 720p, 480p, Audio only and MP3 (yt-dlp → Downloads). This works for every site yt-dlp supports. Dragged or copied video/audio files also get **Play in MPC-HC**. |
| A job runs | Progress ring and %, then ✓ Done, or a red alert you click to open the log |

The app is written in C# for .NET Framework 4.8, which comes with Windows 10/11. It's a single exe with no runtime to install and no Node or Electron. Drawing uses one layered window with GDI+, and it only redraws while something changes (about 0% CPU at idle). Clicking a tile runs robocopy, 7-Zip or ffmpeg in the background with no console window.

## Install

1. Download `DropDeck.zip` from the repo's newest release (**Releases**) and unzip it anywhere, e.g. `C:\Tools\DropDeck\`.
2. Run `DropDeck.exe`. Or, to compile it yourself, double-click `build.bat`. It uses the `csc.exe` that ships with Windows; no Visual Studio or SDK needed.
3. In the tray icon menu, turn on **Start with Windows**.

You also need **7-Zip** (at the default install location), **ffmpeg** (`winget install Gyan.FFmpeg`) and **yt-dlp** (`winget install yt-dlp.yt-dlp`). If they're installed somewhere else, set `tools.7z`, `tools.ffmpeg` and `tools.yt-dlp` in the settings. Keep yt-dlp current with `yt-dlp -U` (or `winget upgrade yt-dlp.yt-dlp`), because sites change often.

## Control Center

Tray menu → **Control Center…** opens the Control Center (DropDeck's settings). Changes apply instantly, with no Save button. It covers:

* size, font, accent color, position, screen and behavior
* the island, media, clipboard and clipboard history
* **Folders:** every copy/move/backup/download destination, with a folder picker, plus buttons to add new copy, move or 7-Zip backup targets
* a full **Actions** editor, with menus: tiles that open more tiles
* **Tools:** the paths to 7-Zip, ffmpeg and yt-dlp, and the video codec for MP4 (HEVC or H.264) with an "Encode on the CPU only" switch

The settings window runs as its own small process, so the island stays light. Everything is stored in `%APPDATA%\DropDeck\config.json` (**Edit settings file…** opens it directly). Logs go to `%LOCALAPPDATA%\DropDeck\logs`.

**Font:** the default is `SF Pro`, Apple's system font (aka Blink / BlinkMacSystemFont), when it's installed. It picks SF Pro Text for small text and SF Pro Display for large text, with real weights. It falls back to Segoe UI if SF Pro isn't installed. The island draws text with GDI because GDI+ can't render OpenType-CFF fonts like SF Pro.

| Key | Meaning |
|---|---|
| `position` | `top`, `bottom`, `top-left`, `top-right`, `bottom-left` or `bottom-right` |
| `dragDetection` | `smart` (default), `always` (shows for any mouse drag) or `edge` (only when you drag onto the island area) |
| `clipboard.seconds` | how long the "Copied" pill stays; `0` = never pop up (clipboard still shows in the opened island) |
| `clipboard.types` | any of `files`, `image`, `text` |
| `clipboard.ignoreProcesses` | never react to copies from these apps (password managers also hide themselves automatically) |
| `clipHistory.enabled` | `true` = keep a clipboard history (off by default) |
| `clipHistory.max`, `clipHistory.types` | how many entries (10–500) and which kinds: `text`, `image`, `files` |
| `clipHistory.shortcut` | opens it: `Win+Alt+V` (default), `Ctrl+Shift+V`, any `Ctrl`/`Alt`/`Win`/`Shift` + key, or `off` |
| `clipHistory.click` | `paste` (default: paste into the window you were in) or `copy` (only put it back on the clipboard) |
| `clipHistory.keep` | `true` = keep it after a restart, in `%APPDATA%\DropDeck\clipboard-history` |
| `island.enabled` | `false` = no clock; the island only appears for drags, copies and jobs |
| `island.info` | chips in the opened island: `cpu`, `ram`, `disk`, `battery`, `uptime` |
| `island.peekDwellMs` | how long to rest the mouse before it opens |
| `island.monitor` | `primary` or a monitor number (`1`, `2` …) |
| `hideInFullscreen` | hide while a game or fullscreen video is in front |
| `ytdlp.extraDomains` | sites to always offer downloads for, e.g. `["example.com"]` |
| `ytdlp.excludeDomains` | sites to never offer downloads for (e.g. `x.com` if tweet links get annoying) |

### Actions

Each action is one tile:

```json
{
  "name": "Movies", "icon": "movie", "type": "copy",
  "match": ["video", "folder"], "dest": "\\\\serverus\\Movies", "color": "#FF9F0A"
}
```

* `type`
  * `copy` / `move`: robocopy to `dest`. Folders are copied with their contents.
  * `run`: run `exe` with `args`.
  * `copyPath`, `saveText`, `saveImage`, `openUrl`, `openFolder`.
  * `menu`: opens the tiles in `sub` (below).
* `exe`: `7z` and `ffmpeg` are located automatically. Any other value is a path.
* `match`: the tile only shows when **every** item matches one of these.
  * Categories: `image` `video` `audio` `archive` `document` `folder` `file` `any`.
  * Extensions such as `.psd`.
  * For copied text: `text`, `url`, or `ytdlp` (a link yt-dlp can download).
* `on`: `drag`, `clipboard` or `both` (default).
* `perFile`: `true` runs the command once per file; otherwise once for the whole batch.
* `icon`: one of `copy move folder zip image video movie audio music link save doc cloud upload download convert globe paste terminal server backup text resize sync share mail print edit drive camera star open`, or a Segoe icon code like `E8C8`.

### Tiles that open more tiles

A tile with a › opens more tiles in place of the others:

| Tile | Opens |
|---|---|
| **Convert** | pictures: JPG, PNG, WebP, AVIF, ICO · video: MP4, MP4 H.264, WebM, GIF, MP3, M4A · sound: MP3, M4A, FLAC, WAV, Opus |
| **Resize** | pictures: 75%, 50%, 25%, 1920, 1280 or 640 px on the longest side · video: 1080p, 720p, 480p (never larger than it is) |
| **Zip** | ZIP or 7z next to the files, ZIP or 7z to a folder you choose |
| **Download** (video links) | Best quality, 1080p, 720p, 480p, Audio only, MP3 |
| **Collect** | your collections, once there are two or more |

* **Dragging:** rest on the tile (0.4 s) and its tiles appear, then drop on one. Rest on the header to go back. Or just drop on the tile: the island stays open and you click the choice.
* **Clipboard:** click the tile, then the choice. Click the header to go back.

Control Center → **Actions** edits them: **Add menu** makes one, **Inside** puts any tile into a menu or takes it out. In the settings file a menu is an action with its tiles in `sub`. A tile inside takes `match`, `color` and `icon` from the menu when it has none of its own, and only the ones that fit are shown:

```json
{
  "name": "Send to", "icon": "folder", "type": "menu", "match": ["any"],
  "sub": [
    { "name": "Movies", "type": "copy", "dest": "\\\\serverus\\Movies" },
    { "name": "Desktop", "type": "copy", "dest": "{desktop}" }
  ]
}
```

Placeholders in `dest`, `args` and `outName`:

| | |
|---|---|
| `{file}` `{files}` | the item(s), **already quoted** |
| `{out:.jpg}` | a **quoted, never-overwriting** output path: `dest` (or the file's folder) + `outName` + suffix. `photo.jpg` that already exists becomes `photo (1).jpg`. The suffix can use variables, e.g. `{out:_small{ext}}`. |
| `{dir}` `{name}` `{stem}` `{ext}` `{path}` | for `perFile` actions |
| `{first}` `{firstdir}` `{count}` | for batch actions (`{first}` = name of the first item) |
| `{url}` `{site}` | copied/dragged link (quoted) and its site name, for `ytdlp` actions |
| `{dest}` `{date}` `{time}` `{computer}` `{user}` | |
| `{desktop}` `{downloads}` `{documents}` `{pictures}` `{videos}` `{music}` `{temp}` | |
| `{venc}` `{hwdec}` | ffmpeg only: the video encoder DropDeck picked (graphics card when it works, else the CPU) and, when the card can, hardware decoding of the input. `{venc:h264}` or `{venc:hevc}` asks for that codec. See below. |
| `%ENVVAR%` | environment variables |

Copied pictures (screenshots) and pictures dragged from a browser are saved as a temporary PNG first, so every picture action works on them too. What comes out of a copied picture goes to `Pictures\Screenshots` unless the action has a folder.

## MP4 and the graphics card

**Convert → MP4** and the video sizes in **Resize** encode HEVC (tagged `hvc1`) by default, or H.264 when chosen in Control Center > Tools. The first time it runs, DropDeck tests which hardware encoder this PC's ffmpeg can really use (NVIDIA `nvenc`, Intel Quick Sync `qsv`, AMD `amf`) with a tiny encode, and whether the graphics card can decode the input (`-hwaccel d3d11va`). The result is kept in `%APPDATA%\DropDeck\video-encoders.txt` and tested again when ffmpeg is updated, after 30 days, or after a graphics card encode fails. If the card fails on a file, the same file is tried with CPU decoding, then fully on the CPU (`libx265 -crf 26`, or `libx264 -crf 23` for H.264). Quality: graphics cards use constant quality 25 for HEVC and 23 for H.264.

## yt-dlp links

Links are checked against yt-dlp's own patterns for its ~1,800 supported sites (stored compressed inside the exe, about 80 KB). The list is loaded the first time you copy a link, and each check takes under a millisecond. Ordinary links (shops, docs, search pages) aren't offered for download.

* `--no-playlist` means a `watch?v=…&list=…` link downloads just that video. A pure playlist link still downloads the whole playlist.
* DropDeck passes its own ffmpeg to yt-dlp automatically, which yt-dlp needs to merge best video + audio.
* Control Center → Tools → **Download through aria2** makes yt-dlp use aria2 for faster downloads (install it with `winget install aria2.aria2`).
* To refresh the site list after yt-dlp adds sites: `pip install -U yt-dlp`, then `python tools/gen_ytdlp_sites.py ytdlp-sites.txt.gz`, then run `build.bat`.

## Updates

Control Center → **About** shows the version, checks for updates and installs them: it downloads the newest release, swaps the exe and restarts. The repository is private, so this needs a GitHub fine-grained token with *Contents: read-only* on this repository, which is stored encrypted for your Windows account. Without a token, **Check for updates** opens the releases page instead.

## Building on GitHub

`.github/workflows/build.yml` runs on every push to `main`, on pull requests, and every Monday. Each run:

1. refreshes the yt-dlp site list from the newest yt-dlp,
2. builds with Windows' own `csc.exe` and runs `tests/Tests.cs` (`build.bat test`),
3. publishes `DropDeck.zip` as a new numbered release (DropDeck 1.0.N, marked latest). Older releases are kept.

Push a tag like `v1.0` to get a permanent, versioned release.

## Notes

* Icons are [Lucide](https://lucide.dev) (ISC licence), drawn as vectors from their SVG paths (`icons.txt`, generated by `tools/gen_icons.py`).

* Dropping onto the island never moves your originals: it always tells Windows "copy". `move` actions do the moving themselves with robocopy `/MOV`.
* Media control uses Windows' own media session API (the same one as the volume flyout), so it controls only players that show up there.
* If the drop pill doesn't appear for some app, drag onto the top-centre area anyway; it opens there whatever the detection mode. You can also set `"dragDetection": "always"`.

## Disclaimer

**Made by Claude, Anthropic's AI model, directed by MikeLBN.** MikeLBN decided what it should do and steered the changes; Claude wrote the code.

It is provided "as is", without warranty of any kind, express or implied, including but not limited to the warranties of merchantability, fitness for a particular purpose and noninfringement. In no event shall MikeLBN, or anyone else involved in making it, be liable for any claim, damages, loss of data or other liability arising from the software or from using it. You use it at your own risk, so keep backups of anything that matters.

It is not an official product of Anthropic or of any company whose products it works with. Names and trademarks belong to their owners.

## Dependencies

- .NET Framework 4.8 (part of Windows)
- robocopy (part of Windows)
- [Lucide](https://lucide.dev) icons (ISC)
- Optional, installed separately: [7-Zip](https://www.7-zip.org), [FFmpeg](https://ffmpeg.org), [yt-dlp](https://github.com/yt-dlp/yt-dlp), [aria2](https://aria2.github.io)
- Tests only: the [Source Sans](https://github.com/adobe-fonts/source-sans) font (SIL OFL 1.1), downloaded by the build
