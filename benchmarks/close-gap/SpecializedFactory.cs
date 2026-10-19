using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>Creates an immutable spatial index selected for the supplied entries.</summary>
public static class PackedRTree
{
    /// <summary>Copies entries into an immutable index using the shared read interface.</summary>
    /// <typeparam name="T">The indexed value type.</typeparam>
    /// <param name="items">Entries to copy; duplicates are retained.</param>
    /// <param name="maxEntries">Maximum entries per node, from 4 through 128.</param>
    /// <param name="workspace">Optional exclusive scratch space, reusable after construction.</param>
    /// <returns>An index owning its entries. Concurrent searches require separate result lists.</returns>
    public static IReadOnlySpatialIndex<Rectangle, T> Create<T>(IReadOnlyList<SpatialEntry<T>> items,
        int maxEntries = 16, BulkLoadWorkspace? workspace = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Count < 2048 && maxEntries == 16 && Avx2.IsSupported
            ? new CompactPackedRTree<T>(items, maxEntries, workspace)
            : new PackedRTree<T>(items, maxEntries, workspace);
    }
}
