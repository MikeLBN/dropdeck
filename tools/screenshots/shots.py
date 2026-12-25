"""Takes the pictures for the readme, website and wiki: starts the real DropDeck.exe on this PC's desktop, uses it with
a real mouse and saves the screen. Meant for GitHub's Windows machine (.github/workflows/screenshots.yml): it changes
the wallpaper, the resolution and the clipboard.   usage: python shots.py DropDeck.exe OUTDIR"""
import ctypes as C, ctypes.wintypes as W, json, os, subprocess, sys, time, traceback, urllib.parse, urllib.request
from PIL import Image, ImageGrab

sys.stdout.reconfigure(encoding='utf-8', errors='replace')
exe, out = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2])
only = sys.argv[3].split(',') if len(sys.argv) > 3 and sys.argv[3] else None
os.makedirs(out, exist_ok=True)
u = C.WinDLL('user32', use_last_error=True)
u.SetProcessDPIAware()
cfgdir = os.path.join(os.environ['APPDATA'], 'DropDeck'); cfgpath = os.path.join(cfgdir, 'config.json')
here = os.path.dirname(os.path.abspath(__file__))
work = r'C:\Demo'; os.makedirs(work, exist_ok=True)

# ---- screen -------------------------------------------------------------------------------------
class DEVMODE(C.Structure):
    _fields_ = [('name', W.WCHAR * 32), ('sv', W.WORD), ('dv', W.WORD), ('size', W.WORD), ('extra', W.WORD), ('fields', W.DWORD),
                ('x', W.LONG), ('y', W.LONG), ('orient', W.DWORD), ('fixed', W.DWORD), ('color', C.c_short), ('duplex', C.c_short), ('yres', C.c_short),
                ('tt', C.c_short), ('collate', C.c_short), ('form', W.WCHAR * 32), ('logpix', W.WORD), ('bpp', W.DWORD), ('w', W.DWORD), ('h', W.DWORD),
                ('flags', W.DWORD), ('freq', W.DWORD), ('pad', W.DWORD * 8)]
def resolution():
    modes, i, m = set(), 0, DEVMODE(); m.size = C.sizeof(m)
    while u.EnumDisplaySettingsW(None, i, C.byref(m)): modes.add((m.w, m.h)); i += 1
    print('modes', sorted(modes))
    for w, h in ((2560, 1600), (1920, 1200), (1920, 1080), (1600, 1200)):
        if (w, h) in modes:
            m = DEVMODE(); m.size = C.sizeof(m); m.w, m.h, m.fields = w, h, 0x180000
            if u.ChangeDisplaySettingsW(C.byref(m), 0) == 0: break
    time.sleep(2)
    return u.GetSystemMetrics(0), u.GetSystemMetrics(1)
SW, SH = resolution(); print('screen', SW, SH)

FLAT = (197, 201, 214)
def wallpaper(flat=False):
    """a soft gradient, or one flat color that crop.py can take away"""
    small = Image.new('RGB', (64, 64)); px = small.load()
    for y in range(64):
        for x in range(64):
            q = (x * .55 + y * .45) / 63 * 2; a, b, c = (221, 228, 248), (190, 203, 240), (203, 190, 232)
            u0, v, k = (a, b, q) if q < 1 else (b, c, q - 1)
            px[x, y] = FLAT if flat else tuple(int(u0[i] + (v[i] - u0[i]) * k) for i in range(3))
    p = os.path.join(work, 'Flat.png' if flat else 'Wallpaper.png')
    small.resize((SW, SH), Image.BICUBIC).save(p)
    u.SystemParametersInfoW(20, 0, p, 3); time.sleep(1)
wallpaper()

