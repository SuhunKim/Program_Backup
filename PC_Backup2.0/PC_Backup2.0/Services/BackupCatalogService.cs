using System.Globalization;
using System.Text.RegularExpressions;

namespace PC_Backup2.Services;

/// <summary>
/// 백업 폴더를 읽어 날짜별 백업 목록을 만든다. 화면 여러 곳과 백그라운드 작업이 동시에 호출하므로
/// 딕셔너리를 제자리에서 고치지 않고 새로 만든 뒤 한 번에 교체한다(copy-on-write).
/// </summary>
public sealed partial class BackupCatalogService
{
    private readonly object m_oRefreshLock = new();
    private long m_lRefreshVersion;
    private volatile Dictionary<DateTime, List<BackupRecord>> m_oRecordsByDate = new();

    public IReadOnlyDictionary<DateTime, List<BackupRecord>> RecordsByDate => m_oRecordsByDate;

    public Task<IReadOnlyDictionary<DateTime, List<BackupRecord>>> RefreshAsync(string backupRootPath, CancellationToken token = default)
    {
        var version = Interlocked.Increment(ref m_lRefreshVersion);
        return Task.Run(() => RefreshCore(backupRootPath, version, token), token);
    }

    public IReadOnlyDictionary<DateTime, List<BackupRecord>> Refresh(string backupRootPath) =>
        RefreshCore(backupRootPath, Interlocked.Increment(ref m_lRefreshVersion), CancellationToken.None);

    private IReadOnlyDictionary<DateTime, List<BackupRecord>> RefreshCore(string backupRootPath, long version, CancellationToken token)
    {
        var next = new Dictionary<DateTime, List<BackupRecord>>();

        if (string.IsNullOrWhiteSpace(backupRootPath) || !Directory.Exists(backupRootPath))
        {
            lock (m_oRefreshLock)
                if (version == Volatile.Read(ref m_lRefreshVersion)) m_oRecordsByDate = next;
            return next;
        }

        foreach (var path in Directory.EnumerateFileSystemEntries(backupRootPath, "*", SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (!TryParseBackupFileName(name, out var createdAt, out var kind)) continue;

            var metadata = BackupManifestService.Inspect(path);
            long size;
            try
            {
                size = File.Exists(path) ? new FileInfo(path).Length : metadata.Manifest?.Files.Sum(item => item.Length) ?? -1;
            }
            catch (IOException) { size = -1; }

            Add(next, new BackupRecord
            {
                CreatedAt = metadata.Manifest?.CreatedUtc.ToLocalTime() ?? createdAt,
                Manifest = metadata.Manifest,
                MetadataError = metadata.Error,
                Kind = kind,
                FullPath = path,
                FileName = name,
                SizeBytes = size
            });
        }

        foreach (var records in next.Values)
            records.Sort((left, right) => right.CreatedAt.CompareTo(left.CreatedAt));

        lock (m_oRefreshLock)
            if (version == Volatile.Read(ref m_lRefreshVersion)) m_oRecordsByDate = next;
        return next;
    }

    public IReadOnlyList<BackupRecord> GetByDate(DateTime date) =>
        m_oRecordsByDate.TryGetValue(date.Date, out var records) ? records : Array.Empty<BackupRecord>();

    public IReadOnlyList<BackupRecord> GetAll() => m_oRecordsByDate.Values
        .SelectMany(value => value)
        .OrderByDescending(record => record.CreatedAt)
        .ToList();

    private static void Add(Dictionary<DateTime, List<BackupRecord>> recordsByDate, BackupRecord record)
    {
        var date = record.CreatedAt.Date;
        if (!recordsByDate.TryGetValue(date, out var records))
        {
            records = new List<BackupRecord>();
            recordsByDate.Add(date, records);
        }
        records.Add(record);
    }

    /// <summary>
    /// 백업 이름 규칙을 해석한다. 새 형식("yyyyMMdd - HHmm[ - 접미사][ - 01]"), 공백 없는 이전 형식,
    /// 구버전 "접두사_yyyyMMddHHmmss" 를 모두 인식한다. 작성 중인 ".pcbackup-pending-*" 는 건너뛴다.
    /// </summary>
    public static bool TryParseBackupFileName(string name, out DateTime createdAt, out BackupKind kind)
    {
        createdAt = default;
        kind = BackupKind.FullZip;
        if (name.StartsWith(".", StringComparison.Ordinal)) return false;

        var match = NewFormatRegex().Match(name);
        if (match.Success && DateTime.TryParseExact(
                match.Groups["date"].Value + match.Groups["time"].Value, "yyyyMMddHHmm",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out createdAt))
        {
            kind = KindFromToken(match.Groups["kind"].Value);
            return true;
        }

        var legacyMatch = LegacyFormatRegex().Match(name);
        if (legacyMatch.Success && DateTime.TryParseExact(legacyMatch.Groups["ts"].Value, "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out createdAt))
        {
            kind = KindFromToken(legacyMatch.Groups["kind"].Value);
            return true;
        }

        createdAt = default;
        return false;
    }

    private static BackupKind KindFromToken(string kindToken) =>
        kindToken.StartsWith("_files", StringComparison.OrdinalIgnoreCase) ? BackupKind.SelectiveFolders : BackupKind.FullZip;

    [GeneratedRegex(@"^(?<date>\d{8})\s*-\s*(?<time>\d{4})(?:\s*-\s*.+?)?(?<kind>_files\.zip|_files|\.zip)$", RegexOptions.IgnoreCase)]
    private static partial Regex NewFormatRegex();

    [GeneratedRegex(@"^(?<prefix>.+)_(?<ts>\d{14})(?<kind>_files\.zip|_files|\.zip)$", RegexOptions.IgnoreCase)]
    private static partial Regex LegacyFormatRegex();
}
