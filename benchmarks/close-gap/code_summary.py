"""Bounded disassembly summary; code evidence supplies no hardware attribution."""
import sys
sys.dont_write_bytecode = True
import json
import re
from pathlib import Path

root = Path(__file__).resolve().parents[2] / 'Research/2026-10-19-close-gap'
rows = []
for name in sys.argv[1:]:
    file = root / name
    text = file.read_text()
    for m in re.finditer(r'^; Assembly listing for method (.*?)\n(.*?)^; Total bytes of code (\d+)', text, re.M | re.S):
        method, code, size = m.groups()
        if 'Indexes+<>c__DisplayClass3_1:<Prepare>b__2(' not in method:
            continue
        if not ('(Tier1)' in method or '(FullOpts)' in method):
            continue
        rows.append(dict(file=name, line=text.count('\n', 0, m.start()) + 1,
                         method=method, bytes=int(size),
                         stack_subtractions=re.findall(r'\bsub\s+rsp, (\d+)', code),
                         nonvolatile_xmm_saves=re.findall(r'vmovaps\s+xmmword ptr \[[^\n]*\], xmm(\d+)', code),
                         search_calls=re.findall(r'^\s+call\s+.*(?:Search|SearchSmall|SearchLevel).*$', code, re.M)))
print(json.dumps(rows, indent=2))