# ---- mouse and keyboard ----------------------------------------------------------------------------
class MI(C.Structure): _fields_ = [('dx', W.LONG), ('dy', W.LONG), ('data', C.c_long), ('flags', W.DWORD), ('time', W.DWORD), ('extra', C.c_size_t)]
class KI(C.Structure): _fields_ = [('vk', W.WORD), ('scan', W.WORD), ('flags', W.DWORD), ('time', W.DWORD), ('extra', C.c_size_t)]
class UN(C.Union): _fields_ = [('mi', MI), ('ki', KI)]
class INPUT(C.Structure): _fields_ = [('type', W.DWORD), ('u', UN)]
def send(i): u.SendInput(1, C.byref(i), C.sizeof(INPUT))
def mouse(flags, x=0, y=0, data=0): send(INPUT(0, UN(mi=MI(x, y, data, flags, 0, 0))))
def pos(): p = W.POINT(); u.GetCursorPos(C.byref(p)); return p.x, p.y
def move(x, y, secs=.35):
    x0, y0 = pos(); n = max(2, int(secs * 60))
    for i in range(1, n + 1):
        t = i / n; t = t * t * (3 - 2 * t); X, Y = x0 + (x - x0) * t, y0 + (y - y0) * t
        mouse(0x8001, int((X + .5) * 65536 / SW), int((Y + .5) * 65536 / SH)); time.sleep(1 / 60)
def click(x, y, right=False): move(x, y); time.sleep(.15); mouse(8 if right else 2); time.sleep(.06); mouse(16 if right else 4); time.sleep(.3)
def keys(*vks):
    for v in vks: send(INPUT(1, UN(ki=KI(v, 0, 0, 0, 0))))
    for v in reversed(vks): send(INPUT(1, UN(ki=KI(v, 0, 2, 0, 0))))
    time.sleep(.3)
def shot(name): ImageGrab.grab(include_layered_windows=True).save(os.path.join(out, name + '.png')); print('shot', name, flush=True)

# ---- DropDeck ---------------------------------------------------------------------------------------
cfg = None
def write():
    with open(cfgpath, 'w', encoding='utf-8') as f: json.dump(cfg, f, indent=2, ensure_ascii=False)
    time.sleep(1.5)
S = 1.0
def scale(s):
    global S; S = s; cfg['scale'] = s; write()
def at(px, py):
    """a place on the opened island, in its own units (476 wide with its margin, from the top of the screen)"""
    return SW // 2 + (px - 238) * S, py * S
