from pathlib import Path
from hashlib import sha256
import json, re
root=Path(__file__).resolve().parents[3]
pkg=root/'Release/GCMS-1.0.2-rc9'
results={'listed':0,'passed':0,'missing':[],'mismatch':[],'unreadable':[]}
for line in (pkg/'SHA256SUMS.txt').read_text(encoding='utf-8-sig').splitlines():
    m=re.match(r'^([0-9a-fA-F]{64})\s+\*?(.+)$',line)
    if not m: continue
    expected,name=m.groups(); results['listed']+=1
    p=pkg/name
    if not p.is_file(): results['missing'].append(name); continue
    try:
        h=sha256()
        with p.open('rb') as f:
            for block in iter(lambda:f.read(1024*1024),b''): h.update(block)
        if h.hexdigest().upper()==expected.upper(): results['passed']+=1
        else: results['mismatch'].append(name)
    except OSError: results['unreadable'].append(name)
print(json.dumps(results,indent=2))
(Path(__file__).parent/'rc9_checksum_results.json').write_text(json.dumps(results,indent=2),encoding='utf-8')
