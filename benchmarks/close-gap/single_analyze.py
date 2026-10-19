"""Evaluate R16's original- and R15-relative gates without discarding observations."""
import sys
sys.dont_write_bytecode=True
import json
from pathlib import Path

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/single-bounds'
rows=json.loads((dest/'summary.json').read_text());t={(x['size'],x['distribution'],x['mode'],x['operation']):x['median_us'] for x in rows}
primary=t[1000,'uniform','single','queries']/t[1000,'uniform','control','queries']
failures=[];wins=[];margins=[]
for n in (1000,10000,100000):
    for d in ('uniform','clustered'):
        for op in ('build','queries'):
            for base,limit in (('control',1.05 if op=='queries' else 1.10),('original',1.10)):
                ratio=t[n,d,'single',op]/t[n,d,base,op]
                if ratio>limit:failures.append(dict(size=n,distribution=d,operation=op,baseline=base,limit=limit,ratio=ratio))
            margins.append(1-t[n,d,'single',op]/t[n,d,'rust',op]);wins.append(margins[-1]>0)
result=dict(primary_ratio=primary,primary_passed=primary<=.90,guard_failures=failures,
    exploratory_gate_passed=primary<=.90 and not failures,static_rust_cells_won=sum(wins),
    smallest_rust_time_reduction=min(margins),independently_confirmed=False,adopted=False)
(dest/'disposition.json').write_text(json.dumps(result,indent=2),encoding='utf8')
text=['# Exact-single results','','Median microseconds. Queries materialize and consume all IDs from 64 windows. Same matched caller, ordinary tiering/PGO, frozen R15 control and exact retained static Rust. Exploratory, not a complete external ranking or independent confirmation.','',
      '| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |','|---:|---|---|---:|---:|---:|---:|']
for mode in ('original','control','single','rust'):
    for n in (1000,10000,100000):
        for d in ('uniform','clustered'):
            text.append(f'| {n:,} | {d} | {mode} | {t[n,d,mode,"build"]:.3f} | {t[n,d,mode,"queries"]:.3f} | {t[n,d,"rust","build"]:.3f} | {t[n,d,"rust","queries"]:.3f} |')
(dest/'RESULTS.md').write_text('\n'.join(text)+'\n',encoding='utf8')
print(json.dumps(result,indent=2))
