"""Owned-worker High-priority external rig. Caller must hold the shared host lock."""
import sys
sys.dont_write_bytecode = True
import csv,ctypes,json,shutil,subprocess,time
import study as r


def measure(phase, jobs, command, protocol, validate_output=None):
    dest = r.REPORT / phase
    dest.mkdir(exist_ok=False)
    host = r.ROOT / f'host-{phase}'
    observer = None
    try:
        observer = subprocess.Popen([sys.executable, str(r.REPO / 'benchmarks/close-gap/host_monitor.py'), str(host), '1800'],
            cwd=r.ROOT, env=r.ENV, stdout=subprocess.PIPE, stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
        with (r.REPORT / 'launches.jsonl').open('a', encoding='utf8') as f:
            f.write(json.dumps(dict(pid=observer.pid, launch_ns=time.time_ns(), command=['host_monitor.py', str(host), '1800'],
                log=f'{phase}/host-monitor.txt', requested_priority='BelowNormal/monitor'))+'\n')
        deadline = time.monotonic()+30
        while not (host / 'ready').exists():
            if observer.poll() is not None:
                raise RuntimeError(('Observer ended before ready', observer.communicate()))
            if time.monotonic() > deadline:
                raise RuntimeError('Observer readiness timeout; no worker started')
            time.sleep(.1)
        identity = json.loads((host / 'identity.json').read_text())
        assert identity['target_core']['logical'] == [2,3] and identity['monitor_logical'] not in (2,3)
        placements=sorted({int(job.get('affinity',4)) for job in jobs})
        for mask in placements:
            assert mask>0 and mask&(mask-1)==0
            core=next(g for c in identity['cores'] for g in c if g['group']==0 and g['mask']&mask)
            assert identity['monitor_logical'] not in core['logical']
        k=ctypes.WinDLL('kernel32',use_last_error=True)
        k.GetCurrentProcess.restype=ctypes.c_void_p
        k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
        r.save(f'{phase}/protocol.json', dict(protocol, jobs=jobs, rig=r.sha(__file__),
            common_driver=r.sha(r.REPO / 'benchmarks/close-gap/study.py'),
            host_observer=r.sha(r.REPO / 'benchmarks/close-gap/host_monitor.py'), host_identity=identity,
            priority='High creation flag; OS handle queries around communicate, not continuous sampling',
            affinity=placements[0] if len(placements)==1 else 'per-job',placements=placements))
        shutil.copyfile(__file__, dest / 'rig.py.txt')
        samples = []
        for i, job in enumerate(jobs):
            if observer.poll() is not None:
                raise RuntimeError('Observer ended early; retain data, no restart')
            expected_affinity=int(job.get('affinity',4))
            if not k.SetProcessAffinityMask(k.GetCurrentProcess(),expected_affinity):
                raise ctypes.WinError(ctypes.get_last_error())
            cmd, env = command(job)
            log = f'{phase}/{i:03d}.txt'
            out = r.run(cmd, log, env, high_priority=True)
            meta = json.loads((r.REPORT / (log+'.process.json')).read_text())
            assert meta['before']['affinity'] == meta['after']['affinity'] == expected_affinity
            text = (r.REPORT / log).read_text()
            assert 'validated=64' in text and (job['mode'] == 'rust' or 'validated-groups=4' in text)
            if validate_output is not None:
                r.save(f'{phase}/{i:03d}.validated.json',validate_output(job,text,meta))
            rows = list(csv.reader(out.splitlines()))
            assert len(rows) == 5 and [x[0] for x in rows] == ['build','query0','query1','query2','query3']
            for operation, us, repetitions, allocated in rows:
                samples.append(dict(job, operation=operation, us=float(us), repetitions=int(repetitions),
                    allocated=None if allocated == 'NA' else float(allocated), log=log))
            r.save(f'{phase}/samples.json', samples)
            print(f'{phase} {i+1}/{len(jobs)} {job["regime"]} {job["mode"]} {job["distribution"]}'
                  + (f' {job["alias"]} CPU{expected_affinity.bit_length()-1}' if 'alias' in job else ''), flush=True)
        r.save(f'{phase}/completed.json', dict(workers=len(jobs), completed_ns=time.time_ns()))
    finally:
        if observer is not None:
            if host.exists():
                (host / 'stop').write_text('stop', encoding='ascii')
            try:
                out, err = observer.communicate(timeout=30)
            except subprocess.TimeoutExpired:
                observer.kill()
                observer.wait()
                raise RuntimeError('Owned observer shutdown timeout; coverage incomplete')
            (dest / 'host-monitor.txt').write_bytes(out+b'\nSTDERR:\n'+err)
            if host.exists():
                target = dest / 'host-load'
                target.mkdir(exist_ok=False)
                for p in host.iterdir():
                    if p.is_file():
                        shutil.copyfile(p, target / p.name)
            if observer.returncode != 0:
                raise RuntimeError(('Owned observer failed', observer.returncode))
