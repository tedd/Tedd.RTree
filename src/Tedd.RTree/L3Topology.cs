using System.Numerics;
using System.Runtime.InteropServices;

namespace Tedd.RTree;

/// <summary>
/// Discovers CPU L3 (LLC) cache domains, physical core masks, and hybrid core efficiency classes at runtime.
/// On Windows, queries GetLogicalProcessorInformationEx(RelationCache) and RelationProcessorCore,
/// intersecting with the process affinity mask. On Linux, parses sysfs cache/index3/shared_cpu_list.
/// </summary>
internal sealed class L3Topology
{
    internal readonly struct L3Domain(
        ushort group,
        ulong logicalMask,
        ulong physicalMask,
        ulong preferredMask,
        uint cacheSizeBytes,
        bool containsCoreZero)
    {
        internal readonly ushort Group = group;
        internal readonly ulong LogicalMask = logicalMask;
        internal readonly ulong PhysicalMask = physicalMask;
        internal readonly ulong PreferredMask = preferredMask;
        internal readonly uint CacheSizeBytes = cacheSizeBytes;
        internal readonly bool ContainsCoreZero = containsCoreZero;

        internal int LogicalCount => BitOperations.PopCount(LogicalMask);
        internal int PhysicalCount => BitOperations.PopCount(PhysicalMask);
        internal int PreferredCount => BitOperations.PopCount(PreferredMask);
    }

    internal static readonly L3Topology Current = Discover();

    internal L3Domain[] Domains { get; }
    internal int TotalLogicalProcessors { get; }
    internal int TotalPhysicalCores { get; }
    internal bool HasMultipleL3Domains => Domains.Length > 1;
    internal bool HasHybridCores { get; }
    internal bool IsPinningSupported { get; }
    internal L3Domain LastDomain => Domains[^1];
    private readonly bool _hasMultipleProcessorGroups;
    private readonly ulong _linuxProcessMask;

    private L3Topology(
        L3Domain[] domains,
        int totalLogical,
        int totalPhysical,
        bool hasHybridCores,
        bool isPinningSupported,
        bool hasMultipleProcessorGroups = false,
        ulong linuxProcessMask = 0)
    {
        Domains = domains;
        TotalLogicalProcessors = Math.Max(1, totalLogical);
        TotalPhysicalCores = Math.Max(1, totalPhysical);
        HasHybridCores = hasHybridCores;
        IsPinningSupported = isPinningSupported;
        _hasMultipleProcessorGroups = hasMultipleProcessorGroups;
        _linuxProcessMask = linuxProcessMask;
    }

    /// <summary>
    /// Selects the target L3 affinity mask for a group of <paramref name="shardCount"/> threads.
    /// Confines shard threads to the last L3 domain when BitOperations.PopCount(mask) >= shardCount
    /// to avoid Core 0 DPCs and cross-CCD Infinity Fabric coherence bouncing.
    /// </summary>
    internal bool TryGetLastL3Confinement(int shardCount, out ushort group, out ulong mask)
    {
        if (IsPinningSupported && Domains.Length > 0 && shardCount > 0)
        {
            L3Domain last = Domains[^1];
            // On single-L3 hybrid Intel CPUs, prefer P-cores when capacity fits.
            if (HasHybridCores && Domains.Length == 1 && BitOperations.PopCount(last.PreferredMask) >= shardCount)
            {
                group = last.Group;
                mask = last.PreferredMask;
                return true;
            }
            if (BitOperations.PopCount(last.LogicalMask) >= shardCount)
            {
                group = last.Group;
                mask = last.LogicalMask;
                return true;
            }
        }
        group = 0;
        mask = 0;
        return false;
    }

