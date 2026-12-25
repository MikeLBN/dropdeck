## Dragging

1. Start dragging files. The island shows **Drop here**.
2. Move onto it. It opens into tiles that fit what you're dragging.
3. Drop on a tile.

A tile with a **›** has choices of its own, like the formats of **Convert**. Rest on it for a moment and they open, then drop on one. Rest on the header to go back. You can also drop on the tile itself: the island stays open and you click a choice.

<img src="https://raw.githubusercontent.com/MikeLBN/dropdeck/main/docs/img/drag.webp" width="560" alt="Dragging a picture from a folder onto the tile Convert">

<img src="https://raw.githubusercontent.com/MikeLBN/dropdeck/main/docs/img/convert.webp" width="560" alt="Convert has opened: JPG, PNG, WebP, AVIF and ICO">

Your originals stay where they are, except with **Move to…** and move tiles that you make yourself.

## Copying

After you copy files, a picture or text, a **Copied** pill shows for a few seconds. Hover it for the tiles, then click one. A tile with a **›** opens its choices, and a click on the header goes back. Later, the same tiles are in the open island.

<img src="https://raw.githubusercontent.com/MikeLBN/dropdeck/main/docs/img/tiles.webp" width="640" alt="Tiles for a copied YouTube link">

## The tiles that come with it

| What | Tiles |
|---|---|
| Anything | **Backup** (7-Zip, with the date in its name), **Zip ›** (ZIP or 7z, next to the files or in a folder you choose), **Collect**, **Copy path**, **Copy to…**, **Move to…** |
| Pictures | **Convert ›** (JPG, PNG, WebP, AVIF, ICO), **Resize ›** (75%, 50%, 25%, or 1920, 1280 or 640 pixels on the longest side). Copied pictures can also be saved with **Save image** |
| Videos | **Convert ›** (MP4, MP4 H.264, WebM, GIF, MP3, M4A), **Resize ›** (1080p, 720p, 480p, never larger than it is), **Play in MPC-HC**, **Movies**, **Series** |
| Sound | **Convert ›** (MP3, M4A, FLAC, WAV, Opus), **Play in MPC-HC** |
| Archives | **Extract here** |
| Text | **Save as .txt**, **Note** |
| Video links | **Play in MPC-HC**, **Download ›** (best quality, 1080p, 720p, 480p, only the sound, MP3) |
| Other links | **Download** (aria2), **Open link** |

Copied screenshots and pictures dragged from a browser work like picture files. What you make from a copied picture goes to `Pictures\Screenshots`.

Existing files are never overwritten by a conversion or an archive: `photo.jpg` becomes `photo (1).jpg`.

When a job is done, a card shows the file with **Open** and **Folder**. If it failed, the alert opens the log.

## Collecting

**Collect** gathers files from several folders in the island before you do something with them. The collection stays in the open island with tiles of its own. With two or more collections, **Collect** opens to let you pick one.

## Changing them

Add, change or remove tiles in **Control Center › Actions**. See [Actions](https://github.com/MikeLBN/dropdeck/wiki/Actions).
