"""Builds icons.txt from Microsoft's Fluent UI System Icons (https://github.com/microsoft/fluentui-system-icons, MIT License).
Only the icons DropDeck uses, in the sizes it draws, regular and filled. One line per icon:
"name<TAB>12r:path<TAB>12f:path<TAB>16r:path..." with paths reduced to absolute M, L, C and Z.
Usage: git clone --depth 1 --filter=blob:none --sparse https://github.com/microsoft/fluentui-system-icons fluent
       python tools/gen_icons.py fluent icons.txt"""
import glob, math, os, re, subprocess, sys
import xml.etree.ElementTree as ET

# DropDeck's name (they are saved in people's settings, so they stay) = Fluent's name.
# New ones go last: Control Center's icon list shows the last ones first.
NAMES = """copy=copy folder-input=folder_arrow_right folder=folder package=box folder-zip=folder_zip archive=archive image=image
video=video clapperboard=movies_and_tv audio-lines=device_eq music=music_note_2 link=link save=save file-text=document_text
cloud=cloud upload=arrow_upload download=arrow_download arrow-right-left=arrow_swap globe=globe clipboard=clipboard
terminal=window_console server=server history=history type=text_t scaling=resize check=checkmark circle-alert=error_circle
x=dismiss refresh-cw=arrow_sync share-2=share_android mail=mail printer=print pencil=edit trash-2=delete hard-drive=hard_drive
camera=camera star=star chevron-down=chevron_down arrow-down-to-line=arrow_download package-open=box_arrow_up
external-link=open shuffle=arrow_shuffle skip-back=previous skip-forward=next play=play pause=pause repeat=arrow_repeat_all
repeat-1=arrow_repeat_1 settings=settings monitor=desktop zap=flash wrench=wrench volume-2=speaker_2 volume-x=speaker_mute
volume-1=speaker_1 file=document pin=pin pin-off=pin_off info=info timer=timer hourglass=hourglass flag=flag
rotate-ccw=arrow_counterclockwise plus=add minus=subtract bell-ring=alert_on battery-charging=battery_charge
battery-low=battery_2 battery-warning=battery_warning plug-zap=plug_connected unplug=plug_disconnected headphones=headphones
speaker=speaker_box arrow-big-up=keyboard_shift arrow-big-up-dash=keyboard_shift_uppercase lock=lock_closed lock-open=lock_open
hash=number_symbol alarm-clock=clock_alarm alarm-clock-off=alert_off calendar=calendar chevron-left=chevron_left
chevron-right=chevron_right bluetooth=bluetooth bluetooth-connected=bluetooth_connected bluetooth-off=bluetooth_disabled
wifi=wifi_1 ethernet-port=virtual_network usb=usb_stick chevron-up=chevron_up mic=mic mic-off=mic_off video-off=video_off
sliders-horizontal=options radio-tower=live moon=weather_moon plane=airplane map-pin=location map-pin-off=location_off
leaf=leaf_two sticky-note=note layers=layer eye-off=eye_off power=power search=search
toggle-right=toggle_right toggle-left=toggle_left sun=weather_sunny lightbulb=lightbulb_filament lightbulb-off=lightbulb
shield=shield eye=eye tv=tv gamepad-2=games coffee=drink_coffee keyboard=keyboard mouse=keyboard_mouse
mouse-off=keyboard_mouse_off fan=weather_squalls bell=alert bell-off=alert_off app-window=window wifi-off=wifi_off
router=router""".split()
SIZES = (12, 16, 20)
BIG = {"music", "clapperboard", "clipboard", "search"}   # also shown at 24
N = {"M": 2, "L": 2, "H": 1, "V": 1, "C": 6, "S": 4, "Q": 4, "T": 2, "A": 7, "Z": 0}
NUM = re.compile(r"[\s,]*([+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)")

def commands(d):
    """(letter, numbers) one command at a time, repeated ones written out"""
    i, cmd = 0, None
    while True:
        while i < len(d) and d[i] in " ,\t\r\n": i += 1
        if i >= len(d): return
        if d[i].isalpha(): cmd = d[i]; i += 1
        elif cmd in "Mm": cmd = "L" if cmd == "M" else "l"
        v = []
        for k in range(N[cmd.upper()]):
            if cmd in "Aa" and k in (3, 4):            # arc flags may be packed ("011")
                while d[i] in " ,": i += 1
                v.append(int(d[i])); i += 1
            else:
                m = NUM.match(d, i); v.append(float(m[1])); i = m.end()
        yield cmd, v