def away(): move(SW * .78, SH * .7); time.sleep(1.2)
def open_island(): move(SW // 2, 30 * S); time.sleep(1.8)
def ps(cmd): return subprocess.run(['powershell', '-NoProfile', '-STA', '-Command', cmd], capture_output=True, text=True, timeout=60)
def copy_text(t): ps("Set-Clipboard -Value '%s'" % t.replace("'", "''"))
def scene(name): return only is None or name in only

os.makedirs(cfgdir, exist_ok=True)
subprocess.Popen([exe]); time.sleep(6)
cfg = json.load(open(cfgpath, encoding='utf-8-sig')); print('settings version', cfg.get('version'))
cfg['autoUpdateCheck'] = False
scale(2.0)
move(SW * .78, SH * .7)

def guard(f):
    try: close_dialogs(); f()
    except Exception as e: print('SCENE FAILED', f.__name__, repr(e), flush=True); traceback.print_exc(); shot('failed-' + f.__name__)
    mouse(4); away()

LINK = 'https://www.youtube.com/watch?v=aqz-KE-bpKQ'    # Big Buck Bunny, a free film
def close_dialogs():
    """some of GitHub's machines start with a system dialog open: close them, the inner ones first"""
    PROC = C.WINFUNCTYPE(C.c_bool, W.HWND, W.LPARAM)
    for _ in range(4):
        found = []
        def each(h, l):
            n = C.create_unicode_buffer(64); u.GetClassNameW(h, n, 64)
            if n.value == '#32770' and u.IsWindowVisible(h): found.append(h)
            return True
        u.EnumWindows(PROC(each), 0)
        if not found: return
        print('closing', len(found), 'dialogs')
        for h in found: u.PostMessageW(W.HWND(h), 0x10, 0, 0)
        time.sleep(1)
def minimize(): close_dialogs(); ps('(New-Object -ComObject Shell.Application).MinimizeAll()'); time.sleep(1)

def opened():
    scale(2.0); open_island(); shot('open'); click(*at(60, 45)); time.sleep(.6); click(*at(219, 156)); time.sleep(.8); shot('timer')
    away(); open_island(); click(*at(60, 45)); time.sleep(.5); away()                      # close the clock tools again
    scale(1.6); open_island(); click(*at(60, 75)); time.sleep(.8); shot('calendar'); click(*at(60, 75)); away()

def flat():
    wallpaper(True); scale(2.0); shot('flat-idle')
    copy_text(LINK); time.sleep(.9); shot('flat-copied'); move(SW // 2, 25 * S); time.sleep(1.8); shot('flat-copied-open'); click(*at(238, 125)); time.sleep(.8); shot('flat-copied-download'); away(); time.sleep(4)
    cfg['island']['style'] = 'notch'; write(); shot('flat-notch-idle'); move(SW // 2, 12); time.sleep(.5); click(SW // 2, 12, right=True); time.sleep(1); shot('flat-notch-menu'); keys(0x1B); away()
    cfg['island'].pop('style'); write()

def music():
    q = {'action': 'query', 'format': 'json', 'titles': 'File:Erik Satie - gymnopedies - la 1 ere. lent et douloureux.ogg', 'prop': 'imageinfo', 'iiprop': 'url|extmetadata'}
    r = urllib.request.Request('https://commons.wikimedia.org/w/api.php?' + urllib.parse.urlencode(q), headers={'User-Agent': 'app-screenshots/1.0'})
    i = list(json.load(urllib.request.urlopen(r, timeout=30))['query']['pages'].values())[0]['imageinfo'][0]
    print('license:', i['extmetadata']['LicenseShortName']['value'])
    f = os.path.join(work, 'music.ogg')
    r = urllib.request.Request(i['url'], headers={'User-Agent': 'app-screenshots/1.0'}); open(f, 'wb').write(urllib.request.urlopen(r, timeout=60).read())
    page = os.path.join(work, 'player.html')
    open(page, 'w', encoding='utf-8').write("""<!doctype html><meta charset=utf-8><title>Gymnop\u00e9die No. 1</title><body><audio id=a controls autoplay src="music.ogg"></audio>
<script>navigator.mediaSession.metadata=new MediaMetadata({title:'Gymnop\u00e9die No. 1',artist:'Erik Satie'});
for (const k of ['previoustrack','nexttrack']) navigator.mediaSession.setActionHandler(k,()=>{});a.play();a.currentTime=40;</script>""")
    edge = os.path.expandvars(r'%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe')
    subprocess.Popen([edge, '--no-first-run', '--no-default-browser-check', '--user-data-dir=' + os.path.join(work, 'edge'), '--autoplay-policy=no-user-gesture-required',
                      '--window-position=0,800', '--window-size=500,200', '--app=file:///' + page.replace('\\', '/')])
    time.sleep(8); cfg['island']['quick'] = ['mic']; wallpaper(True); scale(2.0); shot('music-idle'); wallpaper(); open_island(); time.sleep(1); shot('music-open'); away()
    subprocess.run(['taskkill', '/IM', 'msedge.exe', '/F'], capture_output=True); cfg['island']['quick'] = ['mic', 'cam']; write()

def drag():
    pic = os.path.join(work, 'Files'); os.makedirs(pic, exist_ok=True)
    Image.open(os.path.join(work, 'Wallpaper.png')).save(os.path.join(pic, 'Wallpaper.png'))
    subprocess.Popen(['explorer.exe', pic]); time.sleep(4)
    ps("$s=(New-Object -ComObject Shell.Application).Windows(); foreach($w in $s){ $w.Left=%d; $w.Top=%d; $w.Width=1100; $w.Height=420; $w.Document.CurrentViewMode=1; $w.Document.IconSize=96 }" % (SW // 2 - 550, SH - 470)); time.sleep(1.5)
    r = ps("""Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes;$c=New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)
$w=[Windows.Automation.AutomationElement]::RootElement.FindAll('Descendants',$c);foreach($e in $w){$b=$e.Current.BoundingRectangle; "$($e.Current.Name)|$([int]($b.X+$b.Width/2))|$([int]($b.Y+$b.Height/3))"}""")
    hit = [l.split('|') for l in r.stdout.splitlines() if l.startswith('Wallpaper')]
    x, y = int(hit[-1][1]), int(hit[-1][2])
    for wall, s in ((True, 2.0), (False, 1.5)):
        wallpaper(wall); scale(s); move(x, y); time.sleep(.3); mouse(2); time.sleep(.2); move(x + 30, y - 30, .3); move(x + 60, y - 60, .5); time.sleep(.8); shot('flat-drag-pill' if wall else 'drag-pill')
        if not wall: move(SW // 2, 40 * S, .7); time.sleep(1.2); move(*at(90, 215)); shot('drag-open'); time.sleep(1.2); shot('drag-convert')
        keys(0x1B); mouse(4); away()
    minimize()

def history():
    wallpaper(True); cfg['clipHistory']['enabled'] = True; scale(1.6)
    copy_text('DropDeck: a dynamic island for Windows'); time.sleep(1); copy_text('https://github.com/MikeLBN/dropdeck'); time.sleep(1)
    ps("Add-Type -AssemblyName System.Windows.Forms,System.Drawing;$i=[Drawing.Image]::FromFile('%s');[Windows.Forms.Clipboard]::SetImage($i);Start-Sleep 1" % os.path.join(work, 'Wallpaper.png')); time.sleep(1)
    ps("Add-Type -AssemblyName System.Windows.Forms;$c=New-Object Collections.Specialized.StringCollection;[void]$c.Add('%s');[Windows.Forms.Clipboard]::SetFileDropList($c);Start-Sleep 1" % os.path.join(work, 'Wallpaper.png')); time.sleep(1)
    copy_text(LINK); away(); time.sleep(4); shot('flat-empty')
    keys(0x5B, 0x12, 0x56); time.sleep(1.5); shot('flat-history'); keys(0x1B)

def toggles():
    """a quick toggle of your own that really does something: Windows' dark mode for apps"""
    global cfg
    key = r'HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize /v AppsUseLightTheme'
    f = os.path.join(work, 'dark-mode.json')
    json.dump({'id': 'dark', 'name': 'Dark mode', 'icon': 'moon', 'iconOff': 'sun', 'on': 'reg add ' + key + ' /t REG_DWORD /d 0 /f',
               'off': 'reg add ' + key + ' /t REG_DWORD /d 1 /f', 'state': 'reg query ' + key, 'stateText': '0x0'}, open(f, 'w', encoding='utf-8'))
    wallpaper(); scale(1.25)
    subprocess.Popen([exe, '--add-toggle', f]); time.sleep(6); shot('toggles-page')
    keys(0x12, 0x73); time.sleep(2)                                                        # Alt+F4 closes Control Center
    cfg = json.load(open(cfgpath, encoding='utf-8-sig')); print('toggles', cfg['island'].get('toggles'), cfg['island'].get('quick'))
    pic = os.path.join(work, 'Files'); os.makedirs(pic, exist_ok=True)
    Image.open(os.path.join(work, 'Wallpaper.png')).save(os.path.join(pic, 'Wallpaper.png'))
    subprocess.Popen(['explorer.exe', pic]); time.sleep(4)
    ps("$s=(New-Object -ComObject Shell.Application).Windows(); foreach($w in $s){ $w.Left=%d; $w.Top=%d; $w.Width=1100; $w.Height=420; $w.Document.CurrentViewMode=1; $w.Document.IconSize=96 }" % (SW // 2 - 550, 400)); time.sleep(1.5)
    scale(2.0); open_island(); move(*at(437, 75)); time.sleep(1); shot('toggle-off')
    click(*at(437, 75)); time.sleep(3); shot('toggle-on'); print(ps('reg query ' + key.replace(' /v', '" /v').replace('HKCU', '"HKCU')).stdout)
    click(*at(437, 75)); time.sleep(3); shot('toggle-off-again'); away()
    minimize(); cfg['island']['quick'] = ['mic', 'cam']; cfg['island'].pop('toggles', None); write()

minimize()
for f in (opened, music, flat, drag, history, toggles):
    if scene(f.__name__): guard(f)
log = os.path.join(os.environ['LOCALAPPDATA'], 'DropDeck', 'logs')
for n in os.listdir(log) if os.path.isdir(log) else []: print('LOG', n, open(os.path.join(log, n), encoding='utf-8', errors='replace').read()[:1500])
subprocess.run(['taskkill', '/IM', 'DropDeck.exe', '/F'], capture_output=True)
