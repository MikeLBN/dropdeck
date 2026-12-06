"""Regenerate ytdlp-sites.txt.gz from the installed yt-dlp (pip install -U yt-dlp).
Each line: extractor name <TAB> URL regex (Python syntax; DropDeck converts it to .NET)."""
import gzip, re, sys
from yt_dlp.extractor import gen_extractor_classes

out, seen = [], set()
for ie in gen_extractor_classes():
    name = getattr(ie, 'IE_NAME', ie.__name__)
    if not ie.working() or name.lower() in ('generic',) or ie.__name__ == 'GenericIE':
        continue
    pats = getattr(ie, '_VALID_URL', None)
    if not pats:
        continue
    if isinstance(pats, str):
        pats = [pats]
    for p in pats:
        if not isinstance(p, str) or not p.strip():
            continue
        # skip pseudo-URL extractors (ytsearch:, ytuser: …) — not http links
        if not re.search(r'https?|//', p[:200]):
            continue
        # keep line breaks (verbose patterns use # comments to end of line): encode as \x01
        p = p.replace('\r', '').replace('\t', ' ').replace('\n', '\x01')
        key = (name, p)
        if key in seen:
            continue
        seen.add(key)
        out.append(name + '\t' + p)

if '--tests' in sys.argv:
    import json
    tests = []
    for ie in gen_extractor_classes():
        if not ie.working() or ie.__name__ == 'GenericIE': continue
        for t in (getattr(ie, '_TESTS', None) or []):
            u = t.get('url') if isinstance(t, dict) else None
            if isinstance(u, str) and u.startswith('http'):
                tests.append(u)
    open('/tmp/yt_tests.txt', 'w').write('\n'.join(tests))
    sys.argv.remove('--tests')

dest = sys.argv[1] if len(sys.argv) > 1 else 'ytdlp-sites.txt.gz'
with gzip.open(dest, 'wt', encoding='utf-8') as f:
    f.write('\n'.join(out))
print(len(out), 'patterns ->', dest)
