## Video links

Copy a link to a video and hover the island:

- **Best quality**, **720p** and **Audio only** download it to your Downloads folder with yt-dlp
- **Play in MPC-HC** plays it without downloading

DropDeck knows the sites from yt-dlp's own list, about 1,600 of them, so links to shops or articles don't get these tiles. To always or never offer a site, use **Control Center › Tools › Video links**.

- A link to a video inside a playlist downloads just that video. A link to the playlist itself downloads all of it
- If a site stops working, press **Update yt-dlp** on the same page. Sites change often
- **Download through aria2** makes yt-dlp faster with many connections

Download only what you're allowed to.

## Other links

**Download** gets any other link, torrent or magnet with aria2. It uses many connections and picks up where it stopped.

## To MP4

It makes HEVC files, about half the size of H.264 at the same quality. Choose H.264 in **Control Center › Tools** for old TVs and phones.

The first time, DropDeck tries which encoder your graphics card has: NVIDIA NVENC, Intel Quick Sync or AMD AMF. **What this PC uses** on the same page shows the result. If the card fails on a file, the same file is converted on the processor.

It checks again after 30 days, when FFmpeg changes, or when the card fails. **Encode on the CPU only** never uses the card.
