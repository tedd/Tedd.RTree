"""Evaluate the frozen whole-operation goal; retain subgroup counterexamples."""
import sys
sys.dont_write_bytecode = True
import json
from pathlib import Path

REPORT = Path(__file__).resolve().parents[2] / 'Research/2026-10-19-close-gap'


def analyze(phase):
    dest = REPORT / phase
    protocol = json.loads((dest / 'protocol.json').read_text())
    rows = json.loads((dest / 'summary.json').read_text())
    samples = json.loads((dest / 'samples.json').read_text())
    assert len(samples) == len(protocol['jobs']) * 5
    t = {(x['size'], x['distribution'], x['mode'], x['operation']): x for x in rows}
    rust = any(x['mode'] == 'rust' for x in rows)
    guards, margins, subgroups = [], [], []
    text = [f'# {phase} results', '',
            'Fresh-build observations; median microseconds. Queries materialize and consume all IDs from 64 windows. Each observation is a calibrated process result, not an individual-query latency or an established independent statistical unit. No universal-input, hardware-causal or full-competitor claim.', '',
            '| Entries | Distribution | Operation | Original | Candidate | Rust | Candidate/original | Time below Rust |',
            '|---:|---|---|---:|---:|---:|---:|---:|']
    for n in (1000, 10000, 100000):
        for d in ('uniform', 'clustered'):
            for op in ('build', 'queries', 'query0', 'query1', 'query2', 'query3'):
                c = t[n, d, 'candidate', op]['median_us']
                o = t[n, d, 'original', op]['median_us']
                entry = dict(size=n, distribution=d, operation=op, original_us=o,
                             candidate_us=c, original_ratio=c / o)
                if rust:
                    native = t[n, d, 'rust', op]['median_us']
                    entry.update(rust_us=native, rust_time_reduction=1 - c / native)
                if op in ('build', 'queries'):
                    guards.append(entry)
                    if rust:
                        margins.append(entry)
                    text.append(f'| {n:,} | {d} | {op} | {o:.3f} | {c:.3f} | '
                                + (f'{native:.3f}' if rust else '—')
                                + f' | {c/o:.4f} | '
                                + (f'{100*(1-c/native):.2f}%' if rust else '—') + ' |')
                else:
                    subgroups.append(entry)
    failures = [x for x in guards if x['original_ratio'] > 1.10]
    result = dict(phase=phase, jobs=len(protocol['jobs']), complete=True,
                  original_guards=guards, original_guard_failures=failures,
                  original_guards_passed=not failures, rust_cells=margins,
                  rust_cells_won=sum(x['rust_time_reduction'] > 0 for x in margins) if rust else None,
                  all_rust_margins_at_least_ten_percent=all(x['rust_time_reduction'] >= .10 for x in margins) if rust else None,
                  subgroups=subgroups, adopted=False, full_competitor_matrix_complete=False,
                  prior_mechanism_twenty_percent_gate_still_failed=True)
    result['regime_gate_passed'] = not failures and (not rust or result['all_rust_margins_at_least_ten_percent'])
    text += ['', f"Original whole-operation guards: {'pass' if not failures else 'FAIL'}.",
             f"Rust >=10% whole-operation margins: {result['all_rust_margins_at_least_ten_percent']}.", '',
             'Subgroup observations are retained in disposition.json, including slower empty/sparse paths. Aggregate wins do not establish dominance for every query shape. Legacy consumption and disabled intrinsics are separate regimes; no old/new cell splicing. No production adoption follows from this file.']
    (dest / 'disposition.json').write_text(json.dumps(result, indent=2), encoding='utf8')
    (dest / 'RESULTS.md').write_text('\n'.join(text) + '\n', encoding='utf8')
    print(json.dumps({k: result[k] for k in ('phase', 'jobs', 'original_guard_failures', 'rust_cells_won',
                                            'all_rust_margins_at_least_ten_percent', 'regime_gate_passed')}, indent=2))


if __name__ == '__main__':
    analyze(sys.argv[1])
