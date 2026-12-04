using Microsoft.Win32.SafeHandles;

namespace MTFileBrowser.App;

internal sealed class TransferScheduler
{
    private sealed class DiskState(int disk, int maximum) : IDisposable
    {
        private readonly SafeFileHandle handle = TransferWindows.OpenDisk(disk);
        private TransferWindows.DiskSample previous;
        internal int Limit = maximum;
        internal int Running;
        internal double Busy;

        internal void Sample(int maximum)
        {
            var current = TransferWindows.Disk(handle);
            if (previous.Time != 0 && current.Time > previous.Time)
            {
                Busy = current.BusySince(previous);
                Limit = AdjustLimit(Limit, Running, maximum, Busy);
            }
            previous = current;
        }

        public void Dispose() => handle.Dispose();
    }

    private sealed class Job(int[] disks, int count, Func<int, long>? copy, CancellationToken token, Action<int, int>? progress)
    {
        internal readonly int[] Disks = disks;
        internal readonly int Count = count;
        internal readonly Func<int, long>? Copy = copy;
        internal readonly CancellationToken Token = token;
        internal readonly Action<int, int>? Progress = progress;
        internal readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Queue<Action>? Scan;
        internal bool HasPending => Scan is { } pending ? pending.Count > 0 : Next < Count;
        internal int Next;
        internal int Running;
        internal int Completed;
        internal int Desired = 1;
        internal int StableTicks;
        internal int Round;
        internal long Weight;
        internal long PreviousWeight;
        internal long PreviousGain;
        internal long ProbeBaseline;
        internal int LastGoodLimit = 1;
        internal Exception? Failure;
    }

    private static readonly int maximum = Math.Max(1, Environment.ProcessorCount);
    internal static readonly TransferScheduler Shared = new();
    private readonly object gate = new();
    private readonly List<Job> jobs = [];
    private readonly Dictionary<int, DiskState> disks = [];
    private readonly Timer timer;
    private TransferWindows.CpuSample previousCpu;
    private int limit = maximum;
    private int running;
    private int round;

    private TransferScheduler() => timer = new(_ => Tick());

    internal Task Run(int[] disksUsed, int count, Func<int, long> copy, CancellationToken token, Action<int, int>? progress)
    {
        if (count == 0)
        {
            return Task.CompletedTask;
        }

        return Start(new Job(disksUsed, count, copy, token, progress));
    }

    internal Task RunScan<T>(int[] disksUsed, T[] roots, Action<T, Action<T>> scan, CancellationToken token, Action<int, int>? progress)
    {
        if (roots.Length == 0)
        {
            return Task.CompletedTask;
        }

        var pending = new Queue<Action>();
        var job = new Job(disksUsed, 0, null, token, progress) { Scan = pending };
        foreach (var root in roots)
        {
            Add(root);
        }
        return Start(job);

        void Add(T directory)
        {
            lock (gate)
            {
                if (!token.IsCancellationRequested && job.Failure == null)
                {
                    pending.Enqueue(() => scan(directory, Add));
                }
            }
        }
    }

    private Task Start(Job job)
    {
        lock (gate)
        {
            if (jobs.Count == 0)
            {
                previousCpu = TransferWindows.Cpu();
                limit = maximum;
                timer.Change(180, 180);
            }

            foreach (int disk in job.Disks)
            {
                if (!disks.ContainsKey(disk))
                {
                    var state = new DiskState(disk, maximum);
                    state.Sample(maximum);
                    disks.Add(disk, state);
                }
            }

            jobs.Add(job);
            Dispatch();
        }
        return job.Done.Task;
    }

    private static int AdjustLimit(int current, int running, int max, double busy)
    {
        if (busy >= .9)
        {
            return Math.Clamp(Math.Min(current, running - 1), 1, max);
        }
        return busy < .8 ? Math.Min(max, current + Math.Max(1, current / 2)) : current;
    }

