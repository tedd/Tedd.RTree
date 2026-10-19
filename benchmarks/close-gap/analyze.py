"""Descriptive frozen-study gates; preserve all rows and never splice epochs."""
import sys
sys.dont_write_bytecode=True
import json
from pathlib import Path

REPO=Path(__file__).resolve().parents[2]
REPORT=REPO/'Research/2026-10-19-close-gap'

def analyze(phase):
    rows=json.loads((REPORT/phase/'summary.json').read_text())
    table={(r['size'],r['distribution'],r['mode'],r['operation']):r['median_us'] for r in rows}
    modes=sorted({r['mode'] for r in rows}-{'original','rust'})
    confounded = phase == 'bulk-output'
    results={}
    text=[f'# {phase.capitalize()} results','',
          'Median microseconds. Queries materialize and consume all IDs from 64 windows. Native control is the exact retained static Rust worker. These descriptive results are not independent confirmation or a complete external-library ranking.','',
          '| Entries | Distribution | Mode | Build | Queries | Rust build | Rust queries |',
          '|---:|---|---|---:|---:|---:|---:|']
    if confounded:
        text[2:2]=['This phase is load-confounded by an overlapping repository search. Numerical results cannot establish a clean pass; no observations were excluded or replaced.','']
    if phase=='confirmation':
        text[2]='Fresh-build observations separate from source selection, with exact outputs. Ordinary-runtime, fallback, legacy and full-competitor adoption requirements remain separate. No statistical independence or significance claim.'
    for mode in ['original',*modes,'rust']:
        for n in (1000,10000,100000):
            for dist in ('uniform','clustered'):
                text.append(f'| {n:,} | {dist} | {mode} | {table[n,dist,mode,"build"]:.3f} | {table[n,dist,mode,"queries"]:.3f} | {table[n,dist,"rust","build"]:.3f} | {table[n,dist,"rust","queries"]:.3f} |')
    for mode in modes:
        failures=[];wins=[]
        for n in (1000,10000,100000):
            for dist in ('uniform','clustered'):
                for op in ('build','queries'):
                    ratio=table[n,dist,mode,op]/table[n,dist,'original',op]
                    if ratio>1.10:failures.append(dict(size=n,distribution=dist,operation=op,ratio=ratio))
                    wins.append(table[n,dist,mode,op]<table[n,dist,'rust',op])
        build_primary=all(table[1000,d,mode,'build']<=.90*table[1000,d,'original','build'] for d in ('uniform','clustered'))
        query_primary=table[1000,'uniform',mode,'queries']<=.90*table[1000,'uniform','original','queries']
        results[mode]=dict(build_primary=build_primary,query_primary=query_primary,guard_failures=failures,
                           nominal_gate_passed=(build_primary or query_primary) and not failures,
                           exploratory_gate_passed=(build_primary or query_primary) and not failures and not confounded,
                           observer_load_confounded=confounded,
                           static_rust_cells_won=sum(wins),cells=12,independently_confirmed=False,adopted=False)
    (REPORT/phase/'dispositions.json').write_text(json.dumps(results,indent=2),encoding='utf8')
    if phase == 'leftfold':
        # R12's prospective primary and guards compare against R11 as well as original.
        ratio = table[1000,'uniform','blocked-left','queries']/table[1000,'uniform','blocked-local','queries']
        guards = [dict(size=n, distribution=d,
                       ratio=table[n,d,'blocked-left','queries']/table[n,d,'blocked-local','queries'])
                  for n in (1000,10000,100000) for d in ('uniform','clustered')]
        r12 = dict(primary_ratio=ratio, primary_passed=ratio<=.98,
                   query_guards=guards, query_guards_passed=all(v['ratio']<=1.05 for v in guards),
                   original_guards_passed=not results['blocked-left']['guard_failures'],
                   independently_confirmed=False, adopted=False)
        r12['prospective_gate_passed'] = r12['primary_passed'] and r12['query_guards_passed'] and r12['original_guards_passed']
        (REPORT/phase/'r12-disposition.json').write_text(json.dumps(r12,indent=2),encoding='utf8')
    if phase in ('two-phase','bulk-output'):
        candidate,control,label = ('blocked-phased','blocked-local','r14') if phase=='two-phase' else ('blocked-output','blocked-phased','r15')
        ratio = table[1000,'uniform',candidate,'queries']/table[1000,'uniform',control,'queries']
        guards = [dict(size=n,distribution=d,ratio=table[n,d,candidate,'queries']/table[n,d,control,'queries'])
                  for n in (1000,10000,100000) for d in ('uniform','clustered')]
        gate=dict(primary_ratio=ratio,primary_passed=ratio<=.95,query_guards=guards,
                  query_guards_passed=all(v['ratio']<=1.05 for v in guards),
                  original_guards_passed=not results[candidate]['guard_failures'],
                  independently_confirmed=False,adopted=False)
        gate['nominal_gate_passed']=gate['primary_passed'] and gate['query_guards_passed'] and gate['original_guards_passed']
        gate['observer_load_confounded']=confounded
        gate['prospective_gate_passed']=gate['nominal_gate_passed'] and not confounded
        (REPORT/phase/f'{label}-disposition.json').write_text(json.dumps(gate,indent=2),encoding='utf8')
    (REPORT/phase/'RESULTS.md').write_text('\n'.join(text)+'\n',encoding='utf8')
    print(json.dumps(results,indent=2))

if __name__=='__main__':analyze(sys.argv[1])
