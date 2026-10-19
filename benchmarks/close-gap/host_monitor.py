"""Read-only host-load observer. No app commands/environments or global settings."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,os,struct,time
from pathlib import Path
import psutil

ROOT=Path('D:/Workspaces/AI/rtree-close-gap-20261019')


def topology():
    assert ctypes.sizeof(ctypes.c_void_p)==8
    k=ctypes.WinDLL('kernel32',use_last_error=True)
    fn=k.GetLogicalProcessorInformationEx
    fn.argtypes=[ctypes.c_int,ctypes.c_void_p,ctypes.POINTER(ctypes.c_uint)]
    n=ctypes.c_uint()
    fn(0,None,ctypes.byref(n))
    if ctypes.get_last_error()!=122:raise ctypes.WinError(ctypes.get_last_error())
    data=ctypes.create_string_buffer(n.value)
    if not fn(0,data,ctypes.byref(n)):raise ctypes.WinError(ctypes.get_last_error())
    cores=[];offset=0
    while offset<n.value:
        relation,size=struct.unpack_from('<II',data.raw,offset)
        assert relation==0 and size>=48
        groups=struct.unpack_from('<H',data.raw,offset+30)[0]
        masks=[]
        for g in range(groups):
            mask,group=struct.unpack_from('<QH',data.raw,offset+32+g*16)
            masks.append(dict(group=group,mask=mask,logical=[x for x in range(64) if mask & (1<<x)]))
        cores.append(masks);offset+=size
    assert offset==n.value
    return cores


def snapshot(*,inventory=False):
    now=time.time_ns();mono=time.perf_counter_ns()
    rows=[];unavailable=0
    for proc in (psutil.process_iter(['pid','name','create_time','cpu_times','memory_info'],ad_value=None) if inventory else []):
        p=proc.info
        if p['pid']==0:continue
        cpu=p['cpu_times'];mem=p['memory_info']
        if cpu is None:unavailable+=1
        rows.append(dict(pid=p['pid'],name=p['name'],created_s=p['create_time'],
            cpu_s=None if cpu is None else cpu.user+cpu.system,
            working_set_bytes=None if mem is None else mem.rss,
            private_bytes=None if mem is None else getattr(mem,'private',None),
            page_faults=None if mem is None else getattr(mem,'num_page_faults',None)))
    memory=psutil.virtual_memory();disk=psutil.disk_io_counters()
    return dict(utc_ns=now,mono_ns=mono,cpu_percent_per_logical=psutil.cpu_percent(interval=None,percpu=True),
        memory=dict(total_bytes=memory.total,available_bytes=memory.available,percent=memory.percent),
        disk=None if disk is None else dict(read_bytes=disk.read_bytes,write_bytes=disk.write_bytes),
        processes=rows,unavailable_cpu_processes=unavailable,sample_end_ns=time.time_ns())


def main():
    dest=Path(sys.argv[1]).resolve()
    assert dest.is_relative_to(ROOT.resolve())
    dest.mkdir(exist_ok=False)
    cores=topology()
    target=next(x for c in cores for x in c if x['group']==0 and x['mask']&4)
    eligible=[x for c in cores for g in c if g['group']==0 for x in g['logical'] if x not in target['logical']]
    observer_cpu=max(eligible)
    own=psutil.Process();own.cpu_affinity([observer_cpu]);own.nice(psutil.BELOW_NORMAL_PRIORITY_CLASS)
    meta=dict(pid=os.getpid(),process_created_s=own.create_time(),psutil_version=psutil.__version__,
        python=sys.version,logical_count=psutil.cpu_count(),physical_count=psutil.cpu_count(logical=False),
        cores=cores,target_affinity=4,target_core=target,monitor_logical=observer_cpu,
        monitor_affinity=own.cpu_affinity(),monitor_priority=int(own.nice()),sample_interval_s=1,
        limits='Sampled OS CPU/load/memory pressure, not cache/memory-bandwidth counters or causal attribution. Working sets can share pages. Missing protected-process data is unavailable, not zero. No process command lines or environments collected.')
    (dest/'identity.json').write_text(json.dumps(meta,indent=2),encoding='utf8')
    inventory_before=snapshot(inventory=True)
    (dest/'inventory-before.json').write_text(json.dumps(inventory_before,indent=2),encoding='utf8')
    previous=snapshot()  # First cpu-percent interval is uninitialized and is not retained as a measurement.
    window_start=time.perf_counter();window_cpu=sum(own.cpu_times()[:2])
    (dest/'ready').write_text(str(time.time_ns()),encoding='ascii')
    limit=int(sys.argv[2]) if len(sys.argv)>2 else 3600
    path=dest/'samples.jsonl';count=0
    while count<limit and not (dest/'stop').exists():
        time.sleep(1)
        current=snapshot();elapsed=(current['mono_ns']-previous['mono_ns'])/1e9
        current['interval_s']=elapsed
        current['monitor_cpu_s']=sum(own.cpu_times()[:2])
        with path.open('a',encoding='utf8') as f:f.write(json.dumps(current)+'\n')
        previous=current;count+=1
    window_cpu=sum(own.cpu_times()[:2])-window_cpu;window_elapsed=time.perf_counter()-window_start
    completion=dict(samples=count,completed_ns=time.time_ns(),observer_window_cpu_s=window_cpu,observer_window_wall_s=window_elapsed,
                    observer_percent_one_logical=window_cpu*100/window_elapsed)
    inventory_after=snapshot(inventory=True)
    before={(x['pid'],x['created_s']):x for x in inventory_before['processes']}
    elapsed=(inventory_after['mono_ns']-inventory_before['mono_ns'])/1e9
    for row in inventory_after['processes']:
        prior=before.get((row['pid'],row['created_s']))
        row['cpu_percent_one_logical']=None if prior is None or row['cpu_s'] is None or prior['cpu_s'] is None else max(0,(row['cpu_s']-prior['cpu_s'])*100/elapsed)
    (dest/'inventory-after.json').write_text(json.dumps(inventory_after,indent=2),encoding='utf8')
    (dest/'completed.json').write_text(json.dumps(completion),encoding='utf8')
    print(json.dumps(dict(samples=count,target_core=target,monitor_cpu=observer_cpu,
                         completion=completion,memory=previous['memory'],top_cpu=sorted([x for x in inventory_after['processes'] if x.get('cpu_percent_one_logical') is not None],
                         key=lambda x:x['cpu_percent_one_logical'],reverse=True)[:8])))


if __name__=='__main__':main()
