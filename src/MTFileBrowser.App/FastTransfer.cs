using System.Security.AccessControl;
using System.Security.Principal;

namespace MTFileBrowser.App;

internal enum TransferConflictAction { Cancel, KeepBoth, Replace, Merge, Skip }

internal readonly record struct TransferConflict(string Source, string Target, bool CanReplace, bool CanMerge);

internal sealed class FastTransferProgress
{
    internal const string Scanning = "正在扫描源项目并检查目录";
    internal const string CheckingReuse = "正在核对原暂存目录";
    internal const string CreatingFolders = "正在创建暂存目录";
    internal const string Copying = "正在复制";
    internal const string FinalizingFolders = "正在整理目标目录属性";
    internal const string CheckingLayout = "正在核对提交清单";
    internal const string Publishing = "正在提交目标";
    internal const string RemovingFiles = "正在核对并移除源文件";
    internal const string RemovingFolders = "正在清理源目录";
    internal const string ResolvingConflicts = "正在处理同名冲突";
    internal const string Retaining = "正在记录可复用的文件";
    internal const string SavingResume = "正在保存复用记录";
    internal const string CountingCleanup = "正在统计需清理的暂存项目";
    internal const string CleaningUp = "正在清理传输暂存";

    internal CancellationToken Token { get; init; }
    internal Func<TransferConflict, TransferConflictAction>? ResolveConflict { get; init; }
    internal int Total;
    internal int Completed;
    internal int FolderCount;
    internal int ScannedFiles;
    internal int ScannedFolders;
    internal int CreatedFolders;
    internal int FinalizedFolders;
    internal int TopCount;
    internal int Published;
    internal int RemovedFiles;
    internal int RemovedFolders;
    internal int SourceFolderCount;
    internal int CleanupPeakWorkers;
    internal int Workers;
    internal int PeakWorkers;
    internal int ReusedFiles;
    internal int ReusedFolders;
    internal int ResumeFilesToCheck;
    internal int ResumeFilesChecked;
    internal int RetainedFiles;
    internal int RetainTotal;
    internal int CleanupFound;
    internal int CleanupDone;
    internal int CleanupTotal;
    internal long TotalBytes;
    internal long CopiedBytes;
    internal long ReusedBytes;
    internal string? Phase;
    internal string? Detail;
}

internal static class FastTransfer
{
    private sealed record FilePart(string Source, string Relative, long Length)
    {
        internal TransferWindows.Stamp Stamp;
        internal TransferWindows.Stamp TargetStamp;
        internal string StageParent = "";
        internal bool Complete;
    }

    private sealed record FolderPart(string Source, string Relative, DateTime Created, DateTime Written, FileAttributes Attributes)
    {
        internal TransferWindows.Stamp Stamp;
        internal TransferWindows.Stamp TargetStamp;
        internal int FirstFile, EndFile, EndFolder;
        internal string StageParent = "";
    }
    private sealed class ScanDirectory(DirectoryInfo directory, string relative)
    {
        internal readonly DirectoryInfo Directory = directory;
        internal readonly string Relative = relative;
        internal FolderPart Part = null!;
        internal List<FilePart>? Files;
        internal List<ScanDirectory>? Children;
    }
    private sealed record TopItem(string Source, string Name, bool Folder, int FirstFile, int EndFile, int FirstFolder, int EndFolder,
        string StageParent = "", TransferWindows.Stamp? Replaces = null, bool DirectMove = false);
    private sealed record MergeFolder(FolderPart Source, string Target, TransferWindows.Stamp TargetStamp);
    private sealed record StageLayout(HashSet<string> Folders, HashSet<string> Files);
    private sealed record ContinuedStage(string Path, TransferWindows.Stamp Identity, StageLayout Layout, StageLayout Expected,
        (FilePart Part, FastTransferResume.File Record)[] Validated);
    private sealed record Plan(List<TopItem> Items, List<FilePart> Files, List<FolderPart> Folders, int[] Disks)
    {
        internal List<MergeFolder> Merges { get; } = [];
        internal bool Skipped;
    }

    private const FileAttributes Special = FileAttributes.ReparsePoint | FileAttributes.Encrypted | FileAttributes.Offline
        | FileAttributes.SparseFile | FileAttributes.Compressed | FileAttributes.System | FileAttributes.Device
        | (FileAttributes)0x00540000;

