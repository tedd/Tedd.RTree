namespace Tedd.RTree;

/// <summary>
/// Zero-allocation callback interface for struct-specialized spatial search visitors.
/// Implementing this interface on a <c>struct</c> allows RyuJIT to devirtualize and inline
/// <see cref="Visit"/> inside hot search loops with zero heap allocation.
/// </summary>
/// <typeparam name="T">The indexed value type.</typeparam>
public interface ISpatialVisitor<in T>
{
    /// <summary>Processes one matching item. Return <c>true</c> to continue searching or <c>false</c> to stop early.</summary>
    bool Visit(T item);
}
