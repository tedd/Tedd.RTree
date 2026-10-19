"""Prespecified caller selection; no library speedup attribution."""
import sys
sys.dont_write_bytecode=True
import json
from pathlib import Path

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/caller-tiering'
rows=json.loads((dest/'summary.json').read_text())
t={(x['size'],x['distribution'],x['mode'],x['operation']):x['median_us'] for x in rows}
results={};selected='unchanged';best=1.0
for mode in ('group','prepared','both'):
    primary=t[1000,'uniform',mode,'queries']/t[1000,'uniform','unchanged','queries']
    failures=[];wins=[];margins=[]
    for n in (1000,10000,100000):
        for d in ('uniform','clustered'):
            for op in ('build','queries'):
                ratio=t[n,d,mode,op]/t[n,d,'unchanged',op]
                if ratio>1.10:failures.append(dict(size=n,distribution=d,operation=op,ratio=ratio))
                margins.append(1-t[n,d,mode,op]/t[n,d,'rust',op]);wins.append(margins[-1]>0)
    passed=primary<=.95 and not failures
    results[mode]=dict(primary_ratio=primary,guard_failures=failures,passed=passed,
        static_rust_cells_won=sum(wins),smallest_rust_time_reduction=min(margins),
        library_algorithm_change=False,independently_confirmed=False)
    if passed and primary<best:selected=mode;best=primary
interaction=t[1000,'uniform','both','queries']-t[1000,'uniform','group','queries']-t[1000,'uniform','prepared','queries']+t[1000,'uniform','unchanged','queries']
result=dict(selected=selected,dispositions=results,small_uniform_additive_interaction_us=interaction,
    inference='Descriptive caller-only factorial; no independence, significance or index-algorithm speedup claim.')
(dest/'selection.json').write_text(json.dumps(result,indent=2),encoding='utf8')
text=['# Caller-tiering results','','Median microseconds. Every managed mode uses the exact same R15 library. Only benchmark scaffolding optimization flags vary; the library retains ordinary tiering/PGO. No index-algorithm speedup attribution.','',
      '| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |','|---:|---|---|---:|---:|---:|---:|']
for mode in ('unchanged','group','prepared','both','rust'):
    for n in (1000,10000,100000):
        for d in ('uniform','clustered'):
            text.append(f'| {n:,} | {d} | {mode} | {t[n,d,mode,"build"]:.3f} | {t[n,d,mode,"queries"]:.3f} | {t[n,d,"rust","build"]:.3f} | {t[n,d,"rust","queries"]:.3f} |')
(dest/'RESULTS.md').write_text('\n'.join(text)+'\n',encoding='utf8')
print(json.dumps(result,indent=2))
