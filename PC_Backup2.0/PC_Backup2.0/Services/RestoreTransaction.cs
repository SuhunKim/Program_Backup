using System.Text.Json;

namespace PC_Backup2.Services;

/// <summary>
/// 원본 보존 → 쓰기 전 저널 기록 → 파일 교체 → 실패/취소 시 역순 롤백으로 다중 파일 복원을 보호한다.
/// 프로그램이 도중에 강제 종료돼도 다음 실행의 RecoverPending 이 저널을 읽어 원상 복구한다.
/// </summary>
public static class RestoreTransaction
{
    private static string JournalRoot => AppPaths.JournalRoot;

    private sealed class Journal
    {
        public string DestinationRoot { get; set; } = string.Empty;
        public bool Committed { get; set; }
        public List<Entry> Entries { get; set; } = new();
        public List<string> CreatedDirectories { get; set; } = new();
    }

    private sealed class Entry
    {
        public string RelativePath { get; set; } = string.Empty;
        public bool Existed { get; set; }
        public bool Started { get; set; }
    }

    public static void Apply(IReadOnlyDictionary<string, string> sources, string destinationRoot,
        IProgress<int>? progress, CancellationToken token, Action? beforeApply = null)
    {
        RecoverForRoot(destinationRoot);
        var work = Path.Combine(JournalRoot, Guid.NewGuid().ToString("N"));
        var journal = new Journal { DestinationRoot = Path.GetFullPath(destinationRoot) };
        Directory.CreateDirectory(work);
        var canClean = false;
        try
        {
            // 모든 복원본과 원본을 먼저 확보한다. 이 단계 실패는 대상을 변경하지 않는다.
            foreach (var pair in sources)
            {
                token.ThrowIfCancellationRequested();
                var target = Target(journal.DestinationRoot, pair.Key);
                var index = journal.Entries.Count;
                FileTransfer.CopyFile(pair.Value, Path.Combine(work, string.Format("new-{0}", index)), token);
                var existed = File.Exists(target);
                if (existed) FileTransfer.CopyFile(target, Path.Combine(work, string.Format("old-{0}", index)), token);
                journal.Entries.Add(new Entry { RelativePath = pair.Key, Existed = existed });
            }
            beforeApply?.Invoke();
            Save(work, journal);

            var totalBytes = sources.Values.Sum(file => new FileInfo(file).Length);
            long appliedBytes = 0;
            for (var index = 0; index < journal.Entries.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var entry = journal.Entries[index];
                var target = Target(journal.DestinationRoot, entry.RelativePath);
                EnsureDirectory(Path.GetDirectoryName(target)!, work, journal);
                entry.Started = true;
                Save(work, journal); // 변경 전에 기록해 강제 종료 시에도 원본을 되돌릴 수 있게 한다.
                var pending = Pending(target, work);
                PathSafety.EnsureNoReparsePoints(pending);
                try
                {
                    FileTransfer.CopyFile(Path.Combine(work, string.Format("new-{0}", index)), pending, token, count =>
                    {
                        appliedBytes += count;
                        progress?.Report((int)Math.Min(99, appliedBytes * 100d / Math.Max(1, totalBytes)));
                    });
                    token.ThrowIfCancellationRequested();
                    PathSafety.EnsureNoReparsePoints(target);
                    File.Move(pending, target, true);
                }
                finally { if (File.Exists(pending)) File.Delete(pending); }
                progress?.Report(index == journal.Entries.Count - 1 ? 100 : (int)Math.Min(99, appliedBytes * 100d / Math.Max(1, totalBytes)));
            }
            journal.Committed = true;
            Save(work, journal);
            canClean = true;
        }
        catch (Exception failure)
        {
            journal.Committed = false;
            try { Rollback(work, journal); canClean = true; }
            catch (Exception rollbackFailure)
            {
                throw new AggregateException(string.Format("복원과 원상복구에 실패했습니다. 복구 기록: {0}", work), failure, rollbackFailure);
            }
            throw;
        }
        finally
        {
            if (canClean) TryClean(work);
        }
    }

    /// <summary>프로그램 시작 시 호출. 이전 실행이 도중에 끊긴 복원이 있으면 원상 복구한다. 복구한 건수를 돌려준다.</summary>
    public static int RecoverPending()
    {
        if (!Directory.Exists(JournalRoot)) return 0;
        var recovered = 0;
        foreach (var work in Directory.GetDirectories(JournalRoot))
        {
            var file = Path.Combine(work, "journal.json");
            if (!File.Exists(file)) { TryClean(work); continue; } // 대상 쓰기 이전에 끝난 사본은 자동 적용하지 않는다.
            var journal = Load(file);
            using var operation = OperationCoordinator.Acquire(journal.DestinationRoot);
            if (!journal.Committed) { Rollback(work, journal); recovered++; }
            TryClean(work);
        }
        return recovered;
    }

