## Video links

Copy a link to a video and hover the island:

<img src="https://raw.githubusercontent.com/MikeLBN/dropdeck/main/docs/img/download.webp" width="560" alt="The choices in Download: Best quality, 1080p, 720p, 480p, Audio only and MP3">

- **Download ›** has best quality, 1080p, 720p, 480p, audio only and MP3. They go to your Downloads folder, with yt-dlp
- **Play in MPC-HC** plays it without downloading

DropDeck knows the sites from yt-dlp's own list, about 1,600 of them, so links to shops or articles don't get these tiles. To always or never offer a site, use **Control Center › Tools › Video links**.

- A link to a video inside a playlist downloads just that video. A link to the playlist itself downloads all of it
- If a site stops working, press **Update yt-dlp** on the same page. Sites change often
- **Download through aria2** makes yt-dlp faster with many connections

Download only what you're allowed to.

## Other links

Its own **Download** tile gets any other link, torrent or magnet with aria2. It uses many connections and picks up where it stopped.

## MP4 and the graphics card

**Convert › MP4** and the video sizes in **Resize** make HEVC files, about half the size of H.264 at the same quality. For old TVs and phones, use **Convert › MP4 H.264**, or choose H.264 for all of them in **Control Center › Tools**.

The first time, DropDeck tries which encoder your graphics card has: NVIDIA NVENC, Intel Quick Sync or AMD AMF. **What this PC uses** on the same page shows the result. If the card fails on a file, the same file is converted on the processor.

It checks again after 30 days, when FFmpeg changes, or when the card fails. **Encode on the CPU only** never uses the card.
