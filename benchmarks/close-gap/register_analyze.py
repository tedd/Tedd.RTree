"""Evaluate the frozen constructor register-formation screen."""
import sys
sys.dont_write_bytecode=True
import json
from pathlib import Path

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/register-pack'
rows=json.loads((dest/'summary.json').read_text());t={(x['distribution'],x['mode'],x['operation']):x['median_us'] for x in rows}
results={}
for mode,base in (('shortreg','short'),('floatreg','float')):
    builds={d:t[d,mode,'build']/t[d,base,'build'] for d in ('uniform','clustered')}
    parity={d:t[d,mode,'build']/t[d,'control','build'] for d in ('uniform','clustered')}
    queries={d:t[d,mode,'queries']/t[d,base,'queries'] for d in ('uniform','clustered')}
    margins={d+'-'+op:1-t[d,mode,op]/t[d,'rust',op] for d in ('uniform','clustered') for op in ('build','queries')}
    results[mode]=dict(build_ratios=builds,parity_ratios=parity,query_ratios=queries,
        primary_passed=all(v<=.85 for v in builds.values()),parity_passed=all(v<=1.05 for v in parity.values()),
        query_guards_passed=all(v<=1.05 for v in queries.values()),rust_time_reductions=margins,
        rust_cells_won=sum(v>0 for v in margins.values()),all_rust_margins_at_least_ten_percent=all(v>=.10 for v in margins.values()),
        full_matrix_validated=False,adopted=False)
    results[mode]['screen_passed']=all(results[mode][key] for key in ('primary_passed','parity_passed','query_guards_passed'))
(dest/'dispositions.json').write_text(json.dumps(results,indent=2),encoding='utf8')
text=['# Constructor register-formation screen','','Median microseconds; only the declared 1,000-entry fixtures. Same caller and exact geometry. No full-matrix or hardware-event inference.','',
      '| Mode | Distribution | Build | Queries | Rust build | Rust queries |','|---|---|---:|---:|---:|---:|']
for m in ('control','short','shortreg','float','floatreg','rust'):
    for d in ('uniform','clustered'):
        text.append(f'| {m} | {d} | {t[d,m,"build"]:.3f} | {t[d,m,"queries"]:.3f} | {t[d,"rust","build"]:.3f} | {t[d,"rust","queries"]:.3f} |')
(dest/'RESULTS.md').write_text('\n'.join(text)+'\n',encoding='utf8')
print(json.dumps(results,indent=2))
