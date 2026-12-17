using System.Diagnostics;
using System.IO.Compression;

namespace PC_Backup2.Services;

/// <summary>
/// 백업 생성·예상 용량 계산·무결성 검증을 맡는다.
/// 생성은 "미완성 이름으로 작성 → SHA-256 manifest 기록 → 다시 읽어 검증 → 완료 이름으로 게시" 순서이며
/// 어느 단계에서 실패하거나 취소돼도 기존 정상 백업과 목록에는 영향이 없다.
/// </summary>
public sealed class BackupService
{
    private const int MaxNameCollisionRetries = 99;
    private readonly BackupCatalogService m_oCatalogService;

    public BackupService(BackupCatalogService catalogService)
    {
        m_oCatalogService = catalogService;
    }

    public async Task<(OperationResult Result, BackupRecord? Record)> CreateAsync(
        AppSettings settings,
        BackupKind kind,
        string nameSuffix = "",
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        settings = settings.Snapshot();
        var errors = settings.Validate();
        if (errors.Count > 0)
            return (OperationResult.Failure(string.Join(Environment.NewLine, errors)), null);

        var suffix = FileNaming.SanitizeSuffix(nameSuffix);

        try
        {
            BackupRecord record;
            using (var operation = OperationCoordinator.Acquire(settings.GetSourceRoot(), settings.BackupRootPath))
            {
                record = await Task.Run(() => CreateCore(settings, kind, suffix, progress, cancellationToken), cancellationToken);
            }

            var message = string.Format("백업이 완료되었습니다.\n{0}", record.FileName);
            var retentionNote = ApplyRetention(settings, record);
            if (retentionNote.Length > 0) message = string.Format("{0}\n{1}", message, retentionNote);
            return (OperationResult.Success(message), record);
        }
        catch (OperationCanceledException)
        {
            return (OperationResult.Canceled("백업이 취소되었습니다."), null);
        }
        catch (Exception exception)
        {
            return (OperationResult.Failure(string.Format("백업 중 오류가 발생했습니다.\n{0}", exception.Message), exception), null);
        }
    }

    // [Claude - 2026.12.17] 완료 이름 게시 전까지 카탈로그가 인식하지 않는 이름으로 작성하고 단일 읽기로 압축·해시한다.
    private static BackupRecord CreateCore(AppSettings settings, BackupKind kind, string suffix,
        IProgress<OperationProgress>? progress, CancellationToken token)
    {
        var sourceRoot = Path.GetFullPath(settings.GetSourceRoot());
        var backupRoot = Path.GetFullPath(settings.BackupRootPath);
        PathSafety.EnsureNoReparsePoints(backupRoot);
        Directory.CreateDirectory(backupRoot);
        PathSafety.EnsureNoReparsePoints(backupRoot);

        var baseName = ResolveAvailableBaseName(backupRoot, kind, suffix);
        var destination = Path.Combine(backupRoot, string.Format("{0}{1}", baseName, SuffixFor(kind)));

        progress?.Report(new OperationProgress(0, "백업 대상 파일을 확인하는 중"));
        var files = CollectFiles(settings, kind, sourceRoot, backupRoot, token);
        if (files.Count == 0)
            throw new InvalidOperationException("백업 조건에 맞는 파일이 없습니다.");

        if (settings.CheckFileLocksBeforeBackup)
        {
            progress?.Report(new OperationProgress(2, "사용 중인 파일을 검사하는 중"));
            var locked = LockCheckService.FindLockedFiles(files, token, 10);
            if (locked.Count > 0)
                throw new IOException(string.Format(
                    "다른 프로그램이 사용 중이라 읽을 수 없는 파일이 있습니다. 대상 프로그램을 종료한 뒤 다시 시도하세요.\n{0}",
                    string.Join("\n", locked.Select(path => Path.GetRelativePath(sourceRoot, path)))));
        }

        var totalBytes = files.Sum(file => new FileInfo(file).Length);
        EnsureFreeSpace(backupRoot);

        var manifest = new BackupManifest
        {
            ProjectName = settings.TargetProjectName,
            SourceRoot = sourceRoot,
            Kind = kind,
            SelectedFolders = settings.GetSelectiveFolderNames().ToList(),
            Complete = true,
            CreatedUtc = DateTime.UtcNow
        };

        var pending = Path.Combine(backupRoot, string.Format(".pcbackup-pending-{0}", Guid.NewGuid().ToString("N")));
        try
        {
            WriteArchive(pending, sourceRoot, files, manifest, totalBytes, progress, token);
            BackupManifestService.Verify(pending, manifest, token, new ProgressMap(progress, 85, 14, "백업 무결성을 검증하는 중"));
            token.ThrowIfCancellationRequested();
            File.Move(pending, destination);
            progress?.Report(new OperationProgress(100, "완료"));
        }
        finally
        {
            try { if (File.Exists(pending)) File.Delete(pending); }
            catch { /* 완료본은 보존하고, 미완성 잔여물은 카탈로그가 무시한다. */ }
        }

        return new BackupRecord
        {
            FullPath = destination,
            FileName = Path.GetFileName(destination),
            Kind = kind,
            CreatedAt = manifest.CreatedUtc.ToLocalTime(),
            Manifest = manifest,
            SizeBytes = new FileInfo(destination).Length
        };
    }

