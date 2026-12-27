Run `build.bat` on Windows. It uses the C# compiler that comes with the .NET Framework, so you need no SDK and no Visual Studio. `build.bat test` also builds and runs the tests.

| Folder or file | What it is |
|---|---|
| `src/` | the app: C# for .NET Framework 4.8. The island is drawn with GDI+, Control Center is WPF |
| `tests/` | tests, and the pictures drawn in every build |
| `config.default.json` | the settings a new user starts with |
| `icons.txt` | the icons, made from Microsoft's [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) by `tools/gen_icons.py` |
| `ytdlp-sites.txt.gz` | the video sites, made from yt-dlp by `tools/gen_ytdlp_sites.py` |
| `docs/`, `wiki/` | the website and this wiki |

## On GitHub

Every change to the app on `main` is built, tested and published as a new release, `v1.0.N`. So is a build every Monday, with the newest list of video sites. Older releases stay.

This wiki is copied from the folder `wiki/`. Edit it there: changes made on the wiki itself aren't kept.

**Refresh the video sites yourself**

```
pip install -U yt-dlp
python tools/gen_ytdlp_sites.py ytdlp-sites.txt.gz
build.bat
```
