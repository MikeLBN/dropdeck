Round buttons in the open island. Choose which show in **Control Center › Quick toggles**, and drag them anywhere in the island.

| Built-in | What it does |
|---|---|
| **Microphone** | mutes every microphone |
| **Camera** | blocks apps from the camera |
| **Bluetooth**, **Mobile hotspot**, **Airplane mode** | switch them in Windows |
| **Night light** | DropDeck's own warm screen. Windows has no switch for its night light |
| **Location** | Windows' "let apps access your location" |
| **Energy saver** | switches it on battery. Plugged in, it opens Windows' settings |
| **Notes** | shows or hides your notes |

The closed island shows the microphone and camera only while something uses them, in red when they're muted or blocked.

Any program or command can be a toggle too, and it shows whether it's really on.

<img src="https://raw.githubusercontent.com/MikeLBN/dropdeck/main/docs/img/toggle.webp" width="560" alt="The open island with a toggle for Windows' dark mode, off and on">

## Add your own

1. Open **Control Center › Quick toggles** and click **Add**.
2. Give it a name and an icon, or two: one for on, one for off.
3. Fill in the commands and click **Check** to try the one that reads the state.

<img src="https://raw.githubusercontent.com/MikeLBN/dropdeck/main/docs/img/toggles-page.webp" width="640" alt="The page Quick toggles in Control Center">

| Field | Meaning |
|---|---|
| **Turn on**, **Turn off** | a program with its arguments, a shortcut or an address like `ms-settings:display`. No **Turn off**: every click runs **Turn on** |
| **Read the state** | a command that says whether it's on. Exit code 0 is on, 1 is off, anything else is "not available" |
| **Or: on when it prints** | it's on when the command's output has this text, whatever the exit code |
| **When on**, **When off** | words to show in place of "on" and "off" |

Without **Read the state**, the toggle follows your clicks.

No console window opens. For things that only a command prompt or PowerShell knows, start with `cmd /c` or `powershell -Command`.

If a program is missing or a command fails, the island says so next to the name.

## When it reads the state

When the island opens, after a click, and while it stays open: every 5 seconds with the mouse on it, every 30 without. Never while it's closed. A command that takes longer than 4 seconds is ended.

## Example: Windows' dark mode for apps

In the [settings file](https://github.com/MikeLBN/dropdeck/wiki/Settings-file), toggles are in `island.toggles`. `island.quick` lists the ones that show, as `t.` and the `id`.

```json
"quick": ["mic", "cam", "t.dark"],
"toggles": [
  {
    "id": "dark", "name": "Dark mode", "icon": "moon", "iconOff": "sun",
    "on": "reg add HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize /v AppsUseLightTheme /t REG_DWORD /d 0 /f",
    "off": "reg add HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize /v AppsUseLightTheme /t REG_DWORD /d 1 /f",
    "state": "reg query HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize /v AppsUseLightTheme",
    "stateText": "0x0"
  }
]
```

Windows that are already open may turn dark only after you open them again.

`textOn` and `textOff` are the words for on and off. Hover an icon in Control Center's list for its name.

## For your own programs

- `DropDeck.exe --add-toggle FILE` adds a toggle and shows it in Control Center. `FILE` is one toggle as JSON, with the keys above. The same `id` again only updates its commands
- When something changed, tell DropDeck and an open island reads its toggles again at once:

```c
PostMessage(HWND_BROADCAST, RegisterWindowMessage(L"DropDeck.Toggles"), 0, 0);
```