    private static void WriteArchive(string pending, string sourceRoot, IReadOnlyList<string> files, BackupManifest manifest,
        long totalBytes, IProgress<OperationProgress>? progress, CancellationToken token)
    {
        long done = 0;
        var stopwatch = Stopwatch.StartNew();
        long lastReportMs = -1000;
        var lastPercent = -1;

        using var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var relative = BackupManifestService.Normalize(Path.GetRelativePath(sourceRoot, file));
            if (relative.Equals(BackupManifestService.FileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("원본에 백업 메타데이터 예약 파일명이 있습니다.");

            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            var entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
            entry.LastWriteTime = ClampZipTime(File.GetLastWriteTime(file));
            using var output = entry.Open();
            var (length, hash) = FileTransfer.CopyWithHash(input, output, token, count =>
            {
                done += count;
                var percent = 3 + (int)Math.Min(82, done * 82d / Math.Max(1, totalBytes));
                if (percent != lastPercent || stopwatch.ElapsedMilliseconds - lastReportMs >= 100)
                {
                    lastPercent = percent;
                    lastReportMs = stopwatch.ElapsedMilliseconds;
                    progress?.Report(new OperationProgress(percent, "파일을 압축하는 중", done, totalBytes));
                }
            });
            manifest.Files.Add(new BackupManifestFile { Path = relative, Length = length, Sha256 = hash });
        }

        var json = BackupManifestService.Serialize(manifest);
        using (var manifestOutput = archive.CreateEntry(BackupManifestService.FileName, CompressionLevel.Optimal).Open())
            manifestOutput.Write(json);
        progress?.Report(new OperationProgress(85, "압축 마무리 중", totalBytes, totalBytes));
    }

    private static DateTime ClampZipTime(DateTime value)
    {
        var min = new DateTime(1980, 1, 1);
        var max = new DateTime(2107, 12, 31);
        return value < min ? min : value > max ? max : value;
    }

    /// <summary>실행 전 예상치(파일 수·원본 용량·저장소 여유 공간)를 계산한다. 설정 오류도 문구로 돌려준다.</summary>
    public Task<BackupEstimate> EstimateAsync(AppSettings settings, BackupKind kind, CancellationToken token = default)
    {
        settings = settings.Snapshot();
        return Task.Run(() =>
        {
            var errors = settings.Validate();
            if (errors.Count > 0) return new BackupEstimate { Error = string.Join(" ", errors) };
            try
            {
                var sourceRoot = Path.GetFullPath(settings.GetSourceRoot());
                var backupRoot = Path.GetFullPath(settings.BackupRootPath);
                var files = CollectFiles(settings, kind, sourceRoot, backupRoot, token);
                var bytes = files.Sum(file => new FileInfo(file).Length);
                return new BackupEstimate { FileCount = files.Count, TotalBytes = bytes, FreeBytes = GetFreeBytes(backupRoot) };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception)
            {
                return new BackupEstimate { Error = exception.Message };
            }
        }, token);
    }

    /// <summary>
    /// 백업의 모든 파일을 다시 읽어 manifest 의 SHA-256 과 대조한다.
    /// manifest 가 없는 구버전 백업은 읽기 가능 여부만 확인하고 PartialSuccess 로 알린다.
    /// </summary>
    public async Task<OperationResult> VerifyAsync(BackupRecord record, IProgress<OperationProgress>? progress = null, CancellationToken token = default)
    {
        try
        {
            return await Task.Run(() =>
            {
                var manifest = record.Manifest ?? BackupManifestService.Read(record.FullPath);
                if (manifest is not null)
                {
                    BackupManifestService.Verify(record.FullPath, manifest, token, new ProgressMap(progress, 0, 100, "무결성 검증 중"));
                    return OperationResult.Success(string.Format("검증 통과: 파일 {0}개가 기록된 SHA-256 과 모두 일치합니다.", manifest.Files.Count));
                }

                using var session = ArchiveSession.Open(record.FullPath);
                var total = Math.Max(1, session.TotalBytes);
                long done = 0;
                foreach (var relative in session.RelativePaths)
                {
                    token.ThrowIfCancellationRequested();
                    using var input = session.OpenRead(relative);
                    FileTransfer.Copy(input, Stream.Null, token, count =>
                    {
                        done += count;
                        progress?.Report(new OperationProgress((int)Math.Min(100, done * 100d / total), "읽기 가능 여부 확인 중"));
                    });
                }
                return new OperationResult
                {
                    Status = OperationStatus.PartialSuccess,
                    Message = "모든 파일을 읽을 수 있지만, 구버전 백업이라 SHA-256 검증 정보가 없어 내용 일치는 확인하지 못했습니다."
                };
            }, token);
        }
        catch (OperationCanceledException) { return OperationResult.Canceled("검증이 취소되었습니다."); }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return OperationResult.Failure(string.Format("검증 실패: {0}", exception.Message), exception);
        }
    }

