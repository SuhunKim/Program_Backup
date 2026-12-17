using System.Text;

namespace PC_Backup2.Services;

/// <summary>현재 파일과 백업을 파일 단위로 비교하고, 선택한 파일의 줄 단위 diff 미리보기를 만든다.</summary>
public sealed class BackupComparisonService
{
    private const long MaximumPreviewBytes = 2 * 1024 * 1024;

    private static readonly EnumerationOptions CurrentRootEnumerationOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    public async Task<FileCompareResult> CompareAsync(BackupRecord record, AppSettings settings,
        IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        try
        {
            settings = settings.Snapshot();
            using var operation = OperationCoordinator.Acquire(settings.GetSourceRoot(), settings.BackupRootPath);
            return await Task.Run(() => Compare(record, settings, progress, cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new FileCompareResult { IsCanceled = true };
        }
    }

    // 현재 파일은 지금 실행 중인(=잠금·권한 문제가 일시적일 수 있는) 트리이므로 접근 불가 항목은 건너뛰고 계속한다.
    // 공백·개행·인코딩 차이도 바이트가 다르면 "내용 변경"으로 본다.
    private static FileCompareResult Compare(BackupRecord record, AppSettings settings,
        IProgress<OperationProgress>? progress, CancellationToken token)
    {
        var currentRoot = settings.GetSourceRoot();
        var backupRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.BackupRootPath));
        var manifest = record.Manifest ?? BackupManifestService.Read(record.FullPath);
        var lookup = manifest is null ? null : BackupManifestService.ToLookup(manifest);

        progress?.Report(new OperationProgress(0, "현재 파일 목록을 읽는 중"));
        var currentFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(currentRoot))
        {
            foreach (var file in Directory.EnumerateFiles(currentRoot, "*", CurrentRootEnumerationOptions))
            {
                token.ThrowIfCancellationRequested();
                if (PathSafety.IsSameOrChildPath(file, backupRoot)) continue;
                var relative = BackupManifestService.Normalize(Path.GetRelativePath(currentRoot, file));
                if (relative.Equals(BackupManifestService.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                currentFiles[relative] = file;
            }
        }

        // 선별 백업은 선별 폴더 범위만 비교한다(전체 백업은 원본 루트 전체).
        var selective = manifest?.Kind == BackupKind.SelectiveFolders || (manifest is null && record.Kind == BackupKind.SelectiveFolders);
        if (selective)
        {
            var folders = manifest?.SelectedFolders is { Count: > 0 } ? manifest.SelectedFolders : settings.GetSelectiveFolderNames().ToList();
            currentFiles = currentFiles.Where(item => SelectiveFolderMatch.IsInsideAnyFolder(item.Key, folders))
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);
        }

        using var session = ArchiveSession.Open(record.FullPath);
        var paths = session.RelativePaths.Union(currentFiles.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        var results = new List<FileDifference>();
        for (var index = 0; index < paths.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var relative = paths[index];
            var inBackup = session.Contains(relative);
            var hasCurrent = currentFiles.TryGetValue(relative, out var currentPath);

            if (!hasCurrent)
                results.Add(new FileDifference { RelativePath = relative, Status = FileDiffStatus.OnlyInBackup, BackupSize = session.GetLength(relative) });
            else if (!inBackup)
                results.Add(new FileDifference { RelativePath = relative, Status = FileDiffStatus.OnlyInCurrent, CurrentSize = SafeLength(currentPath!) });
            else if (!FilesEqual(session, relative, currentPath!, lookup, token))
                results.Add(new FileDifference
                {
                    RelativePath = relative, Status = FileDiffStatus.Changed,
                    CurrentSize = SafeLength(currentPath!), BackupSize = session.GetLength(relative)
                });

            if (index % 8 == 0 || index == paths.Count - 1)
                progress?.Report(new OperationProgress(5 + (index + 1) * 95 / Math.Max(1, paths.Count), "파일을 비교하는 중"));
        }
        return new FileCompareResult { Differences = results, ComparedCount = paths.Count };
    }

    private static bool FilesEqual(ArchiveSession session, string relative, string currentPath,
        IReadOnlyDictionary<string, BackupManifestFile>? lookup, CancellationToken token)
    {
        try
        {
            if (new FileInfo(currentPath).Length != session.GetLength(relative)) return false;
            using var current = new FileStream(currentPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // manifest 해시가 있으면 압축을 풀지 않고 현재 파일의 해시만 계산해 비교한다.
            if (lookup is not null && lookup.TryGetValue(relative, out var item))
                return string.Equals(item.Sha256, FileTransfer.Hash(current, token), StringComparison.OrdinalIgnoreCase);
            using var backup = session.OpenRead(relative);
            return FileTransfer.StreamsEqual(backup, current, token);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false; // 읽을 수 없는 현재 파일은 "변경"으로 보여 사용자가 확인하게 한다.
        }
    }

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (IOException) { return -1; }
    }

    // [Claude - 2026.12.17] "전용 비교창(줄 단위 diff)" 보류 항목을 구현: 선택 파일의 현재↔백업 줄 단위 비교.
    public Task<FilePreview> PreviewAsync(BackupRecord record, AppSettings settings, string relativePath, CancellationToken token = default)
    {
        settings = settings.Snapshot();
        return Task.Run(() =>
        {
            try
            {
                using var session = ArchiveSession.Open(record.FullPath);
                byte[] backupBytes = Array.Empty<byte>();
                byte[] currentBytes = Array.Empty<byte>();
                var inBackup = session.Contains(relativePath);
                var currentPath = PathSafety.ResolveChild(settings.GetSourceRoot(), relativePath);
                var hasCurrent = File.Exists(currentPath);

                if (inBackup && session.GetLength(relativePath) > MaximumPreviewBytes ||
                    hasCurrent && new FileInfo(currentPath).Length > MaximumPreviewBytes)
                    return new FilePreview { Message = "파일이 2MB를 넘어 미리보기를 지원하지 않습니다." };

                if (inBackup) backupBytes = session.ReadBytes(relativePath, MaximumPreviewBytes);
                if (hasCurrent)
                {
                    using var stream = new FileStream(currentPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var buffer = new MemoryStream();
                    stream.CopyTo(buffer);
                    currentBytes = buffer.ToArray();
                }

                if (backupBytes.AsSpan().IndexOf((byte)0) >= 0 || currentBytes.AsSpan().IndexOf((byte)0) >= 0)
                    return new FilePreview { Message = "바이너리 파일은 줄 단위 비교를 지원하지 않습니다." };
                if (inBackup && hasCurrent && backupBytes.AsSpan().SequenceEqual(currentBytes))
                    return new FilePreview { IsText = true, Message = "현재 파일과 백업이 동일합니다." };

                var current = LineDiff.SplitLines(Decode(currentBytes));
                var backup = LineDiff.SplitLines(Decode(backupBytes));
                var lines = LineDiff.Compute(current, backup, 3, out var added, out var removed);
                return new FilePreview { IsText = true, Lines = lines, AddedCount = added, RemovedCount = removed };
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return new FilePreview { Message = string.Format("미리보기를 만들지 못했습니다: {0}", exception.Message) };
            }
        }, token);
    }

    private static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0) return string.Empty;
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), true);
        return reader.ReadToEnd();
    }
}
