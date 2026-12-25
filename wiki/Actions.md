Every tile is an action. Change them in **Control Center › Actions**: add, duplicate, delete, move up and down, and give each a name, icon and color.

For a plain folder you don't need more than **Control Center › Folders › Copy to a folder…**, **Move to a folder…** or **7-Zip backup to a folder…**.

## In the settings file

```json
{
  "name": "Photos", "icon": "folder", "type": "copy",
  "match": ["image", "folder"], "dest": "D:\\Photos", "color": "#FF9F0A"
}
```

```json
{
  "name": "To 7z", "icon": "zip", "type": "run", "exe": "7z",
  "match": ["any"], "args": "a -t7z {out:.7z} {files}"
}
```

| Key | Meaning |
|---|---|
| `type` | what it does, see below |
| `match` | what it shows for. **Every** item has to match one of these |
| `on` | `drag`, `clipboard` or `both` |
| `dest` | the folder. For programs, where the result goes. Empty: next to the file |
| `ask` | `true` asks for the folder each time |
| `exe`, `args` | the program and its arguments. `7z`, `ffmpeg`, `yt-dlp`, `aria2c` and `mpc-hc` are found by themselves, anything else is a path |
| `perFile` | `true` runs it once for each file, otherwise once for all |
| `outName` | name of the result, without its ending |
| `showWindow` | `true` shows the program's console window |
| `hint`, `color`, `icon` | the small line, the color and the icon |

**Types**

- `copy`, `move`: to `dest`, with robocopy
- `run`: runs the program, with progress
- `launch`: starts the program and leaves it alone
- `menu`: opens the tiles in `sub`, see below
- `copyPath`, `saveText`, `saveImage`, `openUrl`, `openFolder`, `note`, `collect`

**Match**

- `image`, `video`, `audio`, `archive`, `document`, `folder`, `file`, `any`
- an ending like `.psd`
- for copied text: `text`, `url`, `ytdlp` (a video link), `fileurl` (any other link or a magnet), `magnet`

**Icons**

`copy` `move` `folder` `zip` `image` `video` `movie` `audio` `music` `link` `save` `doc` `cloud` `upload` `download` `convert` `globe` `paste` `terminal` `server` `backup` `text` `resize` `sync` `share` `mail` `print` `edit` `drive` `camera` `star` `open`

## Tiles that open more tiles

**Convert**, **Resize**, **Zip** and **Download** are menus. Make your own with **Add menu** in **Control Center › Actions**. **Inside** puts a tile into a menu or takes it out.

```json
{
  "name": "Send to", "icon": "folder", "type": "menu", "match": ["any"],
  "sub": [
    { "name": "Photos", "type": "copy", "dest": "D:\\Photos" },
    { "name": "Desktop", "type": "copy", "dest": "{desktop}" }
  ]
}
```

A tile inside takes `match`, `color` and `icon` from the menu when it has none. Only the ones that fit are shown.

## Placeholders

They work in `dest`, `args` and `outName`.

| Placeholder | Meaning |
|---|---|
| `{file}`, `{files}` | the file or files, already in quotes |
| `{out:.jpg}` | a new file in quotes that never overwrites another: the folder, `outName` and this ending. `{out:_small{ext}}` works too |
| `{path}` `{dir}` `{name}` `{stem}` `{ext}` | parts of the file, with `perFile` |
| `{first}` `{firstdir}` `{count}` | name and folder of the first file, number of files |
| `{url}` `{site}` | the link in quotes, and the name of its site |
| `{dest}` `{date}` `{time}` `{computer}` `{user}` | the folder in `dest`, the date and time now, the names of your PC and your account |
| `{desktop}` `{downloads}` `{documents}` `{pictures}` `{videos}` `{music}` `{temp}` | your folders |
| `{hwdec}` `{venc}` | for FFmpeg: decoding and encoding with what your PC has. `{venc:h264}` and `{venc:hevc}` ask for that codec |
| `%NAME%` | an environment variable |
