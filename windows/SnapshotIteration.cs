namespace Clothesline;

/// 复用快照列表遍历集合，允许回调里增删原列表，同时避免逐帧分配数组。
internal static class SnapshotIteration
{
    public static void ForEach<T, TState>(List<T> source, List<T> buffer, TState state, Action<T, TState> action)
    {
        if (source.Count == 0) return;
        buffer.Clear();
        buffer.AddRange(source);
        try
        {
            for (var i = 0; i < buffer.Count; i++)
                action(buffer[i], state);
        }
        finally
        {
            buffer.Clear();
        }
    }
}
