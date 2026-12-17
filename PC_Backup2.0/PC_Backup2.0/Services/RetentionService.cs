namespace PC_Backup2.Services;

public sealed class RetentionResult
{
    public int DeletedCount { get; set; }
    public long FreedBytes { get; set; }
    public List<string> Errors { get; } = new();
}

/// <summary>보존 정책(개수·기간)에 따라 지울 백업을 계산하고, 안전 확인 후 삭제한다.</summary>
public static class RetentionService
{
    /// <summary>
    /// 최신순으로 정렬해 keepLatestCount 를 넘는 것과 keepDays 보다 오래된 것을 삭제 대상으로 돌려준다.
    /// 가장 최근 백업 1개와 protectPath 로 지정한 백업(방금 만든 백업)은 어떤 경우에도 대상에서 뺀다.
    /// </summary>
    public static IReadOnlyList<BackupRecord> Plan(IReadOnlyList<BackupRecord> allRecords, RetentionPolicy policy, DateTime now, string? protectPath = null)
    {
        var ordered = allRecords.OrderByDescending(record => record.CreatedAt).ToList();
        var victims = new List<BackupRecord>();
        for (var index = 1; index < ordered.Count; index++)
        {
            var record = ordered[index];
            if (protectPath is not null && string.Equals(record.FullPath, protectPath, StringComparison.OrdinalIgnoreCase)) continue;
            var overCount = policy.KeepLatestCount > 0 && index >= policy.KeepLatestCount;
            var overAge = policy.KeepDays > 0 && (now - record.CreatedAt).TotalDays > policy.KeepDays;
            if (overCount || overAge) victims.Add(record);
        }
        return victims;
    }

    public static RetentionResult Apply(IEnumerable<BackupRecord> victims, string backupRoot)
    {
        var result = new RetentionResult();
        foreach (var record in victims)
        {
            try
            {
                var size = Math.Max(0, record.SizeBytes);
                DeleteBackup(record, backupRoot);
                result.DeletedCount++;
                result.FreedBytes += size;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                result.Errors.Add(string.Format("{0}: {1}", record.FileName, exception.Message));
            }
        }
        return result;
    }

    /// <summary>
    /// 백업 하나를 삭제한다. 백업 폴더 바로 아래의, 백업 이름 규칙에 맞는 항목만 지울 수 있어
    /// 잘못된 경로를 넘겨도 다른 파일이 지워지지 않는다.
    /// </summary>
    public static void DeleteBackup(BackupRecord record, string backupRoot)
    {
        var full = Path.GetFullPath(record.FullPath);
        var parent = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(full) ?? string.Empty);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupRoot));
        if (!string.Equals(parent, root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("백업 폴더 밖의 항목은 삭제할 수 없습니다.");
        if (!BackupCatalogService.TryParseBackupFileName(Path.GetFileName(full), out _, out _))
            throw new InvalidOperationException("백업 이름 규칙에 맞지 않는 항목은 삭제할 수 없습니다.");
        PathSafety.EnsureNoReparsePoints(full);

        using var operation = OperationCoordinator.Acquire(root);
        if (File.Exists(full)) File.Delete(full);
        else if (Directory.Exists(full)) Directory.Delete(full, true);
        else throw new FileNotFoundException("삭제할 백업을 찾을 수 없습니다.", full);
    }
}
