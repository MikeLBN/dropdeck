import os, sys
src = open('tools/screenshots/shots.py', encoding='utf-8').read().split('\ndef opened():')[0]
exec(compile(src, 'shots', 'exec'))
lamp = os.path.join(work, 'My Lamp', 'lamp.exe'); os.makedirs(os.path.dirname(lamp), exist_ok=True)
fw = os.path.join(os.environ['WINDIR'], 'Microsoft.NET', 'Framework64', 'v4.0.30319', 'csc.exe')
print(subprocess.run([fw, '/nologo', '/target:winexe', '/out:' + lamp, 'try\\Lamp.cs'], capture_output=True, text=True).stdout)
def val(): p = os.path.join(os.path.dirname(lamp), 'lamp.txt'); return open(p).read() if os.path.exists(p) else 'off'
def disk(): return json.load(open(cfgpath, encoding='utf-8-sig'))['island']
offer = os.path.join(work, 'offer.json')
json.dump({'id': 'lamp', 'name': 'Desk lamp', 'icon': 'lightbulb', 'iconOff': 'lightbulb-off', 'on': '"%s" on' % lamp, 'off': '"%s" off' % lamp, 'state': '"%s" state' % lamp, 'textOn': 'warm'}, open(offer, 'w'))
minimize()
subprocess.Popen([exe, '--add-toggle', offer]); time.sleep(7); shot('cc-added')
i = disk(); print('CHECK added', i.get('toggles'), i['quick'])
def windows():
    r = []; PROC = C.WINFUNCTYPE(C.c_bool, W.HWND, W.LPARAM)
    def each(h, l):
        b = C.create_unicode_buffer(200); u.GetWindowTextW(h, b, 200)
        if u.IsWindowVisible(h) and b.value: r.append((h, b.value))
        return True
    u.EnumWindows(PROC(each), 0); return r
def close_cc():
    for h, t in windows():
        if t == 'DropDeck Control Center': u.PostMessageW(W.HWND(h), 0x10, 0, 0)
    time.sleep(2)
def offer_again(): subprocess.Popen([exe, '--add-toggle', offer]); time.sleep(3)
offer_again(); print('CHECK offered twice', len(disk()['toggles']), disk()['quick'])
close_cc(); away()
cfg = json.load(open(cfgpath, encoding='utf-8-sig'))
wallpaper()
open_island(); shot('open-off')
# where it is: the third quick setting under the date, found from the layout: 36 px apart in island units
im = None
def find():
    return at(PX, PY)
PX = 24 + 16 + 15 + 36 * 2 - 5; PY = 16 + 2 * 36 + 15 + 8
for k in range(3):
    move(*at(PX, PY), secs=.3); time.sleep(.6)
    shot('hover-%d' % k)
    break
click(*at(PX, PY)); time.sleep(.15); shot('click-150ms'); time.sleep(1.5); shot('open-on'); print('CHECK after click', val())
subprocess.run([lamp, 'flip']); time.sleep(1.2); shot('flipped-elsewhere'); print('CHECK flipped elsewhere', val())
away(); time.sleep(1)
subprocess.run([lamp, 'flip']); time.sleep(.5); open_island(); time.sleep(.6); shot('reopened'); print('CHECK reopened', val()); away()
print('CHECK consoles', [t for h, t in windows()])
# Control Center: the page, its icon list, Check
subprocess.Popen([exe, '--settings']); time.sleep(4)
offer_again(); shot('cc')
r = W.RECT(); h = [h for h, t in windows() if t == 'DropDeck Control Center'][0]; u.GetWindowRect(W.HWND(h), C.byref(r)); print('cc', r.left, r.top, r.right, r.bottom)
json.dump([r.left, r.top, r.right, r.bottom], open(os.path.join(out, 'cc.json'), 'w'))
for name in (sys.argv[4].split(';') if len(sys.argv) > 4 else []):
    x, y, n = name.split(','); click(r.left + int(x), r.top + int(y)); time.sleep(1.5); shot('cc-' + n)
close_cc()
subprocess.run(['taskkill', '/IM', 'DropDeck.exe', '/F'], capture_output=True)
