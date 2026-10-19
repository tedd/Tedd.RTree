"""Prespecified small-screen dispositions; no full-matrix inference."""
import sys
sys.dont_write_bytecode=True
import json
from pathlib import Path

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/single-refine'
rows=json.loads((dest/'summary.json').read_text());t={(x['distribution'],x['mode'],x['operation']):x['median_us'] for x in rows}
results={}
for m in ('store','live','combined'):
    build_ratios={d:t[d,m,'build']/t[d,'base','build'] for d in ('uniform','clustered')}
    parity_ratios={d:t[d,m,'build']/t[d,'control','build'] for d in ('uniform','clustered')}
    query_ratios={d:t[d,m,'queries']/t[d,'base','queries'] for d in ('uniform','clustered')}
    constructor_primary=all(v<=.90 for v in build_ratios.values()) and all(v<=1.05 for v in parity_ratios.values())
    query_primary=query_ratios['uniform']<=.90 and query_ratios['clustered']<=1.05
    if m=='store':passed=constructor_primary and all(v<=1.05 for v in query_ratios.values())
    elif m=='live':passed=query_primary and all(v<=1.05 for v in build_ratios.values())
    else:passed=constructor_primary and query_primary
    margins={(d+'-'+op):1-t[d,m,op]/t[d,'rust',op] for d in ('uniform','clustered') for op in ('build','queries')}
    results[m]=dict(build_ratios=build_ratios,construction_parity_ratios=parity_ratios,query_ratios=query_ratios,
        constructor_primary=constructor_primary,query_primary=query_primary,screen_passed=passed,
        rust_time_reductions=margins,rust_cells_won=sum(v>0 for v in margins.values()),
        all_rust_margins_at_least_ten_percent=all(v>=.10 for v in margins.values()),
        full_matrix_validated=False,adopted=False)
(dest/'dispositions.json').write_text(json.dumps(results,indent=2),encoding='utf8')
text=['# Compact-bound refinement screen','','Median microseconds; only the declared 1,000-entry fixtures. Exact outputs and the same caller. A screen pass does not validate larger fixtures or establish adoption.','',
      '| Mode | Distribution | Build | Queries | Rust build | Rust queries |','|---|---|---:|---:|---:|---:|']
for m in ('control','base','store','live','combined','rust'):
    for d in ('uniform','clustered'):
        text.append(f'| {m} | {d} | {t[d,m,"build"]:.3f} | {t[d,m,"queries"]:.3f} | {t[d,"rust","build"]:.3f} | {t[d,"rust","queries"]:.3f} |')
(dest/'RESULTS.md').write_text('\n'.join(text)+'\n',encoding='utf8')
print(json.dumps(results,indent=2))
