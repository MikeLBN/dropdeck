Everything in Control Center is saved in `%APPDATA%\DropDeck\config.json`. Open it with **Edit settings file…** in the tray icon's menu. DropDeck reads it again when you save it. Copy the file to move your settings to another PC.

| Key | Meaning |
|---|---|
| `position` | `top`, `bottom`, `top-left`, `top-right`, `bottom-left` or `bottom-right` |
| `dragDetection` | `smart`: real file drags. `always`: any mouse drag. `edge`: only when you drag onto the island |
| `hideInFullscreen` | `true` hides it while a game or full-screen video is in front |
| `columns` | tiles per row, 1 to 5 |
| `robocopyFlags` | added to every copy and move |
| `tools` | paths of `7z`, `ffmpeg`, `yt-dlp`, `aria2c` and `mpc-hc`. Empty: found by itself |
| `video.codec`, `video.cpuOnly` | `hevc` or `h264`; `true` never uses the graphics card |
| `island.enabled` | `false`: no clock, the island only shows for drags, copies, jobs and pop-ups |
| `island.style` | `pill` or `notch` |
| `island.stealth` | `true`: hidden while it would only show the clock |
| `island.info` | tiles: `cpu`, `ram`, `drive:c`, `battery`, `volume`, `net`, `uptime` |
| `island.quick`, `island.toggles` | round buttons that show, and your own. See [Quick toggles](https://github.com/MikeLBN/dropdeck/wiki/Quick-toggles) |
| `island.peekDwellMs` | how long to rest the mouse before it opens |
| `island.monitor` | `primary` or a screen's number |
| `clipboard.seconds` | how long the pill stays. `0`: it never pops up |
| `clipboard.types` | any of `files`, `image`, `text` |
| `clipboard.ignoreProcesses` | programs whose copies are ignored |
| `clipHistory.enabled` | `true` keeps a clipboard history |
| `clipHistory.max` | how many entries, 10 to 500 |
| `clipHistory.shortcut` | `Win+Alt+V`, or any `Ctrl`, `Alt`, `Win` or `Shift` with a key, or `off` |
| `clipHistory.click` | `paste` or `copy` |
| `clipHistory.keep` | `true` keeps it after a restart |
| `ytdlp.extraDomains`, `ytdlp.excludeDomains` | sites that always or never get the video tiles |
| `actions` | the tiles. See [Actions](https://github.com/MikeLBN/dropdeck/wiki/Actions) |
