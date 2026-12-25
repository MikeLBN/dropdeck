"""Takes the pictures for the readme, website and wiki: starts the real DropDeck.exe on this PC's desktop, uses it with
a real mouse and saves the screen. Meant for GitHub's Windows machine (.github/workflows/screenshots.yml): it changes
the wallpaper, the resolution and the clipboard.   usage: python shots.py DropDeck.exe OUTDIR"""
import ctypes as C, ctypes.wintypes as W, json, math, os, subprocess, sys, time, urllib.parse, urllib.request
from PIL import Image, ImageDraw, ImageFilter, ImageGrab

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

def wallpaper():
    small = Image.new('RGB', (320, 200)); px = small.load()
    for y in range(200):
        for x in range(320):
            a = .5 + .5 * math.sin(x / 95 + y / 70); b = .5 + .5 * math.sin(x / 60 - y / 110 + 2)
            px[x, y] = (int(38 + 70 * a + 60 * b), int(58 + 50 * a), int(120 + 60 * b))
    p = os.path.join(work, 'Wallpaper.png')
    small.filter(ImageFilter.GaussianBlur(8)).resize((SW, SH), Image.BICUBIC).save(p)
    u.SystemParametersInfoW(20, 0, p, 3)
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
    try: f()
    except Exception as e: print('SCENE FAILED', f.__name__, repr(e), flush=True); shot('failed-' + f.__name__)
    mouse(4); away()

def idle():
    shot('idle')
    scale(1.35); open_island(); shot('open'); away()
    cfg['island']['style'] = 'notch'; scale(2.0); shot('notch-idle'); scale(1.35); open_island(); shot('notch-open'); away()
    cfg['island'].pop('style'); write()

def clocks():
    scale(1.35); open_island(); click(*at(60, 34)); time.sleep(.8); shot('clocks'); away(); open_island(); click(*at(60, 52)); time.sleep(.8); shot('calendar')

def music():
    q = {'action': 'query', 'format': 'json', 'generator': 'search', 'gsrnamespace': 6, 'gsrlimit': 20, 'gsrsearch': 'Gymnopedie Satie filetype:audio',
         'prop': 'imageinfo', 'iiprop': 'url|extmetadata|size'}
    r = urllib.request.Request('https://commons.wikimedia.org/w/api.php?' + urllib.parse.urlencode(q), headers={'User-Agent': 'app-screenshots/1.0'})
    got = json.load(urllib.request.urlopen(r, timeout=30))
    if 'query' not in got: print(got)
    pages = got['query']['pages'].values()
    pick = None
    for p in pages:
        i = p['imageinfo'][0]; m = i['extmetadata']; lic = m.get('LicenseShortName', {}).get('value', '')
        print('  found:', p['title'], '|', lic, '|', i['size'], '|', m.get('Artist', {}).get('value', '')[:120])
        if pick is None and lic.lower() in ('public domain', 'cc0', 'pd') and '1' in p['title']: pick = i['url']
    print('playing', pick)
    f = os.path.join(work, 'music' + os.path.splitext(urllib.parse.urlparse(pick).path)[1])
    r = urllib.request.Request(pick, headers={'User-Agent': 'app-screenshots/1.0'}); open(f, 'wb').write(urllib.request.urlopen(r, timeout=60).read())
    page = os.path.join(work, 'player.html')
    open(page, 'w', encoding='utf-8').write("""<!doctype html><meta charset=utf-8><title>Gymnop\u00e9die No. 1</title><body style="background:#223"><audio id=a controls autoplay src="%s"></audio>
<script>navigator.mediaSession.metadata=new MediaMetadata({title:'Gymnop\u00e9die No. 1',artist:'Erik Satie'});
for (const k of ['previoustrack','nexttrack']) navigator.mediaSession.setActionHandler(k,()=>{});a.play();</script>""" % os.path.basename(f))
    edge = os.path.expandvars(r'%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe')
    p = subprocess.Popen([edge, '--no-first-run', '--no-default-browser-check', '--user-data-dir=' + os.path.join(work, 'edge'), '--autoplay-policy=no-user-gesture-required',
                          '--window-position=0,700', '--window-size=600,300', '--app=file:///' + page.replace('\\', '/')])
    time.sleep(9); scale(2.0); shot('music-idle'); scale(1.35); open_island(); time.sleep(1); shot('music-open'); away()
    subprocess.run(['taskkill', '/IM', 'msedge.exe', '/F'], capture_output=True); time.sleep(1)

