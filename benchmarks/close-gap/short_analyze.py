"""Frozen exact-short screen gates, with all small Rust cells disclosed."""
import sys
sys.dont_write_bytecode=True
import json
from pathlib import Path

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/short-screen'
rows=json.loads((dest/'summary.json').read_text());t={(x['distribution'],x['mode'],x['operation']):x['median_us'] for x in rows}
primary=t['uniform','short','queries']/t['uniform','control','queries']
failures=[];margins={}
for d in ('uniform','clustered'):
    for op in ('build','queries'):
        ratio=t[d,'short',op]/t[d,'control',op]
        if ratio>1.05:failures.append(dict(distribution=d,operation=op,baseline='control',ratio=ratio,limit=1.05))
        if op=='build' and t[d,'short',op]>.90*t[d,'original',op]:
            failures.append(dict(distribution=d,operation=op,baseline='original',ratio=t[d,'short',op]/t[d,'original',op],limit=.90))
        margins[d+'-'+op]=1-t[d,'short',op]/t[d,'rust',op]
result=dict(primary_ratio=primary,primary_passed=primary<=.90,guard_failures=failures,screen_passed=primary<=.90 and not failures,
    rust_time_reductions=margins,rust_cells_won=sum(v>0 for v in margins.values()),
    all_rust_margins_at_least_ten_percent=all(v>=.10 for v in margins.values()),full_matrix_validated=False,adopted=False)
(dest/'disposition.json').write_text(json.dumps(result,indent=2),encoding='utf8')
text=['# Exact-short screen','','Median microseconds; only the declared 1,000-entry fixtures. Exact double query semantics, same matched caller and ordinary tiering/PGO. No full-matrix/adoption inference.','',
      '| Mode | Distribution | Build | Queries | Rust build | Rust queries |','|---|---|---:|---:|---:|---:|']
for m in ('original','control','short','rust'):
    for d in ('uniform','clustered'):
        text.append(f'| {m} | {d} | {t[d,m,"build"]:.3f} | {t[d,m,"queries"]:.3f} | {t[d,"rust","build"]:.3f} | {t[d,"rust","queries"]:.3f} |')
(dest/'RESULTS.md').write_text('\n'.join(text)+'\n',encoding='utf8')
print(json.dumps(result,indent=2))