    private string ApplyRetention(AppSettings settings, BackupRecord created)
    {
        try
        {
            var catalog = m_oCatalogService.Refresh(settings.BackupRootPath);
            if (!settings.Retention.Enabled) return string.Empty;
            var victims = RetentionService.Plan(m_oCatalogService.GetAll(), settings.Retention, DateTime.Now, created.FullPath);
            if (victims.Count == 0) return string.Empty;
            var result = RetentionService.Apply(victims, settings.BackupRootPath);
            m_oCatalogService.Refresh(settings.BackupRootPath);
            var note = string.Format("보존 정책에 따라 오래된 백업 {0}개를 정리했습니다. (확보 {1})", result.DeletedCount, ByteFormat.Format(result.FreedBytes));
            return result.Errors.Count == 0 ? note : string.Format("{0}\n정리하지 못한 항목: {1}개", note, result.Errors.Count);
        }
        catch (Exception exception)
        {
            return string.Format("백업은 완료됐지만 보존 정책 적용에 실패했습니다: {0}", exception.Message);
        }
    }

    /// <summary>GUI 가 실시간 미리보기를 보여줄 때 쓰는 순수 헬퍼(실제 이름은 충돌 시 순번이 붙는다).</summary>
    public static string PreviewFileName(string nameSuffix, BackupKind kind)
    {
        var suffix = FileNaming.SanitizeSuffix(nameSuffix);
        return string.Format("{0}{1}", BuildBaseName(DateTime.Now, suffix, 0), SuffixFor(kind));
    }

