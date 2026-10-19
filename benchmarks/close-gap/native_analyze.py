"""Evaluate the finite-bound screen without changing its frozen thresholds."""
import sys
sys.dont_write_bytecode=True
import json
from pathlib import Path

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/native-bounds-screen'
rows=json.loads((dest/'summary.json').read_text());t={(x['distribution'],x['mode'],x['operation']):x['median_us'] for x in rows}
builds={d:t[d,'native','build']/t[d,'shortreg','build'] for d in ('uniform','clustered')}
parity={d:t[d,'native','build']/t[d,'control','build'] for d in ('uniform','clustered')}
queries={d:t[d,'native','queries']/t[d,'shortreg','queries'] for d in ('uniform','clustered')}
margins={d+'-'+op:1-t[d,'native',op]/t[d,'rust',op] for d in ('uniform','clustered') for op in ('build','queries')}
result=dict(build_ratios=builds,parity_ratios=parity,query_ratios=queries,
    primary_passed=all(v<=.80 for v in builds.values()),parity_passed=all(v<=1.05 for v in parity.values()),
    query_guards_passed=all(v<=1.05 for v in queries.values()),rust_time_reductions=margins,
    rust_cells_won=sum(v>0 for v in margins.values()),all_rust_margins_at_least_ten_percent=all(v>=.10 for v in margins.values()),
    full_matrix_validated=False,adopted=False)
result['screen_passed']=all(result[k] for k in ('primary_passed','parity_passed','query_guards_passed'))
(dest/'disposition.json').write_text(json.dumps(result,indent=2),encoding='utf8')
text=['# Native finite-bound screen','','Median microseconds; only the declared 1,000-entry fixtures. Same caller, exact geometry and ordinary tiering/PGO. No complete-matrix or hardware-counter inference.','',
      '| Mode | Distribution | Build | Queries | Rust build | Rust queries |','|---|---|---:|---:|---:|---:|']
for m in ('control','shortreg','native','rust'):
    for d in ('uniform','clustered'):
        text.append(f'| {m} | {d} | {t[d,m,"build"]:.3f} | {t[d,m,"queries"]:.3f} | {t[d,"rust","build"]:.3f} | {t[d,"rust","queries"]:.3f} |')
(dest/'RESULTS.md').write_text('\n'.join(text)+'\n',encoding='utf8')
print(json.dumps(result,indent=2))