    private static void RecoverForRoot(string root)
    {
        if (!Directory.Exists(JournalRoot)) return;
        foreach (var work in Directory.GetDirectories(JournalRoot))
        {
            var file = Path.Combine(work, "journal.json");
            if (!File.Exists(file)) continue;
            var journal = Load(file);
            if (!string.Equals(Path.GetFullPath(root), journal.DestinationRoot, StringComparison.OrdinalIgnoreCase)) continue;
            if (!journal.Committed) Rollback(work, journal);
            TryClean(work);
        }
    }

    private static void Rollback(string work, Journal journal)
    {
        var failures = new List<Exception>();
        for (var index = journal.Entries.Count - 1; index >= 0; index--)
        {
            var entry = journal.Entries[index];
            if (!entry.Started) continue;
            try
            {
                var target = Target(journal.DestinationRoot, entry.RelativePath);
                var pending = Pending(target, work);
                if (entry.Existed)
                {
                    FileTransfer.CopyFile(Path.Combine(work, string.Format("old-{0}", index)), pending, CancellationToken.None);
                    PathSafety.EnsureNoReparsePoints(target);
                    File.Move(pending, target, true);
                }
                else if (File.Exists(target)) File.Delete(target);
                if (File.Exists(pending)) File.Delete(pending);
                entry.Started = false;
                Save(work, journal);
            }
            catch (Exception exception) { failures.Add(exception); }
        }
        if (failures.Count > 0) throw new AggregateException("원상복구가 완료되지 않았습니다. 복구 기록을 보존합니다.", failures);
        foreach (var directory in journal.CreatedDirectories.AsEnumerable().Reverse())
        {
            PathSafety.EnsureNoReparsePoints(directory);
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
    }

    private static void EnsureDirectory(string directory, string work, Journal journal)
    {
        PathSafety.EnsureNoReparsePoints(directory);
        var missing = new Stack<string>();
        for (var current = directory; !Directory.Exists(current); current = Path.GetDirectoryName(current)!)
        {
            if (string.IsNullOrEmpty(current)) throw new IOException("대상 폴더를 생성할 수 없습니다.");
            missing.Push(current);
        }
        while (missing.Count > 0)
        {
            var path = missing.Pop();
            journal.CreatedDirectories.Add(path);
            Save(work, journal);
            PathSafety.EnsureNoReparsePoints(path);
            Directory.CreateDirectory(path);
            PathSafety.EnsureNoReparsePoints(path);
        }
    }

    private static Journal Load(string file)
    {
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(file)) ?? throw new InvalidDataException("복구 저널을 읽을 수 없습니다.");
        if (string.IsNullOrWhiteSpace(journal.DestinationRoot) || !Path.IsPathFullyQualified(journal.DestinationRoot) ||
            journal.Entries is null || journal.CreatedDirectories is null)
            throw new InvalidDataException("복구 저널 경로·항목이 올바르지 않습니다.");
        foreach (var entry in journal.Entries) Target(journal.DestinationRoot, entry.RelativePath);
        foreach (var directory in journal.CreatedDirectories)
        {
            if (!string.Equals(directory, journal.DestinationRoot, StringComparison.OrdinalIgnoreCase) &&
                !directory.StartsWith(string.Format("{0}{1}", Path.TrimEndingDirectorySeparator(journal.DestinationRoot), Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("복구 저널의 폴더가 대상 범위를 벗어났습니다.");
        }
        return journal;
    }

    private static void Save(string work, Journal journal)
    {
        PathSafety.EnsureNoReparsePoints(work);
        var file = Path.Combine(work, "journal.json");
        var pending = string.Format("{0}.tmp", file);
        using (var stream = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, journal);
            stream.Flush(true);
        }
        File.Move(pending, file, true);
    }

    private static string Target(string root, string relative) => PathSafety.ResolveChild(root, relative);

    private static string Pending(string target, string work) => string.Format("{0}.pcbackup-{1}.tmp", target, Path.GetFileName(work));

    private static void TryClean(string work)
    {
        try { Directory.Delete(work, true); }
        catch { /* 재시작 시 완료 기록 정리를 다시 시도한다. */ }
    }
}
