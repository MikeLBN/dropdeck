## Install

Windows 10 or 11.

1. Download [DropDeck.zip](https://github.com/MikeLBN/dropdeck/releases/latest/download/DropDeck.zip) and unzip it anywhere, for example `C:\Tools\DropDeck`.
2. Run `DropDeck.exe`. It isn't signed, so Windows may warn you the first time: click **More info**, then **Run anyway**.
3. Right-click its tray icon and turn on **Start with Windows** if you want it.

## Programs for the tiles

Some tiles start other programs. Install the ones you want. DropDeck finds them by itself, and **Control Center › Tools** shows which it found.

| For | Install |
|---|---|
| Archives and backups | `winget install 7zip.7zip` |
| Converting pictures, video and sound | `winget install Gyan.FFmpeg` |
| Video links | `winget install yt-dlp.yt-dlp` |
| Other downloads, torrents and magnets | `winget install aria2.aria2` |
| Playing files and video links | `winget install clsid2.mpc-hc` |

If one is somewhere else, pick its `.exe` in **Control Center › Tools**.

## Set your folders

**Movies**, **Series** and **Backup** are examples. Choose where they go in **Control Center › Folders**, or remove them there. Network folders like `\\server\share` work.

## Update

DropDeck looks for a new version in the [releases on GitHub](https://github.com/MikeLBN/dropdeck/releases) when it starts and once a day, and the island tells you. **Control Center › About** installs it and starts DropDeck again. Your settings stay.

To update by hand, quit DropDeck, replace `DropDeck.exe` and start it.

## Remove

1. Turn off **Start with Windows** in the tray icon's menu, then choose **Quit DropDeck**.
2. Delete the folder you unzipped, `%APPDATA%\DropDeck` (settings) and `%LOCALAPPDATA%\DropDeck` (logs).