    internal static List<UndoEntry>? TryRun(string operation, string[] sources, string destination, HashSet<string>? completed, Action<bool>? incomplete, FastTransferProgress progress)
    {
        var token = progress.Token;
        Volatile.Write(ref progress.Phase, FastTransferProgress.Scanning);
        bool move = operation == "move";
        if (move && sources.All(source => SameVolume(source, destination))
            && sources.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == sources.Length
            && sources.All(source => !Path.Exists(Path.Combine(destination, Path.GetFileName(source)))))
        {
            Volatile.Write(ref progress.Phase, null);
            return null;
        }
        Plan? plan = BuildPlan(move, sources, destination, progress);
        if (plan == null)
        {
            Volatile.Write(ref progress.Phase, null);
            return null;
        }
        plan = ResolveConflicts(plan, destination, progress);
        if (plan == null)
        {
            Volatile.Write(ref progress.Phase, null);
            return null;
        }

        var undo = new List<UndoEntry>();
        var stages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stageIds = new Dictionary<string, TransferWindows.Stamp>(StringComparer.OrdinalIgnoreCase);
        var preserveStages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mergeHandles = new List<IDisposable>();
        var copyItems = plan.Items.Where(item => !item.DirectMove).ToArray();
        var files = plan.Files;
        var folders = plan.Folders;
        if (copyItems.Length != plan.Items.Count)
        {
            files = copyItems.SelectMany(item => plan.Files.GetRange(item.FirstFile, item.EndFile - item.FirstFile)).ToList();
            folders = copyItems.SelectMany(item => plan.Folders.GetRange(item.FirstFolder, item.EndFolder - item.FirstFolder)).ToList();
        }
        using var resume = files.Count > 0 ? FastTransferResume.TryOpen(sources, destination) : null;
        string[] stageParents = plan.Items.Where(item => !item.DirectMove || item.Replaces != null)
            .Select(item => item.StageParent).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var previousStages = FindResumeStages(resume, destination, stageParents);
        using var nativeCancel = new TransferWindows.CopyCancellation(token);
        ContinuedStage? continued = null;
        bool finished = false;
        try
        {
            progress.Total = files.Count;
            progress.TotalBytes = files.Sum(file => file.Length);
            progress.FolderCount = folders.Count;
            progress.SourceFolderCount = folders.Count + plan.Merges.Count;
            progress.TopCount = plan.Items.Count;
            foreach (var merge in plan.Merges)
            {
                token.ThrowIfCancellationRequested();
                var handle = TransferWindows.OpenItem(merge.Target, holdDirectory: true);
                mergeHandles.Add(handle);
                var actual = TransferWindows.ReadStamp(handle, merge.Target);
                if (!actual.SameItem(merge.TargetStamp) || (actual.Attributes & (Special | FileAttributes.Directory)) != FileAttributes.Directory)
                {
                    throw new IOException("目标合并目录在传输期间发生变化：" + merge.Target);
                }
            }
            if (resume != null && previousStages.Count > 0 && stageParents.Length == 1
                && plan.Merges.Count == 0 && plan.Items.All(item => item.Replaces == null))
            {
                continued = TryContinueStage(resume, previousStages, files, folders, plan.Disks, progress);
            }
            if (continued != null)
            {
                stages.Add(stageParents[0], continued.Path);
                stageIds.Add(continued.Path, continued.Identity);
                foreach (var (part, record) in continued.Validated)
                {
                    part.Stamp = record.SourceStamp;
                    part.TargetStamp = record.TargetStamp;
                    part.Complete = true;
                    progress.ReusedBytes += part.Length;
                }
                progress.ReusedFiles = continued.Validated.Length;
                progress.ReusedFolders = continued.Layout.Folders.Count;
            }
            Volatile.Write(ref progress.Phase, FastTransferProgress.CreatingFolders);
            foreach (string parent in stageParents)
            {
                token.ThrowIfCancellationRequested();
                if (stages.ContainsKey(parent))
                {
                    continue;
                }
                string stage = Path.Combine(destination, parent, ".mtf-transfer-" + Guid.NewGuid().ToString("N"));
                TransferWindows.CreateStage(stage);
                stages.Add(parent, stage);
                File.SetAttributes(stage, FileAttributes.Hidden | FileAttributes.NotContentIndexed);
                stageIds.Add(stage, TransferWindows.ReadStamp(stage));
            }
            foreach (var folder in folders)
            {
                token.ThrowIfCancellationRequested();
                if (continued?.Layout.Folders.Contains(folder.Relative) != true)
                {
                    TransferWindows.CreateStage(Staged(folder.Relative, folder.StageParent, stages));
                }
                Interlocked.Increment(ref progress.CreatedFolders);
            }

            int readyFiles = progress.ReusedFiles;
            progress.Completed = readyFiles;
            var pendingFiles = continued == null ? files : files.Where(file => !file.Complete).ToList();
            Volatile.Write(ref progress.Phase, FastTransferProgress.Copying);
            TransferScheduler.Shared.Run(plan.Disks, pendingFiles.Count, index =>
            {
                var file = pendingFiles[index];
                return CopyOne(file, Staged(file.Relative, file.StageParent, stages));
            }, token, (done, active) =>
            {
                Volatile.Write(ref progress.Completed, readyFiles + done);
                Volatile.Write(ref progress.Workers, active);
                progress.PeakWorkers = Math.Max(progress.PeakWorkers, active);
            }).GetAwaiter().GetResult();

            Volatile.Write(ref progress.Phase, FastTransferProgress.FinalizingFolders);
            RunDeepestFirst(folders, folder => folder.Relative, plan.Disks, progress, folder =>
            {
                string target = Staged(folder.Relative, folder.StageParent, stages);
                var attributes = folder.Attributes & ~FileAttributes.Directory;
                folder.TargetStamp = TransferWindows.SetFolderProperties(target, folder.Created, folder.Written,
                    attributes == 0 ? FileAttributes.Normal : attributes, !move);
                Interlocked.Increment(ref progress.FinalizedFolders);
            });

            if (continued != null)
            {
                Volatile.Write(ref progress.Phase, FastTransferProgress.CheckingLayout);
                var layout = IsStage(continued.Path, continued.Identity) ? ReadStageLayout(continued.Path, token) : null;
                if (layout == null || !layout.Files.SetEquals(continued.Expected.Files) || !layout.Folders.SetEquals(continued.Expected.Folders))
                {
                    throw new IOException("原暂存目录在传输期间发生变化，暂存文件已保留。请重新发起传输。");
                }
            }
            Volatile.Write(ref progress.Phase, FastTransferProgress.Publishing);
            foreach (var item in plan.Items)
            {
                if (token.IsCancellationRequested && completed?.Count > 0)
                {
                    incomplete?.Invoke(true);
                    return undo;
                }
                token.ThrowIfCancellationRequested();
                string staged = item.DirectMove ? item.Source : Staged(item.Name, item.StageParent, stages);
                string target = Path.Combine(destination, item.Name);
                EnsureOrdinaryAncestors(Path.GetDirectoryName(target)!);
                if (item.Folder)
                {
                    Directory.Move(staged, target);
                }
                else if (item.Replaces is { } replaced)
                {
                    string stage = stages[item.StageParent];
                    Replace(staged, target, replaced, stage, preserveStages, item.DirectMove);
                }
                else
                {
                    File.Move(staged, target);
                }

                completed?.Add(item.StageParent.Length == 0 ? target : Path.Combine(destination, item.StageParent.Split(Path.DirectorySeparatorChar, 2)[0]));
                Interlocked.Increment(ref progress.Published);
                if (CanUndo(item) && (!move || item.DirectMove))
                {
                    undo.Add(new UndoEntry(operation, item.Source, target, DateTime.Now, move ? null : () => ValidateUndo(item, plan, destination)));
                }
            }

            if (move)
            {
                RemoveOriginals(plan, destination, progress, undo);
            }

            incomplete?.Invoke(plan.Skipped);
            finished = !plan.Skipped;
            return undo;
        }
        catch (Exception ex) when (progress.Published > 0 && ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            progress.Detail = ex.Message;
            incomplete?.Invoke(true);
            return undo;
        }
        finally
        {
            try
            {
                if (continued != null && !finished)
                {
                    preserveStages.Add(continued.Path);
                }
                if (token.IsCancellationRequested || continued != null && !finished && progress.Published < plan.Items.Count)
                {
                    RetainCompleted();
                }
                if (finished && resume != null)
                {
                    try { resume.Clear(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                var cleanup = stageIds.Where(entry => !preserveStages.Contains(entry.Key))
                    .Select(entry => (Path: entry.Key, Identity: entry.Value, EmptyOnly: false));
                if (finished)
                {
                    cleanup = cleanup.Concat(previousStages.Values.Where(entry => !stageIds.ContainsKey(entry.Path))
                        .Select(entry => (entry.Path, entry.Stage.Identity, true)));
                }
                CleanupStages(cleanup, progress);
            }
            finally
            {
                foreach (var handle in mergeHandles)
                {
                    handle.Dispose();
                }
            }
        }

        long CopyOne(FilePart file, string target)
        {
            using var source = TransferWindows.OpenItem(file.Source, hold: true);
            file.Stamp = TransferWindows.ReadStamp(source, file.Source);
            if ((file.Stamp.Attributes & (Special | FileAttributes.Directory)) != 0 || file.Stamp.Length != file.Length)
            {
                throw new IOException("源文件在传输前发生变化：" + file.Source);
            }

            bool reused = previousStages.Count != 0 && TryReuse(file, target, resume, previousStages);
            if (!reused)
            {
                long copied = 0;
                IntPtr cancelFlag = file.Length >= 1024 * 1024 ? nativeCancel.Address : IntPtr.Zero;
                TransferWindows.Copy(file.Source, target, token, cancelFlag, bytes =>
                {
                    Interlocked.Add(ref progress.CopiedBytes, bytes - copied);
                    copied = bytes;
                });
                file.TargetStamp = TransferWindows.ReadStamp(target);
            }
            if (file.TargetStamp.Length != file.Stamp.Length || !TransferWindows.SourceUnchanged(source, file.Stamp, file.Source))
            {
                throw new IOException("源文件发生变化或目标大小核对失败：" + file.Source);
            }

            file.Complete = true;
            if (reused)
            {
                Interlocked.Increment(ref progress.ReusedFiles);
                Interlocked.Add(ref progress.ReusedBytes, file.Length);
            }
            return reused ? 0 : file.Length;
        }

        void RetainCompleted()
        {
            var retained = new List<FilePart>();
            foreach (var item in plan.Items.Skip(progress.Published).Where(item => !item.DirectMove))
            {
                for (int i = item.FirstFile; i < item.EndFile; i++)
                {
                    var file = plan.Files[i];
                    if (file.Complete)
                    {
                        retained.Add(file);
                        preserveStages.Add(stages[file.StageParent]);
                    }
                }
            }
            if (retained.Count == 0)
            {
                return;
            }

            progress.RetainTotal = retained.Count;
            Volatile.Write(ref progress.Phase, FastTransferProgress.Retaining);
            foreach (var file in retained)
            {
                if (resume != null)
                {
                    string stage = stages[file.StageParent];
                    string name = Path.GetFileName(stage);
                    resume.Stages.TryAdd(name, new(file.StageParent, stageIds[stage]));
                    resume.Files[file.Relative] = new(file.Source, name, file.Stamp, file.TargetStamp);
                }
                Interlocked.Increment(ref progress.RetainedFiles);
            }

            string retainedInfo = $"已在暂存目录保留 {retained.Count:N0} 个完整文件";
            progress.Detail = progress.Detail is { } detail ? $"{detail}。{retainedInfo}" : retainedInfo;
            try
            {
                if (resume == null)
                {
                    progress.Detail += "，复用记录不可用";
                    return;
                }
                Volatile.Write(ref progress.Phase, FastTransferProgress.SavingResume);
                resume.Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                progress.Detail += "，未能保存复用记录";
            }
        }
    }

    private static Dictionary<string, (string Path, FastTransferResume.Stage Stage)> FindResumeStages(
        FastTransferResume? resume, string destination, string[] parents)
    {
        var stages = new Dictionary<string, (string, FastTransferResume.Stage)>(StringComparer.OrdinalIgnoreCase);
        if (resume == null)
        {
            return stages;
        }
        const string prefix = ".mtf-transfer-";
        foreach (var (name, stage) in resume.Stages)
        {
            if (stage == null || !parents.Contains(stage.Parent, StringComparer.OrdinalIgnoreCase)
                || !name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _))
            {
                continue;
            }
            string path = Path.Combine(destination, stage.Parent, name);
            if (IsStage(path, stage.Identity))
            {
                stages.TryAdd(name, (path, stage));
            }
        }
        return stages;
    }

    private static ContinuedStage? TryContinueStage(FastTransferResume resume, Dictionary<string, (string Path, FastTransferResume.Stage Stage)> stages,
        List<FilePart> files, List<FolderPart> folders, int[] disks, FastTransferProgress progress)
    {
        var token = progress.Token;
        Volatile.Write(ref progress.Phase, FastTransferProgress.CheckingReuse);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (resume.Files.TryGetValue(file.Relative, out var cached) && cached?.StageName is { } name && stages.ContainsKey(name))
            {
                counts[name] = counts.GetValueOrDefault(name) + 1;
            }
        }
        if (counts.Count == 0)
        {
            return null;
        }
        string stageName = counts.MaxBy(pair => pair.Value).Key;
        var stage = stages[stageName];
        var layout = IsStage(stage.Path, stage.Stage.Identity) ? ReadStageLayout(stage.Path, token) : null;
        if (layout == null)
        {
            return null;
        }

        var expectedFolders = folders.Select(folder => folder.Relative).ToHashSet(StringComparer.Ordinal);
        if (!layout.Folders.IsSubsetOf(expectedFolders))
        {
            return null;
        }
        var expectedFiles = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<(FilePart Part, FastTransferResume.File Record)>();
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            expectedFiles.Add(file.Relative);
            if (!layout.Files.Contains(file.Relative))
            {
                continue;
            }
            if (!resume.Files.TryGetValue(file.Relative, out var record) || record?.StageName != stageName
                || !string.Equals(file.Source, record.Source, StringComparison.OrdinalIgnoreCase) || record.SourceStamp.Length != file.Length)
            {
                return null;
            }
            candidates.Add((file, record));
        }
        if (candidates.Count != layout.Files.Count)
        {
            return null;
        }

        progress.ResumeFilesToCheck = candidates.Count;
        int canContinue = 1;
        TransferScheduler.Shared.Run(disks, candidates.Count, index =>
        {
            if (Volatile.Read(ref canContinue) == 0)
            {
                return 0;
            }
            var (file, record) = candidates[index];
            string cached = Path.Combine(stage.Path, file.Relative);
            try
            {
                using var source = TransferWindows.OpenItem(file.Source, hold: true);
                using var copy = TransferWindows.OpenItem(cached, hold: true);
                if (TransferWindows.ReadStamp(source, file.Source) != record.SourceStamp
                    || TransferWindows.ReadStamp(copy, cached) != record.TargetStamp || !TransferWindows.IsAtPath(copy, cached))
                {
                    Interlocked.Exchange(ref canContinue, 0);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Interlocked.Exchange(ref canContinue, 0);
            }
            return 0;
        }, token, (done, active) =>
        {
            Volatile.Write(ref progress.ResumeFilesChecked, done);
            Volatile.Write(ref progress.Workers, active);
        }).GetAwaiter().GetResult();
        return canContinue != 0 ? new(stage.Path, stage.Stage.Identity, layout, new(expectedFolders, expectedFiles), candidates.ToArray()) : null;
    }

    private static StageLayout? ReadStageLayout(string stage, CancellationToken token)
    {
        var layout = new StageLayout(new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        var pending = new Stack<(DirectoryInfo Dir, string Relative)>();
        pending.Push((new DirectoryInfo(stage), ""));
        try
        {
            while (pending.TryPop(out var parent))
            {
                token.ThrowIfCancellationRequested();
                foreach (var item in parent.Dir.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        return null;
                    }
                    string relative = Path.Combine(parent.Relative, item.Name);
                    if (item is DirectoryInfo folder)
                    {
                        layout.Folders.Add(relative);
                        pending.Push((folder, relative));
                    }
                    else
                    {
                        layout.Files.Add(relative);
                    }
                }
            }
            return layout;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool TryReuse(FilePart file, string target, FastTransferResume? resume,
        Dictionary<string, (string Path, FastTransferResume.Stage Stage)> stages)
    {
        if (resume == null || !resume.Files.TryGetValue(file.Relative, out var cached) || cached?.StageName == null
            || cached.SourceStamp != file.Stamp || !string.Equals(cached.Source, file.Source, StringComparison.OrdinalIgnoreCase)
            || !stages.TryGetValue(cached.StageName, out var stage) || !string.Equals(stage.Stage.Parent, file.StageParent, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string relative = file.StageParent.Length == 0 ? file.Relative : file.Relative[(file.StageParent.Length + 1)..];
        string path = Path.Combine(stage.Path, relative);
        bool renamed = false;
        try
        {
            using var handle = TransferWindows.OpenItem(path, delete: true, hold: true);
            if (TransferWindows.ReadStamp(handle, path) != cached.TargetStamp || !TransferWindows.IsAtPath(handle, path))
            {
                return false;
            }
            TransferWindows.Rename(handle, target);
            renamed = true;
            file.TargetStamp = TransferWindows.ReadRenamedStamp(handle, cached.TargetStamp, target);
            return true;
        }
        catch (Exception ex) when (!renamed && ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsStage(string path, TransferWindows.Stamp identity)
    {
        try
        {
            using var handle = TransferWindows.OpenItem(path);
            var actual = TransferWindows.ReadStamp(handle, path);
            return actual.SameItem(identity) && (actual.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory
                && TransferWindows.IsAtPath(handle, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void CleanupStages(IEnumerable<(string Path, TransferWindows.Stamp Identity, bool EmptyOnly)> stages,
        FastTransferProgress progress)
    {
        var entries = new List<FileSystemInfo>();
        var pending = new Stack<DirectoryInfo>();
        Volatile.Write(ref progress.Phase, FastTransferProgress.CountingCleanup);
        foreach (var (path, identity, emptyOnly) in stages)
        {
            if (!IsStage(path, identity))
            {
                continue;
            }
            pending.Push(new DirectoryInfo(path));
            while (pending.TryPop(out var directory))
            {
                entries.Add(directory);
                Interlocked.Increment(ref progress.CleanupFound);
                try
                {
                    foreach (var item in directory.EnumerateFileSystemInfos())
                    {
                        if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            continue;
                        }
                        if (item is DirectoryInfo child)
                        {
                            pending.Push(child);
                        }
                        else if (!emptyOnly)
                        {
                            entries.Add(item);
                            Interlocked.Increment(ref progress.CleanupFound);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        progress.CleanupTotal = entries.Count;
        Volatile.Write(ref progress.Phase, FastTransferProgress.CleaningUp);
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            try
            {
                if (entry is FileInfo && entry.Attributes.HasFlag(FileAttributes.ReadOnly))
                {
                    entry.Attributes &= ~FileAttributes.ReadOnly;
                }
                entry.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Interlocked.Increment(ref progress.CleanupDone);
        }
    }

    private static bool CanUndo(TopItem item) => item.StageParent.Length == 0 && item.Replaces == null;

    private static bool SameVolume(string source, string target) =>
        string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase);

    private static string Staged(string relative, string parent, Dictionary<string, string> stages) =>
        Path.Combine(stages[parent], parent.Length == 0 ? relative : relative[(parent.Length + 1)..]);

    private static void RunDeepestFirst<T>(IEnumerable<T> items, Func<T, string> path, int[] disks,
        FastTransferProgress progress, Action<T> action)
    {
        foreach (var level in items.GroupBy(item => path(item).AsSpan().Count(Path.DirectorySeparatorChar)).OrderByDescending(group => group.Key))
        {
            T[] rows = level.ToArray();
            TransferScheduler.Shared.Run(disks, rows.Length, index =>
            {
                action(rows[index]);
                return 0;
            }, progress.Token, (_, active) => Volatile.Write(ref progress.Workers, active)).GetAwaiter().GetResult();
        }
    }

    private static void Replace(string staged, string target, TransferWindows.Stamp expected, string stage, HashSet<string> preserveStages, bool directMove)
    {
        using var original = TransferWindows.OpenItem(target, delete: true, hold: true);
        if (TransferWindows.ReadStamp(original, target) != expected)
        {
            throw new IOException("确认覆盖后，目标文件发生变化：" + target);
        }
        if (!directMove)
        {
            var security = new FileInfo(target).GetAccessControl(AccessControlSections.Access);
            new FileInfo(staged).SetAccessControl(security);
        }

        string backup = Path.Combine(stage, ".original-" + Guid.NewGuid().ToString("N"));
        TransferWindows.Rename(original, backup);
        try
        {
            File.Move(staged, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                TransferWindows.Rename(original, target);
            }
            catch (IOException restoreError)
            {
                preserveStages.Add(stage);
                throw new IOException("覆盖未完成，原目标文件保存在：" + backup, restoreError);
            }
            throw;
        }
    }

    private static void RemoveOriginals(Plan plan, string destination, FastTransferProgress progress, List<UndoEntry> undo)
    {
        var token = progress.Token;
        var batches = new List<(int Start, int End, int Item)>();
        var removed = new int[plan.Items.Count];
        for (int itemIndex = 0; itemIndex < plan.Items.Count; itemIndex++)
        {
            var item = plan.Items[itemIndex];
            if (item.DirectMove)
            {
                continue;
            }
            int start = item.FirstFile;
            while (start < item.EndFile)
            {
                string parent = Path.GetDirectoryName(plan.Files[start].Source)!;
                int end = start + 1;
                while (end < item.EndFile && end - start < 32 && Path.GetDirectoryName(plan.Files[end].Source.AsSpan()).SequenceEqual(parent.AsSpan()))
                {
                    end++;
                }
                batches.Add((start, end, itemIndex));
                start = end;
            }
        }

        try
        {
            Volatile.Write(ref progress.Phase, FastTransferProgress.RemovingFiles);
            TransferScheduler.Shared.Run(plan.Disks, batches.Count, index =>
            {
                var (start, end, itemIndex) = batches[index];
                EnsureOrdinaryAncestors(Path.GetDirectoryName(plan.Files[start].Source)!);
                for (int i = start; i < end; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var file = plan.Files[i];
                    string copied = Path.Combine(destination, file.Relative);
                    using var copy = TransferWindows.OpenItem(copied, hold: true);
                    using var original = TransferWindows.OpenItem(file.Source, delete: true);
                    if (TransferWindows.ReadStamp(original, file.Source) != file.Stamp
                        || !MatchesCopy(file, TransferWindows.ReadStamp(copy, copied), plan.Items[itemIndex].Folder))
                    {
                        throw new IOException("文件在移动期间发生变化：" + file.Source);
                    }

                    TransferWindows.Delete(original, file.Source);
                    Interlocked.Increment(ref removed[itemIndex]);
                    Interlocked.Increment(ref progress.RemovedFiles);
                }
                return (end - start - 1L) * 64 * 1024;
            }, token, (_, active) =>
            {
                Volatile.Write(ref progress.Workers, active);
                progress.CleanupPeakWorkers = Math.Max(progress.CleanupPeakWorkers, active);
            }).GetAwaiter().GetResult();

            Volatile.Write(ref progress.Phase, FastTransferProgress.RemovingFolders);
            var folders = new List<(FolderPart Source, int Item)>();
            for (int itemIndex = 0; itemIndex < plan.Items.Count; itemIndex++)
            {
                var item = plan.Items[itemIndex];
                if (item.DirectMove)
                {
                    continue;
                }
                for (int i = item.FirstFolder; i < item.EndFolder; i++)
                {
                    folders.Add((plan.Folders[i], itemIndex));
                }
            }
            folders.AddRange(plan.Merges.Select(merge => (merge.Source, -1)));
            RunDeepestFirst(folders, folder => folder.Source.Source, plan.Disks, progress, folder =>
            {
                if (folder.Item < 0 && Directory.EnumerateFileSystemEntries(folder.Source.Source).Any())
                {
                    plan.Skipped = true;
                    return;
                }
                RemoveFolder(folder.Source);
                if (folder.Item >= 0)
                {
                    Interlocked.Increment(ref removed[folder.Item]);
                }
                Interlocked.Increment(ref progress.RemovedFolders);
            });
        }
        finally
        {
            for (int i = 0; i < plan.Items.Count; i++)
            {
                var item = plan.Items[i];
                if (!item.DirectMove && CanUndo(item) && removed[i] == item.EndFile - item.FirstFile + item.EndFolder - item.FirstFolder)
                {
                    undo.Add(new UndoEntry("move", item.Source, Path.Combine(destination, item.Name), DateTime.Now));
                }
            }
        }
    }

    private static void RemoveFolder(FolderPart dir)
    {
        EnsureOrdinaryAncestors(Path.GetDirectoryName(dir.Source)!);
        using var original = TransferWindows.OpenItem(dir.Source, delete: true);
        var actual = TransferWindows.ReadStamp(original, dir.Source);
        if (!actual.SameItem(dir.Stamp) || actual.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException("目录在移动期间发生变化：" + dir.Source);
        }
        // Windows 拒绝删除非空目录，传输中新出现的文件会留下。
        TransferWindows.Delete(original, dir.Source);
    }

    private static bool MatchesCopy(FilePart file, TransferWindows.Stamp stamp, bool withinFolder) => withinFolder
        ? stamp == file.TargetStamp
        : stamp.SameItem(file.TargetStamp) && stamp.Length == file.TargetStamp.Length && stamp.Written == file.TargetStamp.Written && stamp.Attributes == file.TargetStamp.Attributes;

    private static bool ValidateUndo(TopItem item, Plan plan, string destination)
    {
        if (!item.Folder)
        {
            var file = plan.Files[item.FirstFile];
            return MatchesCopy(file, TransferWindows.ReadStamp(Path.Combine(destination, item.Name)), false);
        }

        string target = Path.Combine(destination, item.Name);
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = item.FirstFolder; i < item.EndFolder; i++)
        {
            var folder = plan.Folders[i];
            string path = Path.Combine(destination, folder.Relative);
            var stamp = TransferWindows.ReadStamp(path);
            if (!stamp.SameItem(folder.TargetStamp) || stamp.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }
            allowed.Add(path);
        }

        for (int i = item.FirstFile; i < item.EndFile; i++)
        {
            var file = plan.Files[i];
            string path = Path.Combine(destination, file.Relative);
            if (!MatchesCopy(file, TransferWindows.ReadStamp(path), true))
            {
                return false;
            }
            allowed.Add(path);
        }

        return allowed.Remove(target) && Directory.EnumerateFileSystemEntries(target, "*", SearchOption.AllDirectories).All(allowed.Remove)
            && allowed.Count == 0;
    }

    private static Plan? ResolveConflicts(Plan original, string destination, FastTransferProgress progress)
    {
        var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (original.Items.All(item => occupied.Add(item.Name) && !Path.Exists(Path.Combine(destination, item.Name))))
        {
            return original;
        }

        if (progress.ResolveConflict == null)
        {
            return null;
        }

        occupied.Clear();
        Volatile.Write(ref progress.Phase, FastTransferProgress.ResolvingConflicts);
        var resolved = new Plan([], [], [], original.Disks);
        foreach (var item in original.Items)
        {
            Resolve(item, item.Name);
        }
        return resolved;

        void Resolve(TopItem item, string relative)
        {
            progress.Token.ThrowIfCancellationRequested();
            string target = Path.Combine(destination, relative);
            if (!occupied.Contains(relative) && !Path.Exists(target))
            {
                Add(item, relative);
                return;
            }

            TransferWindows.Stamp? existing = Path.Exists(target) && !occupied.Contains(relative) ? TransferWindows.ReadStamp(target) : null;
            bool ordinary = existing is { } stamp && (stamp.Attributes & Special) == 0;
            bool canReplace = ordinary && !item.Folder && (existing!.Value.Attributes & (FileAttributes.Directory | FileAttributes.ReadOnly)) == 0;
            bool canMerge = ordinary && item.Folder && existing!.Value.Attributes.HasFlag(FileAttributes.Directory);
            var action = Locations.Same(item.Source, target) ? TransferConflictAction.KeepBoth
                : progress.ResolveConflict(new(item.Source, target, canReplace, canMerge));
            int nextFile = item.FirstFile;
            switch (action)
            {
                case TransferConflictAction.KeepBoth:
                    string parent = Path.GetDirectoryName(relative) ?? "";
                    string basename = Path.GetFileName(relative);
                    string extension = item.Folder ? "" : Path.GetExtension(basename);
                    if (extension.Length == basename.Length)
                    {
                        extension = "";
                    }
                    string stem = basename[..(basename.Length - extension.Length)];
                    for (int i = 1; ; i++)
                    {
                        string renamed = Path.Combine(parent, $"{stem}-{i}{extension}");
                        if (!occupied.Contains(renamed) && !Path.Exists(Path.Combine(destination, renamed)))
                        {
                            Add(item, renamed);
                            return;
                        }
                    }
                case TransferConflictAction.Replace when canReplace:
                    Add(item with { Replaces = existing }, relative);
                    break;
                case TransferConflictAction.Merge when canMerge:
                    occupied.Add(relative);
                    resolved.Merges.Add(new(original.Folders[item.FirstFolder], target, existing!.Value));
                    for (int nextFolder = item.FirstFolder + 1; nextFolder < item.EndFolder;)
                    {
                        var folder = original.Folders[nextFolder];
                        ResolveFiles(folder.FirstFile);
                        Resolve(new(folder.Source, folder.Relative, true, folder.FirstFile, folder.EndFile, nextFolder, folder.EndFolder, DirectMove: item.DirectMove),
                            Path.Combine(relative, Path.GetFileName(folder.Relative)));
                        nextFile = folder.EndFile;
                        nextFolder = folder.EndFolder;
                    }
                    ResolveFiles(item.EndFile);
                    break;
                case TransferConflictAction.Skip:
                    resolved.Skipped = true;
                    break;
                default:
                    throw new OperationCanceledException("已取消处理同名冲突");
            }

            void ResolveFiles(int end)
            {
                while (nextFile < end)
                {
                    var file = original.Files[nextFile];
                    Resolve(new(file.Source, file.Relative, false, nextFile, nextFile + 1, 0, 0, DirectMove: item.DirectMove),
                        Path.Combine(relative, Path.GetFileName(file.Relative)));
                    nextFile++;
                }
            }
        }

        void Add(TopItem item, string target)
        {
            occupied.Add(target);
            string parent = Path.GetDirectoryName(target) ?? "";
            int firstFile = resolved.Files.Count;
            int firstFolder = resolved.Folders.Count;
            for (int i = item.FirstFile; i < item.EndFile; i++)
            {
                var file = original.Files[i];
                resolved.Files.Add(file with { Relative = target + file.Relative[item.Name.Length..], StageParent = parent });
            }
            for (int i = item.FirstFolder; i < item.EndFolder; i++)
            {
                var folder = original.Folders[i];
                resolved.Folders.Add(folder with { Relative = target + folder.Relative[item.Name.Length..], StageParent = parent });
            }
            resolved.Items.Add(item with
            {
                Name = target,
                FirstFile = firstFile,
                EndFile = resolved.Files.Count,
                FirstFolder = firstFolder,
                EndFolder = resolved.Folders.Count,
                StageParent = parent
            });
        }
    }

    private static Plan? BuildPlan(bool move, string[] sources, string destination, FastTransferProgress progress)
    {
        var token = progress.Token;
        var volumes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var checks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<TopItem>();
        var files = new List<FilePart>();
        var folders = new List<FolderPart>();
        try
        {
            string? targetRoot = Path.GetPathRoot(destination);
            if (!CheckVolume(targetRoot) || !checks.Add(destination))
            {
                return null;
            }
            EnsureOrdinaryAncestors(destination);

            var selection = new List<(FileSystemInfo Info, string Name, bool Folder)>();
            var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in sources)
            {
                token.ThrowIfCancellationRequested();
                string source = Path.GetFullPath(raw);
                string? sourceRoot = Path.GetPathRoot(source);
                string name = Path.GetFileName(source);
                string? parent = Path.GetDirectoryName(source);
                string target = Path.Combine(destination, name);
                if (parent == null || name.Length == 0 || !CheckVolume(sourceRoot)
                    || Locations.IsWithin(destination, source) || !checks.Add(source))
                {
                    return null;
                }

                if (parents.Add(parent))
                {
                    EnsureOrdinaryAncestors(parent);
                }
                var attributes = File.GetAttributes(source);
                bool folder = attributes.HasFlag(FileAttributes.Directory);
                selection.Add((folder ? new DirectoryInfo(source) : new FileInfo(source), name, folder));
            }

            foreach (var item in selection)
            {
                for (string? ancestor = Path.GetDirectoryName(item.Info.FullName); ancestor != null; ancestor = Path.GetDirectoryName(ancestor))
                {
                    if (checks.Contains(ancestor) && !Locations.Same(ancestor, destination))
                    {
                        return null;
                    }
                }
            }

            int[] disks = volumes.Values.Distinct().ToArray();
            var roots = selection.Where(item => item.Folder)
                .Select(item => new ScanDirectory((DirectoryInfo)item.Info, item.Name)).ToArray();
            int[] scanDisks = roots.Select(root => volumes[Path.GetPathRoot(root.Directory.FullName)!]).Distinct().ToArray();
            TransferScheduler.Shared.RunScan(scanDisks, roots, Scan, token,
                (_, active) => Volatile.Write(ref progress.Workers, active)).GetAwaiter().GetResult();
            int rootIndex = 0;
            foreach (var (info, name, folder) in selection)
            {
                token.ThrowIfCancellationRequested();
                int firstFile = files.Count;
                int firstFolder = folders.Count;
                if (folder)
                {
                    Append(roots[rootIndex++]);
                }
                else
                {
                    files.Add(ReadFile((FileInfo)info, name));
                }
                items.Add(new TopItem(info.FullName, name, folder, firstFile, files.Count, firstFolder, folders.Count,
                    DirectMove: move && SameVolume(info.FullName, destination)));
            }
            return new(items, files, folders, disks);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }

        bool CheckVolume(string? root)
        {
            if (root is not { Length: 3 } || root[1] != ':')
            {
                return false;
            }

            if (!volumes.ContainsKey(root))
            {
                var drive = new DriveInfo(root);
                if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS" || TransferWindows.PhysicalDisk(root) is not int disk)
                {
                    return false;
                }
                volumes.Add(root, disk);
            }

            return true;
        }

        FileAttributes CheckAttributes(FileSystemInfo info)
        {
            token.ThrowIfCancellationRequested();
            var attributes = info.Attributes;
            if ((attributes & Special) != 0 || move && attributes.HasFlag(FileAttributes.ReadOnly))
            {
                throw new IOException("项目需要 Windows 处理：" + info.FullName);
            }
            return attributes;
        }

        void Scan(ScanDirectory node, Action<ScanDirectory> enqueue)
        {
            var folder = node.Directory;
            var attributes = CheckAttributes(folder);
            var rules = folder.GetAccessControl(AccessControlSections.Access);
            if (rules.AreAccessRulesProtected || rules.GetAccessRules(true, false, typeof(SecurityIdentifier)).Count != 0
                || TransferWindows.HasDirectoryStreams(folder.FullName))
            {
                throw new IOException("目录需要 Windows 处理：" + folder.FullName);
            }
            var part = new FolderPart(folder.FullName, node.Relative, folder.CreationTimeUtc, folder.LastWriteTimeUtc, attributes);
            if (move)
            {
                part.Stamp = TransferWindows.ReadStamp(folder.FullName);
                if ((part.Stamp.Attributes & (Special | FileAttributes.Directory)) != FileAttributes.Directory)
                {
                    throw new IOException("目录在扫描期间发生变化：" + folder.FullName);
                }
            }
            node.Part = part;
            Interlocked.Increment(ref progress.ScannedFolders);
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                string relative = Path.Combine(node.Relative, entry.Name);
                if (entry is DirectoryInfo child)
                {
                    var branch = new ScanDirectory(child, relative);
                    (node.Children ??= []).Add(branch);
                    enqueue(branch);
                }
                else
                {
                    (node.Files ??= []).Add(ReadFile((FileInfo)entry, relative));
                }
            }
        }

        FilePart ReadFile(FileInfo file, string relative)
        {
            CheckAttributes(file);
            var part = new FilePart(file.FullName, relative, file.Length);
            Interlocked.Increment(ref progress.ScannedFiles);
            return part;
        }

        void Append(ScanDirectory node)
        {
            token.ThrowIfCancellationRequested();
            var part = node.Part;
            part.FirstFile = files.Count;
            folders.Add(part);
            if (node.Files is { } directFiles)
            {
                files.AddRange(directFiles);
            }
            if (node.Children is { } children)
            {
                foreach (var child in children)
                {
                    Append(child);
                }
            }
            part.EndFile = files.Count;
            part.EndFolder = folders.Count;
        }
    }

    private static void EnsureOrdinaryAncestors(string path)
    {
        for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
        {
            if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException("目录已变化或包含重解析点：" + directory.FullName);
            }
        }
    }
}