def clip():
    scale(2.0); copy_text('https://www.youtube.com/watch?v=aqz-KE-bpKQ'); time.sleep(.9); shot('copied')
    scale(1.6); copy_text('https://www.youtube.com/watch?v=aqz-KE-bpKQ '); time.sleep(.6); move(SW // 2, 25 * S); time.sleep(1.8); shot('copied-open')

def drag():
    from PIL import Image
    pic = os.path.join(work, 'Files'); os.makedirs(pic, exist_ok=True)
    Image.open(os.path.join(work, 'Wallpaper.png')).convert('RGB').save(os.path.join(pic, 'Wallpaper.png'))
    subprocess.Popen(['explorer.exe', pic]); time.sleep(4)
    ps("$s=(New-Object -ComObject Shell.Application).Windows(); foreach($w in $s){ $w.Left=%d; $w.Top=%d; $w.Width=900; $w.Height=460 }" % (SW // 2 - 450, SH - 520)); time.sleep(1)
    shot('drag-0')
    ps("$s=(New-Object -ComObject Shell.Application).Windows(); foreach($w in $s){ $w.Document.CurrentViewMode=1; $w.Document.IconSize=96 }"); time.sleep(1.5)
    shot('drag-1')
    r = ps("""Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes;$c=New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)
$w=[Windows.Automation.AutomationElement]::RootElement.FindAll('Descendants',$c);foreach($e in $w){$b=$e.Current.BoundingRectangle; "$($e.Current.Name)|$([int]($b.X+$b.Width/2))|$([int]($b.Y+$b.Height/3))"}""")
    print(r.stdout, r.stderr[:300])
    hit = [l.split('|') for l in r.stdout.splitlines() if l.startswith('Wallpaper')]
    x, y = int(hit[-1][1]), int(hit[-1][2])
    scale(1.6); move(x, y); time.sleep(.3); mouse(2); time.sleep(.2); move(x + 30, y - 30, .3); move(x + 60, y - 120, .5); time.sleep(.8); shot('drag-pill')
    move(SW // 2, 40 * S, .7); time.sleep(1.2); shot('drag-open')
    move(*at(110, 130)); time.sleep(.8); shot('drag-hover')

def history():
    cfg['clipHistory']['enabled'] = True; scale(1.6)
    copy_text('DropDeck: a dynamic island for Windows'); time.sleep(1); copy_text('https://github.com/MikeLBN/dropdeck'); time.sleep(1)
    ps("Add-Type -AssemblyName System.Windows.Forms,System.Drawing;$i=[Drawing.Image]::FromFile('%s');[Windows.Forms.Clipboard]::SetImage($i);Start-Sleep 1" % os.path.join(work, 'Wallpaper.png')); time.sleep(1)
    ps("Add-Type -AssemblyName System.Windows.Forms;$c=New-Object Collections.Specialized.StringCollection;[void]$c.Add('%s');[Windows.Forms.Clipboard]::SetFileDropList($c);Start-Sleep 1" % os.path.join(work, 'Wallpaper.png')); time.sleep(1)
    copy_text('C:\\Tools\\DropDeck'); away(); time.sleep(4)
    keys(0x5B, 0x12, 0x56); time.sleep(1.5); shot('history'); keys(0x1B)
    move(SW // 2, 25 * S); time.sleep(1); click(SW // 2, 25 * S, right=True); time.sleep(1); shot('menu'); keys(0x1B)

def control_center():
    p = subprocess.Popen([exe, '--settings']); time.sleep(6)
    r = ps("""Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes;$c=New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty,%d)
$w=[Windows.Automation.AutomationElement]::RootElement.FindFirst('Children',$c);$b=$w.Current.BoundingRectangle;"WIN|$([int]$b.X)|$([int]$b.Y)|$([int]$b.Width)|$([int]$b.Height)"
$c=New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::RadioButton)
foreach($e in $w.FindAll('Descendants',$c)){$b=$e.Current.BoundingRectangle; "$($e.Current.Name)|$([int]($b.X+$b.Width/2))|$([int]($b.Y+$b.Height/2))"}""" % p.pid)
    print(r.stdout, r.stderr[:300]); shot('cc-0')
    rows = [l.split('|') for l in r.stdout.splitlines() if '|' in l]
    json.dump(rows, open(os.path.join(out, 'cc.json'), 'w'))
    left = min(int(n[1]) for n in rows[1:])     # the page list, top to bottom (its buttons have no names for UI Automation)
    nav = [n for n in rows[1:] if int(n[1]) == left]
    for name, n in zip(('calendar', 'alarms', 'general', 'island', 'notifications', 'clipboard', 'clipboard-history', 'folders', 'actions', 'tools', 'about'), nav):
        click(int(n[1]), int(n[2])); time.sleep(.9); shot('cc-' + name)
    p.kill()

for f in (idle, clocks, music, clip, drag, history, control_center):
    if scene(f.__name__): guard(f)
log = os.path.join(os.environ['LOCALAPPDATA'], 'DropDeck', 'logs')
for n in os.listdir(log) if os.path.isdir(log) else []: print('LOG', n, open(os.path.join(log, n), encoding='utf-8', errors='replace').read()[:1500])
subprocess.run(['taskkill', '/IM', 'DropDeck.exe', '/F'], capture_output=True)