    /// <summary>
    /// Assigns an L3 domain for worker <paramref name="workerIndex"/> out of <paramref name="totalWorkers"/>.
    /// When <paramref name="preferLastL3Only"/> is true and BitOperations.PopCount(lastMask) >= totalWorkers,
    /// confines every shard thread to the last L3 domain. When spilling across multiple L3 domains,
    /// fills domains from highest index down to 0 by physical core capacity so Core 0 is used last.
    /// </summary>
    internal bool TryGetWorkerDomain(int workerIndex, int totalWorkers, bool preferLastL3Only, out ushort group, out ulong mask)
    {
        if (!IsPinningSupported || Domains.Length == 0 || totalWorkers <= 0)
        {
            group = 0;
            mask = 0;
            return false;
        }

        if (preferLastL3Only && TryGetLastL3Confinement(totalWorkers, out group, out mask))
            return true;

        if (!preferLastL3Only && totalWorkers <= LastDomain.PhysicalCount && TryGetLastL3Confinement(totalWorkers, out group, out mask))
            return true;

        // Multi-L3 spillover: fill each L3 domain up to its physical core count from highest L3 down to 0,
        // then fill SMT logical capacity on a second pass if totalWorkers > TotalPhysicalCores.
        int remaining = workerIndex;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int d = Domains.Length - 1; d >= 0; d--)
            {
                L3Domain dom = Domains[d];
                int cap = pass == 0 ? dom.PhysicalCount : (dom.LogicalCount - dom.PhysicalCount);
                if (cap <= 0) continue;
                if (remaining < cap)
                {
                    group = dom.Group;
                    mask = pass == 0 ? dom.PhysicalMask : dom.LogicalMask;
                    return true;
                }
                remaining -= cap;
            }
        }

        group = 0;
        mask = 0;
        return false;
    }

    /// <summary>
    /// Applies thread affinity to the current OS thread. Returns true on success; never throws.
    /// </summary>
    internal static bool TryApplyCurrentThreadAffinity(ushort group, ulong mask)
    {
        if (mask == 0) return false;
        if (OperatingSystem.IsWindows())
            return TrySetWindowsThreadGroupAffinity(group, mask);
        if (OperatingSystem.IsLinux() && group == 0)
            return TrySetLinuxThreadAffinity(mask);
        return false;
    }

    /// <summary>
    /// Clears custom thread confinement back to the full process affinity mask.
    /// </summary>
    internal bool TryResetCurrentThreadAffinity()
    {
        if (!IsPinningSupported) return false;
        if (OperatingSystem.IsWindows())
        {
            if (_hasMultipleProcessorGroups) return false;
            if (TryGetWindowsProcessAffinityMask(out ulong procMask) && procMask != 0)
                return TrySetWindowsThreadGroupAffinity(0, procMask);
            return false;
        }
        if (OperatingSystem.IsLinux() && _linuxProcessMask != 0)
            return TrySetLinuxThreadAffinity(_linuxProcessMask);
        return false;
    }

    private static L3Topology Discover()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                L3Topology? win = DiscoverWindows();
                if (win is not null) return win;
            }
            else if (OperatingSystem.IsLinux())
            {
                L3Topology? lin = DiscoverLinux();
                if (lin is not null) return lin;
            }
        }
        catch
        {
            // Fall back safely to unpinned single-domain topology on restricted environments.
        }

        int logical = Math.Max(1, Environment.ProcessorCount);
        ulong fallbackMask = logical >= 64 ? ulong.MaxValue : ((1UL << logical) - 1UL);
        return new L3Topology(
            [new L3Domain(0, fallbackMask, fallbackMask, fallbackMask, 0, true)],
            logical,
            logical,
            hasHybridCores: false,
            isPinningSupported: false);
    }

    private static unsafe L3Topology? DiscoverWindows()
    {
        bool hasMultipleGroups = GetActiveProcessorGroupCount() > 1;
        ulong procMask0 = 0;
        bool hasProcMask0 = !hasMultipleGroups && TryGetWindowsProcessAffinityMask(out procMask0);

        // 1. Discover physical cores and efficiency classes via RelationProcessorCore.
        var coreMasks = new List<(ushort Group, ulong Mask, byte EfficiencyClass)>();
        byte maxEfficiency = 0;
        byte minEfficiency = byte.MaxValue;

        if (TryQueryLogicalProcessorInfo(RelationProcessorCore, out byte[]? coreBuf) && coreBuf is not null)
        {
            fixed (byte* basePtr = coreBuf)
            {
                int offset = 0;
                while (offset + 8 <= coreBuf.Length)
                {
                    int relationship = *(int*)(basePtr + offset);
                    int size = *(int*)(basePtr + offset + 4);
                    if (size <= 0 || offset + size > coreBuf.Length) break;

                    if (relationship == RelationProcessorCore && size >= 48)
                    {
                        // PROCESSOR_RELATIONSHIP starts at offset + 8:
                        // byte Flags (+8), byte EfficiencyClass (+9), byte[20] Reserved (+10), ushort GroupCount (+30), GROUP_AFFINITY GroupMask[1] (+32)
                        byte eff = *(basePtr + offset + 9);
                        ushort groupCount = *(ushort*)(basePtr + offset + 30);
                        int gaOffset = offset + 32;
                        for (int g = 0; g < groupCount && gaOffset + 16 <= offset + size; g++, gaOffset += 16)
                        {
                            ulong mask = (ulong)(*(nuint*)(basePtr + gaOffset));
                            ushort grp = *(ushort*)(basePtr + gaOffset + IntPtr.Size);
                            if (grp > 0) hasMultipleGroups = true;
                            if (grp == 0 && hasProcMask0 && !hasMultipleGroups)
                                mask &= procMask0;
                            if (mask != 0)
                            {
                                coreMasks.Add((grp, mask, eff));
                                if (eff > maxEfficiency) maxEfficiency = eff;
                                if (eff < minEfficiency) minEfficiency = eff;
                            }
                        }
                    }
                    offset += size;
                }
            }
        }

        bool hasHybrid = coreMasks.Count > 0 && maxEfficiency > minEfficiency;

        // 2. Discover L3 cache domains via GetLogicalProcessorInformationEx(RelationCache).
        var rawDomains = new List<(ushort Group, ulong LogicalMask, uint CacheSize)>();
        if (TryQueryLogicalProcessorInfo(RelationCache, out byte[]? cacheBuf) && cacheBuf is not null)
        {
            fixed (byte* basePtr = cacheBuf)
            {
                int offset = 0;
                while (offset + 8 <= cacheBuf.Length)
                {
                    int relationship = *(int*)(basePtr + offset);
                    int size = *(int*)(basePtr + offset + 4);
                    if (size <= 0 || offset + size > cacheBuf.Length) break;

                    if (relationship == RelationCache && size >= 48)
                    {
                        // CACHE_RELATIONSHIP starts at offset + 8:
                        // byte Level (+8), byte Associativity (+9), ushort LineSize (+10), uint CacheSize (+12),
                        // int Type (+16), byte[18] Reserved (+20), ushort GroupCount (+38), GROUP_AFFINITY GroupMask (+40)
                        byte level = *(basePtr + offset + 8);
                        uint cacheSize = *(uint*)(basePtr + offset + 12);
                        int cacheType = *(int*)(basePtr + offset + 16);
                        // CacheUnified = 0, CacheInstruction = 1, CacheData = 2, CacheTrace = 3
                        if (level == 3 && (cacheType == 0 || cacheType == 2))
                        {
                            ushort groupCount = *(ushort*)(basePtr + offset + 38);
                            int count = groupCount == 0 ? 1 : groupCount;
                            int gaOffset = offset + 40;
                            for (int g = 0; g < count && gaOffset + 16 <= offset + size; g++, gaOffset += 16)
                            {
                                ulong mask = (ulong)(*(nuint*)(basePtr + gaOffset));
                                ushort grp = *(ushort*)(basePtr + gaOffset + IntPtr.Size);
                                if (grp > 0) hasMultipleGroups = true;
                                if (grp == 0 && hasProcMask0 && !hasMultipleGroups)
                                    mask &= procMask0;
                                if (mask != 0)
                                    rawDomains.Add((grp, mask, cacheSize));
                            }
                        }
                    }
                    offset += size;
                }
            }
        }

        if (rawDomains.Count == 0)
        {
            // No L3 cache entries reported (e.g. some VMs): synthesize 1 domain from process affinity / cores.
            ulong mask = hasProcMask0 && procMask0 != 0
                ? procMask0
                : (Environment.ProcessorCount >= 64 ? ulong.MaxValue : ((1UL << Environment.ProcessorCount) - 1UL));
            rawDomains.Add((0, mask, 0));
        }

        // Deduplicate & sort domains deterministically by (Group, lowest set CPU bit).
        rawDomains.Sort((a, b) =>
        {
            int cmp = a.Group.CompareTo(b.Group);
            if (cmp != 0) return cmp;
            return BitOperations.TrailingZeroCount(a.LogicalMask).CompareTo(BitOperations.TrailingZeroCount(b.LogicalMask));
        });

        var domains = new List<L3Domain>(rawDomains.Count);
        int totalLogical = 0;
        int totalPhysical = 0;
        for (int i = 0; i < rawDomains.Count; i++)
        {
            var rd = rawDomains[i];
            if (i > 0 && rd.Group == rawDomains[i - 1].Group && rd.LogicalMask == rawDomains[i - 1].LogicalMask)
                continue;

            // Compute physical core mask (1 lowest bit per physical core) & P-core preferred mask within this L3 domain.
            ulong physMask = 0;
            ulong prefMask = 0;
            for (int c = 0; c < coreMasks.Count; c++)
            {
                var cm = coreMasks[c];
                if (cm.Group != rd.Group) continue;
                ulong overlap = cm.Mask & rd.LogicalMask;
                if (overlap == 0) continue;
                ulong firstBit = overlap & (0UL - overlap); // lowest set bit = 1 physical core thread
                physMask |= firstBit;
                if (!hasHybrid || cm.EfficiencyClass == maxEfficiency)
                    prefMask |= overlap;
            }
            if (physMask == 0) physMask = rd.LogicalMask;
            if (prefMask == 0) prefMask = rd.LogicalMask;

            bool hasCore0 = rd.Group == 0 && (rd.LogicalMask & 1UL) != 0;
            domains.Add(new L3Domain(rd.Group, rd.LogicalMask, physMask, prefMask, rd.CacheSize, hasCore0));
            totalLogical += BitOperations.PopCount(rd.LogicalMask);
            totalPhysical += BitOperations.PopCount(physMask);
        }

        if (domains.Count == 0) return null;

        return new L3Topology(
            domains.ToArray(),
            totalLogical,
            totalPhysical,
            hasHybrid,
            isPinningSupported: true,
            hasMultipleProcessorGroups: hasMultipleGroups);
    }

    private static L3Topology? DiscoverLinux()
    {
        const string cpuRoot = "/sys/devices/system/cpu";
        if (!Directory.Exists(cpuRoot)) return null;

        bool hasProcMask = TryGetLinuxProcessAffinityMask(out ulong procMask) && procMask != 0;

        // Discover SMT sibling groups via topology/thread_siblings_list to derive physical core masks.
        var coreMasks = new List<ulong>();
        var seenCores = new HashSet<ulong>();
        var seenDomains = new HashSet<ulong>();
        var domainMasks = new List<ulong>();

        foreach (string dir in Directory.EnumerateDirectories(cpuRoot, "cpu*"))
        {
            string siblingsPath = Path.Combine(dir, "topology", "thread_siblings_list");
            if (File.Exists(siblingsPath))
            {
                ulong sibMask = ParseLinuxCpuList(File.ReadAllText(siblingsPath));
                if (hasProcMask) sibMask &= procMask;
                if (sibMask != 0 && seenCores.Add(sibMask))
                    coreMasks.Add(sibMask);
            }

            string listPath = Path.Combine(dir, "cache", "index3", "shared_cpu_list");
            if (File.Exists(listPath))
            {
                ulong mask = ParseLinuxCpuList(File.ReadAllText(listPath));
                if (hasProcMask) mask &= procMask;
                if (mask != 0 && seenDomains.Add(mask))
                    domainMasks.Add(mask);
            }
        }

        if (domainMasks.Count == 0)
        {
            if (!hasProcMask) return null;
            domainMasks.Add(procMask);
        }
        domainMasks.Sort((a, b) => BitOperations.TrailingZeroCount(a).CompareTo(BitOperations.TrailingZeroCount(b)));

        var domains = new L3Domain[domainMasks.Count];
        int totalLogical = 0;
        int totalPhysical = 0;
        for (int i = 0; i < domainMasks.Count; i++)
        {
            ulong m = domainMasks[i];
            ulong physMask = 0;
            for (int c = 0; c < coreMasks.Count; c++)
            {
                ulong overlap = coreMasks[c] & m;
                if (overlap != 0)
                    physMask |= overlap & (0UL - overlap);
            }
            if (physMask == 0) physMask = m;

            domains[i] = new L3Domain(0, m, physMask, m, 0, (m & 1UL) != 0);
            totalLogical += BitOperations.PopCount(m);
            totalPhysical += BitOperations.PopCount(physMask);
        }

        return new L3Topology(
            domains,
            totalLogical,
            totalPhysical,
            hasHybridCores: false,
            isPinningSupported: hasProcMask,
            linuxProcessMask: procMask);
    }

    private static ulong ParseLinuxCpuList(string text)
    {
        ulong mask = 0;
        foreach (string part in text.Trim().Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int dash = part.IndexOf('-');
            if (dash < 0)
            {
                if (int.TryParse(part, out int cpu) && (uint)cpu < 64)
                    mask |= 1UL << cpu;
            }
            else if (int.TryParse(part.AsSpan(0, dash), out int start) &&
                     int.TryParse(part.AsSpan(dash + 1), out int end))
            {
                for (int cpu = start; cpu <= end && (uint)cpu < 64; cpu++)
                    mask |= 1UL << cpu;
            }
        }
        return mask;
    }

    private const int RelationProcessorCore = 0;
    private const int RelationCache = 2;
    private const int ErrorInsufficientBuffer = 122;

    [StructLayout(LayoutKind.Sequential)]
    private struct GROUP_AFFINITY
    {
        public nuint Mask;
        public ushort Group;
        public ushort Reserved0;
        public ushort Reserved1;
        public ushort Reserved2;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool GetLogicalProcessorInformationEx(
        int relationshipType,
        byte* buffer,
        ref uint returnedLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessAffinityMask(
        IntPtr hProcess,
        out nuint lpProcessAffinityMask,
        out nuint lpSystemAffinityMask);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetThreadGroupAffinity(
        IntPtr hThread,
        in GROUP_AFFINITY groupAffinity,
        out GROUP_AFFINITY previousGroupAffinity);

    [DllImport("libc", SetLastError = true)]
    private static extern int sched_getaffinity(int pid, nuint cpusetsize, out ulong mask);

    [DllImport("libc", SetLastError = true)]
    private static extern int sched_setaffinity(int pid, nuint cpusetsize, in ulong mask);

    private static bool TryGetLinuxProcessAffinityMask(out ulong mask)
    {
        try
        {
            if (sched_getaffinity(0, (nuint)sizeof(ulong), out mask) == 0)
                return true;
        }
        catch
        {
            // Ignore when libc P/Invoke is unavailable or restricted.
        }
        mask = 0;
        return false;
    }

    private static bool TrySetLinuxThreadAffinity(ulong mask)
    {
        try
        {
            return sched_setaffinity(0, (nuint)sizeof(ulong), in mask) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static unsafe bool TryQueryLogicalProcessorInfo(int relationship, out byte[]? buffer)
    {
        uint len = 0;
        GetLogicalProcessorInformationEx(relationship, null, ref len);
        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || len == 0)
        {
            buffer = null;
            return false;
        }
        byte[] data = new byte[len];
        fixed (byte* ptr = data)
        {
            if (!GetLogicalProcessorInformationEx(relationship, ptr, ref len))
            {
                buffer = null;
                return false;
            }
        }
        buffer = data;
        return true;
    }

    private static bool TryGetWindowsProcessAffinityMask(out ulong processMask)
    {
        if (GetProcessAffinityMask(GetCurrentProcess(), out nuint proc, out _))
        {
            processMask = (ulong)proc;
            return true;
        }
        processMask = 0;
        return false;
    }

    private static bool TrySetWindowsThreadGroupAffinity(ushort group, ulong mask)
    {
        var ga = new GROUP_AFFINITY
        {
            Mask = (nuint)mask,
            Group = group
        };
        return SetThreadGroupAffinity(GetCurrentThread(), in ga, out _);
    }
}