def arc(x0, y0, rx, ry, rot, large, sweep, x1, y1):
    """an SVG arc as Bezier curves of at most 90 degrees"""
    if (x0, y0) == (x1, y1): return []
    rx, ry = abs(rx), abs(ry)
    if rx == 0 or ry == 0: return [("L", [x1, y1])]
    c, s = math.cos(math.radians(rot)), math.sin(math.radians(rot))
    dx, dy = (x0 - x1) / 2, (y0 - y1) / 2
    a, b = c * dx + s * dy, -s * dx + c * dy
    lam = a * a / rx / rx + b * b / ry / ry
    if lam > 1: rx *= math.sqrt(lam); ry *= math.sqrt(lam)
    den = rx * rx * b * b + ry * ry * a * a
    k = (-1 if large == sweep else 1) * math.sqrt(max(0, (rx * rx * ry * ry - den) / den))
    p, q = k * rx * b / ry, -k * ry * a / rx
    cx, cy = c * p - s * q + (x0 + x1) / 2, s * p + c * q + (y0 + y1) / 2
    t0, t1 = math.atan2((b - q) / ry, (a - p) / rx), math.atan2((-b - q) / ry, (-a - p) / rx)
    if sweep and t1 < t0: t1 += 2 * math.pi
    if not sweep and t1 > t0: t1 -= 2 * math.pi
    n = max(1, math.ceil(abs(t1 - t0) / (math.pi / 2) - 1e-6)); st = (t1 - t0) / n; h = 4 / 3 * math.tan(st / 4)
    at = lambda ux, uy: [cx + rx * ux * c - ry * uy * s, cy + rx * ux * s + ry * uy * c]
    out = []
    for i in range(n):
        u, w = t0 + i * st, t0 + (i + 1) * st
        out.append(("C", at(math.cos(u) - h * math.sin(u), math.sin(u) + h * math.cos(u))
                    + at(math.cos(w) + h * math.sin(w), math.sin(w) - h * math.cos(w)) + ([x1, y1] if i == n - 1 else at(math.cos(w), math.sin(w)))))
    return out

def simple(d):
    """the same path with absolute M, L, C and Z only"""
    out, x, y, sx, sy, ctrl, prev = [], 0, 0, 0, 0, None, ""
    for cmd, v in commands(d):
        C, rel = cmd.upper(), cmd.islower()
        if C == "H": v = [v[0] + (x if rel else 0), y]; C = "L"
        elif C == "V": v = [x, v[0] + (y if rel else 0)]; C = "L"
        elif C == "A": v = v[:5] + [v[5] + (x if rel else 0), v[6] + (y if rel else 0)]
        elif rel: v = [n + (y if i % 2 else x) for i, n in enumerate(v)]
        kind = C
        if C == "Z": out.append(("Z", [])); x, y = sx, sy; prev = "Z"; continue
        if C == "M": sx, sy = v
        if C in "ML": new = [(C, v)]
        if C == "C": new = [(C, v)]; ctrl = v[2:4]
        if C == "S":
            c1 = [2 * x - ctrl[0], 2 * y - ctrl[1]] if prev in ("C", "S") else [x, y]
            new = [("C", c1 + v)]; ctrl = v[0:2]
        if C in "QT":
            q = v[:2] if C == "Q" else [2 * x - ctrl[0], 2 * y - ctrl[1]] if prev in ("Q", "T") else [x, y]
            e = v[-2:]; ctrl = q
            new = [("C", [x + 2 / 3 * (q[0] - x), y + 2 / 3 * (q[1] - y), e[0] + 2 / 3 * (q[0] - e[0]), e[1] + 2 / 3 * (q[1] - e[1])] + e)]
        if C == "A": new = arc(x, y, *v)
        out += new; x, y = v[-2:]; prev = kind
    num = lambda n: re.sub(r"^(-?)0\.", r"\1.", ("%.2f" % n).rstrip("0").rstrip(".")) if abs(n) >= .005 else "0"
    s, last = "", ""
    for c, v in out:
        s += (c if c != last or c in "MZ" else " ") + " ".join(map(num, v)); last = c
    return s

def art(file, size):
    root = ET.parse(file).getroot()
    assert root.get("viewBox") == "0 0 %d %d" % (size, size), file
    parts, rules = [], set()
    for e in root.iter():
        tag = e.tag.split("}")[-1]
        if tag == "svg": continue
        assert tag == "path" and not set(e.attrib) - {"d", "fill", "fill-rule", "clip-rule"}, (file, tag, e.attrib)
        parts.append(simple(e.get("d"))); rules.add(e.get("fill-rule", "nonzero"))
    assert len(rules) == 1, (file, rules)
    return ("e" if rules == {"evenodd"} else "") + "".join(parts)

src, dst = sys.argv[1], sys.argv[2]
want, lines = [], []
for pair in NAMES:
    name, fluent = pair.split("=")
    for size in SIZES + ((24,) if name in BIG else ()):
        want += ["/assets/*/SVG/ic_fluent_%s_%d_%s.svg" % (fluent, size, style) for style in ("regular", "filled")]
subprocess.run(["git", "-C", src, "sparse-checkout", "set", "--no-cone", "--stdin"], input="\n".join(want), text=True, check=True)
commit = subprocess.run(["git", "-C", src, "rev-parse", "--short=10", "HEAD"], capture_output=True, text=True, check=True).stdout.strip()
files = {os.path.basename(f): f for f in glob.glob(os.path.join(src, "assets", "*", "SVG", "*.svg"))}
for pair in NAMES:
    name, fluent = pair.split("=")
    line = name
    for size in SIZES + ((24,) if name in BIG else ()):
        for style in ("regular", "filled"):
            f = files.get("ic_fluent_%s_%d_%s.svg" % (fluent, size, style))   # not every icon is drawn in every size
            if f: line += "\t%d%s:%s" % (size, style[0], art(f, size))
    assert "\t20r:" in line and "\t20f:" in line, name
    lines.append(line)
head = "# Fluent UI System Icons (https://github.com/microsoft/fluentui-system-icons), MIT License, Copyright (c) 2020 Microsoft Corporation. Made by tools/gen_icons.py from commit " + commit
open(dst, "w", encoding="utf-8", newline="\n").write("\n".join([head] + lines) + "\n")
print(len(lines), "icons,", os.path.getsize(dst), "bytes ->", dst)
