"""Evaluate the prospective R22 counterexample screen without changing its gates."""
import sys
sys.dont_write_bytecode = True
import json
from pathlib import Path

dest = Path(__file__).resolve().parents[2] / 'Research/2026-10-19-close-gap/backend-cut-screen'
rows = json.loads((dest / 'summary.json').read_text())
t = {(x['consumer'], x['distribution'], x['mode'], x['operation']): x['median_us'] for x in rows}
primary = t['legacy','uniform','cut','queries'] / t['legacy','uniform','r21','queries']
guards = []
for c in ('normalized','legacy'):
    for d in ('uniform','clustered'):
        for op in ('build','queries'):
            for control, threshold in [('original',1.10)] + ([('r21',1.05)] if c == 'normalized' else []):
                guards.append(dict(consumer=c,distribution=d,operation=op,control=control,
                                   ratio=t[c,d,'cut',op] / t[c,d,control,op],threshold=threshold))
failures = [x for x in guards if x['ratio'] > x['threshold']]
result = dict(primary_ratio=primary,primary_passed=primary<=.95,guards=guards,guard_failures=failures,
              screen_passed=primary<=.95 and not failures,adopted=False,
              complete_fixture_confirmation=False,old_legacy_failure_retained=True)
(dest/'disposition.json').write_text(json.dumps(result,indent=2),encoding='utf8')
text = ['# Backend boundary screen', '', 'Median microseconds, 10,000 entries only; same original consumers and ordinary PGO. Diagnostic timings are excluded. No Rust/full-matrix or hardware-causal claim.', '',
        '| Consumer | Distribution | Source | Build | Query batch |', '|---|---|---|---:|---:|']
for c in ('normalized','legacy'):
    for d in ('uniform','clustered'):
        for m in ('original','r21','cut'):
            text.append(f'| {c} | {d} | {m} | {t[c,d,m,"build"]:.3f} | {t[c,d,m,"queries"]:.3f} |')
text += ['', f'Frozen screen passed: {result["screen_passed"]}. Full fixtures, separate regimes, complete competitors, review and integration remain required.']
(dest/'RESULTS.md').write_text('\n'.join(text)+'\n',encoding='utf8')
print(json.dumps(result,indent=2))
