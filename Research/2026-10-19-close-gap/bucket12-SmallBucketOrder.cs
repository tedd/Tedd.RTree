namespace Tedd.RTree;
internal static class SmallBucketOrder
{
    internal static void Sort(ReadOnlySpan<uint> keys, Span<int> order)
    {
        const int bits = 12;
        Span<int> next = stackalloc int[1 << bits];
        next.Clear();
        for (int i = 0; i < keys.Length; i++) next[(int)(keys[i] >> (32-bits))]++;
        int sum = 0;
        for (int b = 0; b < next.Length; b++) { int count = next[b]; next[b] = sum; sum += count; }
        for (int i = 0; i < keys.Length; i++) order[next[(int)(keys[i] >> (32-bits))]++] = i;
    }
}