    /// <summary>파일명 규칙: "yyyyMMdd - HHmm[ - 접미사][ - 01]". 순번은 같은 분에 두 번째 이후로 만들 때만 붙는다.</summary>
    private static string BuildBaseName(DateTime createdAt, string suffix, int counter)
    {
        var parts = new List<string> { createdAt.ToString("yyyyMMdd"), createdAt.ToString("HHmm") };
        if (suffix.Length > 0) parts.Add(suffix);
        if (counter > 0) parts.Add(counter.ToString("00"));
        return string.Join(" - ", parts);
    }

    private static string SuffixFor(BackupKind kind) => kind == BackupKind.FullZip ? ".zip" : "_files.zip";

    private static string ResolveAvailableBaseName(string backupRoot, BackupKind kind, string suffix)
    {
        var now = DateTime.Now;
        var kindSuffix = SuffixFor(kind);
        for (var counter = 0; counter <= MaxNameCollisionRetries; counter++)
        {
            var baseName = BuildBaseName(now, suffix, counter);
            var candidate = Path.Combine(backupRoot, string.Format("{0}{1}", baseName, kindSuffix));
            var legacyFolder = Path.Combine(backupRoot, string.Format("{0}_files", baseName));
            if (!File.Exists(candidate) && !Directory.Exists(candidate) && !Directory.Exists(legacyFolder))
                return baseName;
        }
        throw new InvalidOperationException("사용 가능한 백업 파일명을 찾지 못했습니다. 백업 폴더를 정리한 뒤 다시 시도하세요.");
    }

    private static List<string> CollectFiles(AppSettings settings, BackupKind kind, string sourceRoot, string backupRoot, CancellationToken token)
    {
        var selectiveNames = settings.GetSelectiveFolderNames();
        if (kind == BackupKind.SelectiveFolders)
            EnsureSelectiveFoldersExist(sourceRoot, selectiveNames);

        var roots = kind == BackupKind.FullZip
            ? new[] { sourceRoot }
            : selectiveNames.Select(name => Path.Combine(sourceRoot, name)).ToArray();
        return roots.SelectMany(root => EnumerateSourceFiles(root, backupRoot, token))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // 접근 실패는 경로를 포함해 드러내고, 백업 저장소·연결 경로는 내려가기 전에 제외/거부한다.
    private static IEnumerable<string> EnumerateSourceFiles(string sourceRoot, string backupRoot, CancellationToken token)
    {
        PathSafety.EnsureNoReparsePoints(sourceRoot);
        var pending = new Stack<string>();
        pending.Push(sourceRoot);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(directory); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new IOException(string.Format("백업 항목을 읽지 못했습니다: {0}", directory), exception);
            }
            foreach (var entry in entries)
            {
                var fullPath = Path.GetFullPath(entry);
                if (PathSafety.IsSameOrChildPath(fullPath, backupRoot)) continue;
                FileAttributes attributes;
                try { attributes = File.GetAttributes(fullPath); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw new IOException(string.Format("백업 항목을 확인하지 못했습니다: {0}", fullPath), exception);
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(string.Format("연결 경로는 완전 백업을 보장할 수 없습니다: {0}", fullPath));
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(fullPath);
                else yield return fullPath;
            }
        }
    }

    private static void EnsureSelectiveFoldersExist(string sourceRoot, IReadOnlyList<string> folderNames)
    {
        var missing = folderNames.Where(name => !Directory.Exists(Path.Combine(sourceRoot, name))).ToList();
        if (missing.Count > 0)
            throw new DirectoryNotFoundException(string.Format("선별 백업 폴더를 찾을 수 없습니다: {0}", string.Join(", ", missing)));
    }

    private static long GetFreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) ? -1 : new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return -1; }
    }

    private static void EnsureFreeSpace(string backupRoot)
    {
        var free = GetFreeBytes(backupRoot);
        if (free >= 0 && free < 64L * 1024 * 1024)
            throw new IOException(string.Format("백업 저장 위치의 여유 공간이 부족합니다. (남은 공간 {0})", ByteFormat.Format(free)));
    }
}
