namespace MTFileBrowser.App;

internal enum ShellQueue
{
    Delete,
    Transfer,
    Change,
    Location,
    Explorer
}

internal sealed class FileOperationPaths
{
    private static readonly StringComparer order = StringComparer.OrdinalIgnoreCase;
    private readonly string[] reads;
    private readonly string[] writes;

    internal FileOperationPaths(IEnumerable<string> reads, IEnumerable<string> writes)
    {
        this.reads = reads.Distinct(order).Order(order).ToArray();
        this.writes = writes.Distinct(order).Order(order).ToArray();
    }

    internal bool Conflicts(FileOperationPaths other) =>
        Overlaps(writes, other.writes) || Overlaps(writes, other.reads) || Overlaps(other.writes, reads);

    private static bool Overlaps(string[] first, string[] second)
    {
        if (first.Length == 0 || second.Length == 0)
        {
            return false;
        }

        if (first.Length > second.Length)
        {
            (first, second) = (second, first);
        }

        foreach (string path in first)
        {
            string prefix = path + "\\";
            int index = Array.BinarySearch(second, prefix, order);
            index = index < 0 ? ~index : index;
            if (index < second.Length && second[index].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            for (int length = path.Length; length > 0; length = path.LastIndexOf('\\', length - 1))
            {
                if (Array.BinarySearch(second, path[..length], order) >= 0)
                {
                    return true;
                }
            }
        }

        return false;
    }
}

internal sealed class ShellWorkQueues
{
    internal const int ParallelLimit = 255;
    private sealed record Work(ShellQueue Queue, FileOperationPaths? Paths, Action Run, Action<Exception> Fail);

    private readonly object gate = new();
    private readonly List<Work> pending = [];
    private readonly List<Work> active = [];
    private readonly int[] running = new int[Enum.GetValues<ShellQueue>().Length];

    internal Task<T> Submit<T>(ShellQueue queue, Func<T> action, FileOperationPaths? paths = null, Action<bool>? report = null, CancellationToken cancellation = default)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = new Work(queue, paths, () =>
        {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                report?.Invoke(true);
                completion.TrySetResult(action());
            }
            catch (OperationCanceledException ex)
            {
                completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }, ex => completion.TrySetException(ex));

        lock (gate)
        {
            if (cancellation.IsCancellationRequested)
            {
                return Task.FromCanceled<T>(cancellation);
            }

            bool queued = pending.Count != 0 || !CanRun(work);
            if (queued)
            {
                report?.Invoke(false);
            }

            pending.Add(work);
            StartReady();
        }

        return completion.Task;
    }

    private bool CanRun(Work work) => running[(int)work.Queue] < (work.Queue == ShellQueue.Explorer ? 1 : ParallelLimit)
        && (work.Paths == null || !active.Any(other => other.Paths != null && work.Paths.Conflicts(other.Paths)));

    private void StartReady()
    {
        for (int index = 0; index < pending.Count;)
        {
            var work = pending[index];
            if (!CanRun(work) || work.Paths != null && EarlierConflict(work.Paths, index))
            {
                index++;
                continue;
            }

            pending.RemoveAt(index);
            active.Add(work);
            running[(int)work.Queue]++;
            try
            {
                var thread = new Thread(() =>
                {
                    try
                    {
                        work.Run();
                    }
                    finally
                    {
                        lock (gate)
                        {
                            Release(work);
                            StartReady();
                        }
                    }
                }) { IsBackground = true, Name = "MTFileBrowser Shell " + work.Queue };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
            catch (Exception ex)
            {
                Release(work);
                work.Fail(ex);
            }
        }
    }

    private bool EarlierConflict(FileOperationPaths paths, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (pending[i].Paths is { } earlier && paths.Conflicts(earlier))
            {
                return true;
            }
        }
        return false;
    }

    private void Release(Work work)
    {
        active.Remove(work);
        running[(int)work.Queue]--;
    }
}