    private void Tick()
    {
        lock (gate)
        {
            if (jobs.Count == 0)
            {
                return;
            }

            var cpu = TransferWindows.Cpu();
            double busy = cpu.Total > previousCpu.Total
                ? Math.Clamp(1d - (double)(cpu.Idle - previousCpu.Idle) / (cpu.Total - previousCpu.Total), 0, 1) : 0;
            previousCpu = cpu;
            limit = AdjustLimit(limit, running, maximum, busy);
            foreach (var state in disks.Values)
            {
                state.Sample(maximum);
            }

            foreach (var job in jobs)
            {
                long gain = job.Weight - job.PreviousWeight;
                job.PreviousWeight = job.Weight;
                int available = job.Scan is { } pending ? Math.Max(1, job.Running + pending.Count) : job.Count;
                int cap = Math.Min(Math.Min(limit, available), job.Disks.Min(disk => disks[disk].Limit));
                if (job.Desired > cap)
                {
                    job.Desired = cap;
                    job.ProbeBaseline = 0;
                    job.StableTicks = 0;
                }
                else if (job.HasPending && job.Running == job.Desired && ++job.StableTicks >= 2)
                {
                    job.StableTicks = 0;
                    if (job.ProbeBaseline > 0 && gain > 0 && gain < job.ProbeBaseline * 1.10)
                    {
                        job.Desired = job.LastGoodLimit;
                        job.ProbeBaseline = 0;
                        job.StableTicks = -6;
                    }
                    // A scan exposes more work before its current directory finishes.
                    else if ((job.Scan != null || gain > 0) && job.Desired < cap && busy < .85 && job.Disks.All(disk => disks[disk].Busy < .85))
                    {
                        job.LastGoodLimit = job.Desired;
                        job.Desired = Math.Min(cap, job.Desired * 2);
                        job.ProbeBaseline = job.Scan == null ? Math.Max(gain, job.PreviousGain) : 0;
                    }
                }

                job.PreviousGain = gain;
            }

            Dispatch();
        }
    }

    private void Dispatch()
    {
        for (int i = jobs.Count - 1; i >= 0; i--)
        {
            var job = jobs[i];
            if (job.Running != 0 || job.HasPending && !job.Token.IsCancellationRequested && job.Failure == null)
            {
                continue;
            }

            jobs.RemoveAt(i);
            if (job.Failure is { } failure)
            {
                job.Done.TrySetException(failure);
            }
            else if (job.Token.IsCancellationRequested)
            {
                job.Done.TrySetCanceled(job.Token);
            }
            else
            {
                job.Done.TrySetResult();
            }

            foreach (int disk in job.Disks)
            {
                if (!jobs.Any(other => other.Disks.Contains(disk)) && disks.Remove(disk, out var state))
                {
                    state.Dispose();
                }
            }
        }

        if (jobs.Count == 0)
        {
            timer.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }

        while (running < limit)
        {
            var job = jobs.Where(item => item.HasPending && item.Running < item.Desired && item.Failure == null && !item.Token.IsCancellationRequested
                && item.Disks.All(disk => disks[disk].Running < disks[disk].Limit))
                .OrderBy(item => item.Running).ThenBy(item => item.Round).FirstOrDefault();
            if (job == null)
            {
                return;
            }

            var scan = job.Scan?.Dequeue();
            int index = scan == null ? job.Next++ : 0;
            job.Round = ++round;
            job.Running++;
            running++;
            foreach (int disk in job.Disks)
            {
                disks[disk].Running++;
            }
            job.Progress?.Invoke(job.Completed, job.Running);
            ThreadPool.QueueUserWorkItem(_ => Execute(job, index, scan));
        }
    }

    private void Execute(Job job, int index, Action? scan)
    {
        long weight = 0;
        Exception? failure = null;
        try
        {
            job.Token.ThrowIfCancellationRequested();
            if (scan != null)
            {
                scan();
            }
            weight = (job.Copy?.Invoke(index) ?? 0) + 64 * 1024;
        }
        catch (OperationCanceledException) when (job.Token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        lock (gate)
        {
            if (weight > 0)
            {
                job.Completed++;
                job.Weight += weight;
            }

            job.Failure ??= failure;
            job.Running--;
            running--;
            foreach (int disk in job.Disks)
            {
                disks[disk].Running--;
            }
            job.Progress?.Invoke(job.Completed, job.Running);
            Dispatch();
        }
    }
}
